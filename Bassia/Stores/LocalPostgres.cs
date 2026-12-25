namespace Bassia.Stores;

using System.Text.RegularExpressions;
using Npgsql;
using Tomlyn.Model;

/// <summary>
/// The local PostgreSQL a monorepo folder keeps its state and trees in. Several monorepos share one database; each has a
/// schema of its own (named in <c>.bassia/repo.toml</c>), created on first use.
/// </summary>
internal static partial class LocalPostgres
{
	public const string ConfigKey = "postgres.connection";

	/// <summary>A new schema name for a monorepo folder.</summary>
	public static string NewSchema() => "bassia_" + Guid.NewGuid().ToString("N")[..16];

	/// <summary>Fails before anything is created when there is no PostgreSQL to use.</summary>
	public static void Require(string? given)
	{
		if (given is null && Environment.GetEnvironmentVariable("BASSIA_POSTGRES") is not { Length: > 0 })
		{
			throw new MonorepoException("Bassia keeps a monorepo's state in a local PostgreSQL: pass -postgres <connection string> " +
				"(e.g. \"Host=localhost;Username=postgres;Password=...;Database=bassia\") or set BASSIA_POSTGRES.");
		}
	}

	/// <summary>Why <paramref name="connection"/> is not a connection string that names a server, or null when it is one.</summary>
	public static string? Problem(string connection)
	{
		const string Example = "\"Host=localhost;Username=postgres;Password=...;Database=bassia\"";
		try
		{
			return new NpgsqlConnectionStringBuilder(connection).Host is { Length: > 0 } ? null : $"The PostgreSQL connection string names no Host; it looks like {Example}.";
		}
		catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException)
		{
			return $"That is not a PostgreSQL connection string ({ex.Message.TrimEnd('.')}); it looks like {Example}.";
		}
	}

	/// <summary>Fails when the PostgreSQL given (else BASSIA_POSTGRES) cannot be used, before anything is created.</summary>
	public static void Probe(string? given)
	{
		if ((given ?? Environment.GetEnvironmentVariable("BASSIA_POSTGRES")) is not { Length: > 0 } connection)
		{
			return;
		}

		using var probe = Open(connection);
	}

	private static NpgsqlConnection Open(string connection)
	{
		if (Problem(connection) is { } problem)
		{
			throw new MonorepoException(problem);
		}

		var opened = new NpgsqlConnection(connection);
		try
		{
			opened.Open();
			return opened;
		}
		catch (NpgsqlException ex)
		{
			opened.Dispose();
			throw new MonorepoException($"Cannot use the local PostgreSQL: {ex.Message}");
		}
	}

	/// <summary>
	/// The connection string for this monorepo's schema (created if missing).
	/// </summary>
	public static string Connect(MonorepoConfig config, TomlTable settings)
	{
		if (!settings.TryGetValue("postgres_schema", out var value) || value is not string schema)
		{
			throw new MonorepoException("This monorepo folder has no PostgreSQL schema (postgres_schema in .bassia/repo.toml). Create a new one with 'bassia init'.");
		}

		if (!SchemaName().IsMatch(schema))
		{
			throw new MonorepoException($"'{schema}' is not a valid postgres_schema name.");
		}

		var connection = config.GetOrNull(ConfigKey)
			?? throw new MonorepoException("No local PostgreSQL is configured: run 'bassia config set postgres.connection <connection string>' in this folder, or set BASSIA_POSTGRES.");
		try
		{
			using var admin = Open(connection);
			using var create = new NpgsqlCommand($"CREATE SCHEMA IF NOT EXISTS {schema}", admin);
			create.ExecuteNonQuery();
		}
		catch (NpgsqlException ex)
		{
			throw new MonorepoException($"Cannot use the local PostgreSQL: {ex.Message}");
		}

		return new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema, MaxPoolSize = 20 }.ToString();
	}

	[GeneratedRegex("^[a-z_][a-z0-9_]*$")]
	private static partial Regex SchemaName();
}
