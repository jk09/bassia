namespace Bassia.Server;

using Bassia.Core.Version;
using Bassia.Stores;

/// <summary>
/// <c>bassia-server</c>: runs the server (a Web API for Bassia Studio, <c>bassia</c> clients and other clients), or a maintenance job over its data.
/// <code>
/// bassia-server -data <folder> [-url http://0.0.0.0:8080] [-public-url <url>] [-token <t> | -no-auth] [-cors-origin <origins>]
///             -postgres <connection string> [-storage disk|memory|s3|azure ...] [-semantic-driver <cmd>|off] [-validate <cmd>]
/// bassia-server gc -data <folder> -postgres <connection string> [-grace-hours 24] [-retention-days 14] [-dry-run]
/// bassia-server scrub -data <folder> -postgres <connection string> [-sample <n>]
/// bassia-server migrate -postgres <connection string> [-check]
/// bassia-server token issue|list|revoke -postgres <connection string> ...
/// </code>
/// Every switch can also come from a <c>BASSIA_SERVER_*</c> environment variable (containers).
/// </summary>
internal static class Program
{
	private const string Usage = """
		Usage:
		  bassia-server -data <folder> -postgres <connection string> [-url <url>] [-public-url <url>] [-token <token> | -no-auth]
		                [-storage disk | -storage memory | -storage s3 -bucket <b> [-region <r>] | -storage azure (-azure-connection <string> | -azure-url <container url>)]
		                [-cors-origin <origin>[,<origin>...]] [-semantic-driver <command>|off] [-validate <command>]        run the server
		  bassia-server gc -data <folder> -postgres <connection string> [-grace-hours <n>] [-retention-days <n>] [-dry-run] [-reconcile]   collect unreferenced blobs
		  bassia-server scrub -data <folder> -postgres <connection string> [-sample <n>]                                      re-hash stored blobs and trees
		  bassia-server migrate -postgres <connection string> [-check]                                                         migrate the PostgreSQL schema (or check it)
		  bassia-server token issue -postgres <connection string> -user <name> -role reader|contributor|admin|service [-label <text>] [-expires-days <n>|0]
		  bassia-server token list -postgres <connection string>
		  bassia-server token revoke -postgres <connection string> -id <token id>                                             per-user tokens, on the database
		The server migrates its schema on start under a lock; -migrate verify makes it only check and refuse an outdated one.
		The state (heads, path index, leases) lives in PostgreSQL; -data holds the signing key and the local-disk blobs.
		The server is a Web API under /api/v1 (Bassia Studio is its web UI). It needs a bearer token: -token, or without it
		one generated into <data>/token, or a per-user token (bassia-server token issue; then 'bassia token issue' as an admin). -no-auth serves everyone. -cors-origin lets browser apps on those origins call it.
		Switches may also come from BASSIA_SERVER_<NAME> environment variables (BASSIA_SERVER_DATA, BASSIA_SERVER_TOKEN, ...).
		""";

	public static async Task<int> Main(string[] args)
	{
		var command = args.Length > 0 && !args[0].StartsWith('-') ? args[0] : "serve";
		var rest = command == "serve" ? args : args[1..];
		if (command is "help" or "-help" or "--help" || args.Contains("-help") || args.Contains("--help"))
		{
			Console.Out.WriteLine(Usage);
			return 0;
		}

		try
		{
			if (command == "migrate")
			{
				return Migrate(rest);
			}

			if (command == "token")
			{
				return await TokenAsync(rest);
			}

			var options = ServerOptions.Parse(rest);
			await CheckSchemaAsync(options.RequiredPostgres);
			await using var server = new ServerApp(options);
			switch (command)
			{
				case "serve":
					await server.StartAsync();
					Console.Error.WriteLine($"bassia-server: serving '{options.Data}' ({options.Storage} blobs) at {server.Address}.");
					if (options.NoAuth)
					{
						Console.Error.WriteLine("bassia-server: WARNING: -no-auth: anyone who can reach this port can read and change the monorepo.");
					}
					else if (options.Token is null)
					{
						Console.Error.WriteLine($"bassia-server: no -token given; the token is in '{server.TokenFile}'. Clients: bassia clone -from {server.Address} -token <token>, or Studio's -token.");
					}

					await server.WaitForShutdownAsync();
					return 0;
				case "gc":
				{
					await server.Repo.InitializeAsync("bassia-server");
					var value = Switch(rest, "grace-hours");
					var grace = TimeSpan.FromHours(value is null ? 24 : double.Parse(value));
					var retention = TimeSpan.FromDays(Switch(rest, "retention-days") is { } days ? double.Parse(days) : 14);
					// The collection sweeps what the object catalog lists: a catalog that does not cover the store yet (or
					// -reconcile) is first brought in step with one listing of the bucket.
					if (rest.Contains("-reconcile") || !await server.Catalog.CompleteIfEmptyAsync())
					{
						Console.Out.WriteLine($"reconciled the object catalog with {await server.Catalog.ReconcileAsync()} blobs");
					}

					var report = await new GarbageCollector(server.Repo, server.Maintenance).CollectAsync(grace, retention, rest.Contains("-dry-run"));
					Console.Out.WriteLine($"{(report.DryRun ? "would sweep" : "swept")} {report.Swept} of {report.Blobs} blobs ({report.SweptBytes} bytes) and {report.TreesSwept} of {report.Trees + report.TreesSwept} trees; " +
						$"{report.Live} live; {report.Young} younger than the grace period; {report.PrunedWorkspaces} closed workspaces pruned");
					return 0;
				}

				case "scrub":
				{
					var sample = Switch(rest, "sample") is { } text ? int.Parse(text) : (int?)null;
					var report = await new GarbageCollector(server.Repo, server.Maintenance).ScrubAsync(sample);
					Console.Out.WriteLine($"checked {report.Checked} blobs and {report.TreesChecked} trees: {report.Corrupt.Count} corrupt, {report.Unreadable.Count} unreadable");
					foreach (var id in report.Corrupt)
					{
						Console.Out.WriteLine($"corrupt {id}");
					}

					return report.Corrupt.Count == 0 && report.Unreadable.Count == 0 ? 0 : 1;
				}

				default:
					Console.Error.WriteLine($"Unknown command '{command}'.\n{Usage}");
					return 2;
			}
		}
		catch (IOException ex) when (ex.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
		{
			Console.Error.WriteLine($"bassia-server: {ex.Message.TrimEnd('.')}. Stop the program that listens there, or choose another address with -url.");
			return 1;
		}
		catch (ArgumentException ex)
		{
			Console.Error.WriteLine($"bassia-server: {ex.Message}\n{Usage}");
			return 2;
		}
		catch (Exception ex) when (ex is Npgsql.NpgsqlException || ex.InnerException is Npgsql.NpgsqlException)
		{
			Console.Error.WriteLine($"bassia-server: cannot use the PostgreSQL given with -postgres: {(ex as Npgsql.NpgsqlException ?? ex.InnerException!).Message}");
			return 1;
		}
		catch (Bassia.Core.Storage.MissingObjectException ex)
		{
			Console.Error.WriteLine($"bassia-server: {ex.Message.TrimEnd('.')}: the blobs in -data (or the bucket) are not the ones this database describes. Give the data folder the database was used with, or an empty database.");
			return 1;
		}
		catch (SchemaException ex)
		{
			Console.Error.WriteLine($"bassia-server: {ex.Message}");
			return 1;
		}
	}

	/// <summary>Fails when the connection string's Search Path names no schema that exists: its tables could go nowhere.</summary>
	private static async Task CheckSchemaAsync(string connection)
	{
		await using var probe = new Npgsql.NpgsqlConnection(connection);
		await probe.OpenAsync();
		await using var current = new Npgsql.NpgsqlCommand("SELECT current_schema()", probe);
		if (await current.ExecuteScalarAsync() is not string)
		{
			var path = new Npgsql.NpgsqlConnectionStringBuilder(connection).SearchPath;
			throw new SchemaException($"the schema '{path}' in the connection string's Search Path does not exist. Create it (CREATE SCHEMA {path}) or leave Search Path out.");
		}
	}

	/// <summary>
	/// <c>bassia-server migrate</c>: brings the schema to this build's version (a release step before the new version
	/// starts with <c>-migrate verify</c>), or with <c>-check</c> only reports whether this build can use it. Needs no data folder.
	/// </summary>
	private static int Migrate(IReadOnlyList<string> args)
	{
		var postgres = Switch(args, "postgres") ?? (Environment.GetEnvironmentVariable("BASSIA_SERVER_POSTGRES") is { Length: > 0 } value ? value : null)
			?? throw new ArgumentException("-postgres <connection string> is required (or BASSIA_SERVER_POSTGRES).");
		var mode = args.Contains("-check") ? SchemaMode.Verify : SchemaMode.Migrate;
		foreach (var status in SchemaMigrator.RunAll(postgres, SchemaMigrator.ServerComponents, mode))
		{
			var applied = status.Applied.Count == 0 ? "" : $"; applied {string.Join(", ", status.Applied)}";
			Console.Out.WriteLine($"{status.Component}: version {status.Version} ({status.Outcome.ToString().ToLowerInvariant()}; usable by builds from version {status.CompatibleFrom}{applied})");
		}

		return 0;
	}

	/// <summary>
	/// <c>bassia-server token issue|list|revoke</c>: per-user tokens straight on the database, for the first admin (and
	/// for an operator without one). Needs no data folder and no running server; a running server sees the change at once.
	/// </summary>
	private static async Task<int> TokenAsync(IReadOnlyList<string> args)
	{
		var action = args.Count > 0 && !args[0].StartsWith('-') ? args[0] : throw new ArgumentException("token needs an action: issue, list or revoke.");
		var postgres = Switch(args, "postgres") ?? (Environment.GetEnvironmentVariable("BASSIA_SERVER_POSTGRES") is { Length: > 0 } value ? value : null)
			?? throw new ArgumentException("-postgres <connection string> is required (or BASSIA_SERVER_POSTGRES).");
		await using var state = new PostgresState(postgres);
		switch (action)
		{
			case "issue":
			{
				var user = Switch(args, "user") ?? throw new ArgumentException("token issue needs -user <name>.");
				var role = ServerTokens.ParseRole(Switch(args, "role") ?? throw new ArgumentException("token issue needs -role reader|contributor|admin|service."));
				var days = Switch(args, "expires-days") is { } text ? double.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : ServerApp.DefaultTokenLifetime.TotalDays;
				var issued = await state.IssueAsync(user, role, Switch(args, "label"), days > 0 ? DateTimeOffset.UtcNow.AddDays(days) : null, "bassia-server token issue");
				Console.Error.WriteLine($"bassia-server: issued token {issued.Info.Id} for '{issued.Info.User}' ({ServerTokens.Name(issued.Info.Role)}, " +
					$"{(issued.Info.Expires is { } expires ? "expires " + expires.ToString("u") : "no expiry")}). It is shown only now:");
				Console.Out.WriteLine(issued.Token);
				return 0;
			}

			case "list":
				foreach (var token in await state.ListTokensAsync())
				{
					var status = token.Revoked is not null ? "revoked" : token.IsLive(DateTimeOffset.UtcNow) ? "live" : "expired";
					Console.Out.WriteLine($"{token.Id}  {token.User}  {ServerTokens.Name(token.Role)}  {status}  created {token.Created:u}" +
						$"{(token.Expires is { } expires ? $"  expires {expires:u}" : "")}{(token.LastUsed is { } used ? $"  used {used:u}" : "")}{(token.Label is { } label ? $"  {label}" : "")}");
				}

				return 0;
			case "revoke":
			{
				var id = Switch(args, "id") ?? throw new ArgumentException("token revoke needs -id <token id>.");
				if (!await state.RevokeAsync(id))
				{
					Console.Error.WriteLine($"bassia-server: no live token '{id}'.");
					return 1;
				}

				Console.Error.WriteLine($"bassia-server: revoked token {id}.");
				return 0;
			}

			default:
				throw new ArgumentException($"Unknown token action '{action}': use issue, list or revoke.");
		}
	}

	private static string? Switch(IReadOnlyList<string> args, string name)
	{
		for (var index = 0; index + 1 < args.Count; index++)
		{
			if (args[index].TrimStart('-').Equals(name, StringComparison.OrdinalIgnoreCase))
			{
				return args[index + 1];
			}
		}

		return null;
	}
}
