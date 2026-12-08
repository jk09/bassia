namespace Bassia.CliCommands;

using System.Reflection;
using Bassia.Cli;
using Bassia.Core.Model;
using Bassia.Core.Version;
using Bassia.Interop;
using Bassia.Stores;
using static Bassia.CliCommands.Results;

/// <summary>Commands over the monorepo as a whole: create or clone one, its status and settings, import and export, maintenance.</summary>
internal static class MonorepoCommands
{
	public static async Task<int> InitAsync(Invocation invocation)
	{
		var path = invocation.Get("path") ?? Environment.CurrentDirectory;
		using var monorepo = await Monorepo.InitAsync(path, postgres: invocation.Get("postgres"));
		var main = await monorepo.Repo.GetMainAsync();
		return Ok(invocation, $"Created a local monorepo in '{monorepo.Root}': blobs in .bassia/objects (local-disk stand-in for cloud storage), " +
			"heads, path index, leases and trees in a PostgreSQL schema of its own. Next: 'bassia import -git <url>' or 'bassia workspace create <name>'.",
			new Dictionary<string, object?>
			{
				["root"] = monorepo.Root,
				["kind"] = monorepo.Kind,
				["seq"] = main.Seq,
				["commit"] = main.CommitId.Hex
			});
	}

	public static async Task<int> CloneAsync(Invocation invocation)
	{
		var url = invocation.Require("from");
		var path = invocation.Get("path") ?? Path.Combine(Environment.CurrentDirectory, new Uri(url).Host.Split('.')[0]);
		using var monorepo = await Monorepo.CloneAsync(url, path, invocation.Get("token"), invocation.Get("postgres"));
		var main = await monorepo.Repo.GetMainAsync();
		return Ok(invocation, $"Cloned '{url}' into '{monorepo.Root}': nothing is downloaded until a workspace or a command reads it.",
			new Dictionary<string, object?>
			{
				["root"] = monorepo.Root,
				["kind"] = monorepo.Kind,
				["url"] = monorepo.Url,
				["seq"] = main.Seq,
				["commit"] = main.CommitId.Hex
			});
	}

	public static async Task<int> StatusAsync(Invocation invocation)
	{
		if (Monorepo.FindRoot(Environment.CurrentDirectory) is null)
		{
			return Ok(invocation, $"'{Environment.CurrentDirectory}' is not inside a Bassia monorepo. Run 'bassia init' or 'bassia clone -from <url>'.",
				new Dictionary<string, object?> { ["in_monorepo"] = false });
		}

		using var monorepo = Monorepo.Current();
		var main = await monorepo.Repo.GetMainAsync();
		var workspaces = await monorepo.Repo.ListWorkspacesAsync();
		var current = await monorepo.CurrentWorkspaceAsync();
		var live = workspaces.Count(state => state.Record.Run is { } run && Agents.AgentRunner.IsAlive(run));
		var replay = workspaces.Count(state => state.Record.Status == WorkspaceStatus.NeedsReplay);
		var data = new Dictionary<string, object?>
		{
			["in_monorepo"] = true,
			["root"] = monorepo.Root,
			["kind"] = monorepo.Kind,
			["url"] = monorepo.Url,
			["user"] = monorepo.User,
			["seq"] = main.Seq,
			["commit"] = main.CommitId.Hex,
			["last_landing"] = Short(main.Commit.Intent),
			["open_workspaces"] = workspaces.Count,
			["live_runs"] = live,
			["needs_replay"] = replay,
			["workspace"] = current?.Name
		};
		if (workspaces.Count > 0)
		{
			data["table"] = Table(["WORKSPACE", "STATUS", "BASE", "RUN", "LAST LANDING"], workspaces.Select(state => (IReadOnlyList<string>)
			[
				state.Name, state.Record.Status, $"seq {state.Record.BaseSeq}", state.Record.Run is { } run ? (Agents.AgentRunner.IsAlive(run) ? "live" : run.Status) : "-",
				state.Record.LastLand?.Outcome ?? "-"
			]));
		}

		return Ok(invocation, $"{(monorepo.IsRemote ? $"Clone of {monorepo.Url}" : "Local monorepo")} at seq {main.Seq}: {workspaces.Count} open workspace(s), " +
			$"{live} live run(s), {replay} needing a replay.{(current is null ? "" : $" You are in workspace '{current.Name}'.")}", data);
	}

	public static Task<int> VersionAsync(Invocation invocation)
	{
		var version = typeof(MonorepoCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
		return Task.FromResult(Ok(invocation, $"bassia {version}", new Dictionary<string, object?>
		{
			["version"] = version,
			["runtime"] = Environment.Version.ToString(),
			["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription
		}));
	}

	// ----- config -----

	private static MonorepoConfig Config() => Monorepo.Current().Config;

	public static Task<int> ConfigListAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var entries = MonorepoConfig.Keys.Select(key =>
		{
			var (value, source) = monorepo.Config.Resolve(key.Key);
			return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["key"] = key.Key,
				["value"] = key.Key == "server.token" && value.Length > 0 ? "(set)" : value,
				["source"] = source,
				["default"] = key.Default,
				["environment"] = key.Environment,
				["description"] = key.Description
			};
		}).ToList();
		return Task.FromResult(Ok(invocation, $"{entries.Count} setting(s) in '{Path.Combine(monorepo.BassiaDir, MonorepoConfig.FileName)}'. " +
			"Repository policy (conflicts, leases, ignore rules) is versioned in .bassia.toml at the root of the tree.",
			new Dictionary<string, object?> { ["setting"] = entries }));
	}

	public static Task<int> ConfigGetAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var key = MonorepoConfig.Find(invocation.Require("key"));
		var (value, source) = monorepo.Config.Resolve(key.Key);
		return Task.FromResult(Ok(invocation, $"{key.Key} = {value} ({source})", new Dictionary<string, object?>
		{
			["key"] = key.Key,
			["value"] = value,
			["source"] = source,
			["description"] = key.Description
		}));
	}

	public static Task<int> ConfigSetAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var key = MonorepoConfig.Find(invocation.Require("key"));
		var value = invocation.Require("value");
		monorepo.Config.Set(key.Key, value);
		return Task.FromResult(Ok(invocation, $"Set {key.Key} = {value}.", new Dictionary<string, object?> { ["key"] = key.Key, ["value"] = value }));
	}

	public static Task<int> ConfigUnsetAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var key = MonorepoConfig.Find(invocation.Require("key"));
		monorepo.Config.Set(key.Key, null);
		return Task.FromResult(Ok(invocation, $"Unset {key.Key}; it is {monorepo.Config.Get(key.Key)} ({monorepo.Config.Resolve(key.Key).Source}) now.",
			new Dictionary<string, object?> { ["key"] = key.Key }));
	}

	// ----- import and export -----

	public static async Task<int> ImportAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var urls = invocation.List("git");
		var prefixes = invocation.List("prefix");
		if (prefixes.Count > 0 && prefixes.Count != urls.Count)
		{
			throw invocation.Usage("-prefix needs one folder per repository of -git.");
		}

		var sources = urls.Select((url, index) => new GitSource(url, PathNames.Normalize(prefixes.Count > 0 ? prefixes[index] : DefaultPrefix(url)))).ToList();
		if (sources.Select(source => source.Prefix).Distinct().Count() != sources.Count)
		{
			throw invocation.Usage("Two repositories would go into the same folder; name the folders with -prefix.");
		}

		var history = invocation.Has("history");
		var limit = invocation.Int("limit", 1000, 1);
		var importer = new GitImporter(monorepo) { Progress = line => Console.Error.WriteLine("bassia: " + line) };
		var reports = await importer.ImportAsync(sources, history, limit);
		var main = await monorepo.Repo.GetMainAsync();
		return Ok(invocation, $"Imported {reports.Count} repositor{(reports.Count == 1 ? "y" : "ies")} ({reports.Sum(report => report.Commits)} commit(s){(history ? "" : ", baselines")}); mainline is at seq {main.Seq}.",
			new Dictionary<string, object?>
			{
				["seq"] = main.Seq,
				["commit"] = main.CommitId.Hex,
				["repository"] = Tables(reports, report => new Dictionary<string, object?>
				{
					["url"] = report.Url,
					["prefix"] = report.Prefix,
					["commits"] = report.Commits,
					["files"] = report.Files,
					["bytes"] = report.Bytes,
					["skipped"] = report.Skipped.ToList()
				})
			});
	}

	private static string DefaultPrefix(string url)
	{
		var name = url.TrimEnd('/', '\\').Split('/', '\\', ':')[^1];
		return name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
	}

	public static async Task<int> ExportAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var dir = Path.GetFullPath(invocation.Require("git"));
		var branch = invocation.Get("branch") ?? "main";
		var (from, to, commits) = await new GitExporter(monorepo).ExportAsync(dir, branch);
		return Ok(invocation, commits == 0
				? $"'{dir}' is up to date with mainline (seq {to})."
				: $"Exported seq {from + 1}..{to} as {commits} commit(s) to branch '{branch}' of '{dir}'.",
			new Dictionary<string, object?> { ["git"] = dir, ["branch"] = branch, ["from_seq"] = from, ["to_seq"] = to, ["commits"] = commits });
	}

	// ----- maintenance -----

	public static async Task<int> GcAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var dryRun = invocation.Has("dry-run");
		var (cacheFiles, cacheBytes) = dryRun ? (0, 0L) : await PruneClonesAsync(monorepo);
		var cache = cacheFiles == 0 ? "" : $" Pruned {cacheFiles} clone cache entr{(cacheFiles == 1 ? "y" : "ies")} ({Size(cacheBytes)}).";
		if (monorepo.Maintenance is null)
		{
			return Ok(invocation, "Blob garbage collection runs where the blobs are: on the server ('bassia-server gc')." + cache,
				new Dictionary<string, object?> { ["dry_run"] = dryRun, ["clone_cache_pruned"] = cacheFiles, ["clone_cache_pruned_bytes"] = cacheBytes });
		}

		var grace = TimeSpan.FromHours(invocation.Int("grace-hours", monorepo.Config.GetInt("gc.grace_hours")));
		var retention = TimeSpan.FromDays(invocation.Int("retention-days", monorepo.Config.GetInt("gc.retention_days")));
		var report = await new GarbageCollector(monorepo.Repo, monorepo.Maintenance).CollectAsync(grace, retention, dryRun);
		return Ok(invocation, $"{(report.DryRun ? "Would sweep" : "Swept")} {report.Swept} of {report.Blobs} blob(s) ({Size(report.SweptBytes)}); {report.Live} live object(s) " +
			$"from {report.Roots} head(s); {report.Young} unreferenced blob(s) are younger than the grace period; {report.PrunedWorkspaces} closed workspace(s) pruned." + cache,
			new Dictionary<string, object?>
			{
				["dry_run"] = report.DryRun,
				["roots"] = report.Roots,
				["live"] = report.Live,
				["blobs"] = report.Blobs,
				["swept"] = report.Swept,
				["swept_bytes"] = report.SweptBytes,
				["young"] = report.Young,
				["pruned_workspaces"] = report.PrunedWorkspaces,
				["clone_cache_pruned"] = cacheFiles,
				["clone_cache_pruned_bytes"] = cacheBytes
			});
	}

	/// <summary>
	/// Prunes the clone cache down to what is still useful here: the content of this machine's open workspaces and of
	/// mainline's head (what the next workspace will hold).
	/// </summary>
	private static async Task<(int Files, long Bytes)> PruneClonesAsync(Monorepo monorepo)
	{
		if (!Directory.Exists(monorepo.Clones.Directory))
		{
			return (0, 0);
		}

		var keep = new HashSet<ObjectId>();
		var states = Path.Combine(monorepo.BassiaDir, "workspaces");
		if (Directory.Exists(states))
		{
			foreach (var file in Directory.EnumerateFiles(states, "*.json"))
			{
				foreach (var entry in Core.Workspaces.TreeState.Load(file).Entries.Values)
				{
					keep.Add(entry.Leaf.Id);
				}
			}
		}

		await foreach (var (_, leaf) in monorepo.Repo.Trees.WalkAsync((await monorepo.Repo.GetMainAsync()).Tree))
		{
			keep.Add(leaf.Id);
		}

		return monorepo.Clones.Prune(keep);
	}

	/// <summary><c>bassia devdrive status</c>: whether workspaces in a folder are block-cloned, and why (not).</summary>
	public static Task<int> DevDriveStatusAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var folder = Path.GetFullPath(invocation.Get("path") ?? Path.Combine(monorepo.Root, monorepo.Config.Get("workspace.dir")));
		var probe = Directory.Exists(folder) ? folder : monorepo.Root;
		var volume = monorepo.Clones.Cloner.Describe(probe);
		var decision = monorepo.Clones.Decide(probe, monorepo.Config.Get("workspace.clone"));
		var (files, bytes) = monorepo.Clones.Size();
		var data = new Dictionary<string, object?>
		{
			["path"] = folder,
			["windows"] = OperatingSystem.IsWindows(),
			["volume"] = volume.Volume,
			["file_system"] = volume.FileSystem,
			["dev_drive"] = volume.DevDrive,
			["trusted"] = volume.Trusted,
			["block_cloning"] = volume.BlockCloning,
			["cluster_size"] = volume.ClusterSize,
			["setting"] = monorepo.Config.Get("workspace.clone"),
			["clone"] = decision.Cloned,
			["reason"] = decision.Reason,
			["clone_cache"] = monorepo.Clones.Directory,
			["clone_cache_files"] = files,
			["clone_cache_bytes"] = bytes
		};
		var devDrive = volume.DevDrive switch { true => volume.Trusted == true ? "a trusted Dev Drive" : "a Dev Drive (not trusted: Defender scans in real time)", false => "not a Dev Drive", _ => "maybe a Dev Drive (Windows did not say)" };
		var message = OperatingSystem.IsWindows()
			? $"'{folder}' is on {volume.Volume ?? "?"} ({volume.FileSystem ?? "unknown file system"}, {devDrive}, block cloning {(volume.BlockCloning ? "supported" : "not supported")}). " +
				$"Workspaces there are {(decision.Cloned ? "block-cloned" : "written file by file")}: {decision.Reason}. Clone cache: {files} file(s), {Size(bytes)}."
			: $"Workspaces are written file by file: {decision.Reason}.";
		return Task.FromResult(Ok(invocation, message, data));
	}

	public static async Task<int> ScrubAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		if (monorepo.Maintenance is null)
		{
			return Fail(invocation, "Scrubbing runs where the blobs are: on the server ('bassia-server scrub'), not in a clone.");
		}

		var sample = invocation.Has("sample") ? invocation.Int("sample", 100, 1) : (int?)null;
		var report = await new GarbageCollector(monorepo.Repo, monorepo.Maintenance).ScrubAsync(sample);
		var ok = report.Corrupt.Count == 0 && report.Unreadable.Count == 0;
		var data = new Dictionary<string, object?>
		{
			["checked"] = report.Checked,
			["trees_checked"] = report.TreesChecked,
			["corrupt"] = report.Corrupt.Select(id => id.Hex).ToList(),
			["unreadable"] = report.Unreadable.Select(id => id.Hex).ToList()
		};
		return ok
			? Ok(invocation, $"Checked {report.Checked} blob(s) and {report.TreesChecked} tree(s): every one matches its id.", data)
			: Fail(invocation, $"Checked {report.Checked} blob(s) and {report.TreesChecked} tree(s): {report.Corrupt.Count} corrupt, {report.Unreadable.Count} unreadable.", data);
	}
}

/// <summary><c>bassia whoami</c> and <c>bassia token ...</c>: who the server takes this clone for, and per-user tokens (bassia-43d1ca96).</summary>
internal static class TokenCommands
{
	public static async Task<int> WhoAmIAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		if (monorepo.Server is not { } server)
		{
			return Ok(invocation, $"This is a local monorepo: you act as '{monorepo.User}' (user.id, else BASSIA_USER, else the login name).",
				new Dictionary<string, object?> { ["user"] = monorepo.User, ["local"] = true });
		}

		var who = await server.GetAsync<Api.WhoAmIReply>("whoami");
		var data = new Dictionary<string, object?>
		{
			["user"] = monorepo.User,
			["server_user"] = who.User,
			["role"] = who.Role,
			["shared_token"] = who.Shared,
			["token_id"] = who.TokenId,
			["via"] = who.Via
		};
		if (who.Shared)
		{
			return Ok(invocation, $"You hold the server's shared token: the server records you as '{monorepo.User}', the name this clone gives (user.id or BASSIA_USER).", data);
		}

		return who.User == monorepo.User
			? Ok(invocation, $"You are '{who.User}' ({who.Role}) on the server, token {who.TokenId}.", data)
			: Fail(invocation, $"Your token is '{who.User}'s ({who.Role}), but this clone acts as '{monorepo.User}': the server refuses changes that name another user. " +
				$"Run 'bassia config set -key user.id -value {who.User}' (and unset BASSIA_USER).", data);
	}

	private static ServerConnection ServerOf(Monorepo monorepo) =>
		monorepo.Server ?? throw new MonorepoException("Tokens belong to a bassia-server: run this in a clone ('bassia clone -from <url>').");

	public static async Task<int> ListAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var tokens = await ServerOf(monorepo).GetAsync<List<Api.TokenReply>>("tokens");
		var now = DateTimeOffset.UtcNow;
		string Status(Api.TokenReply token) => token.Revoked is not null ? "revoked" : token.Expires is { } expires && expires <= now ? "expired" : "live";
		return Ok(invocation, $"{tokens.Count} token(s), {tokens.Count(token => Status(token) == "live")} live.", new Dictionary<string, object?>
		{
			["table"] = Table(["ID", "USER", "ROLE", "STATUS", "EXPIRES", "LAST USED", "LABEL"], tokens.Select(token => (IReadOnlyList<string>)
				[token.Id, token.User, token.Role, Status(token), Time(token.Expires) ?? "never", Time(token.LastUsed) ?? "", token.Label ?? ""])),
			["token"] = Tables(tokens, token => new Dictionary<string, object?>
			{
				["id"] = token.Id,
				["user"] = token.User,
				["role"] = token.Role,
				["status"] = Status(token),
				["label"] = token.Label,
				["created"] = Time(token.Created),
				["expires"] = Time(token.Expires),
				["last_used"] = Time(token.LastUsed),
				["revoked"] = Time(token.Revoked),
				["issued_by"] = token.IssuedBy
			})
		});
	}

	public static async Task<int> IssueAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		double? days = invocation.Get("expires-days") is { } text
			? double.Parse(text, System.Globalization.CultureInfo.InvariantCulture)
			: null;
		var issued = await ServerOf(monorepo).PostAsync<Api.TokenIssuedReply>("tokens/issue",
			new Api.TokenIssueRequest(invocation.Require("user"), invocation.Require("role"), invocation.Get("label"), days));
		var info = issued.Info;
		return Ok(invocation, $"Issued token {info.Id} for '{info.User}' ({info.Role}, {(info.Expires is { } expires ? "expires " + Time(expires) : "no expiry")}). " +
			$"It is shown only now: give it to them for 'bassia clone -from {monorepo.Url} -token <token>'.",
			new Dictionary<string, object?>
			{
				["token"] = issued.Token,
				["id"] = info.Id,
				["user"] = info.User,
				["role"] = info.Role,
				["expires"] = Time(info.Expires)
			});
	}

	public static async Task<int> RevokeAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var id = invocation.Require("id");
		var reply = await ServerOf(monorepo).PostAsync<Api.TokenRevokeReply>("tokens/revoke", new Api.TokenRevokeRequest(id));
		return reply.Revoked
			? Ok(invocation, $"Revoked token {id}: its next call is refused.", new Dictionary<string, object?> { ["id"] = id, ["revoked"] = true })
			: Fail(invocation, $"Token {id} was already revoked.", new Dictionary<string, object?> { ["id"] = id, ["revoked"] = false });
	}
}
