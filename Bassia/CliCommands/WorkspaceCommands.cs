namespace Bassia.CliCommands;

using Bassia.Cli;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Interop;
using static Bassia.CliCommands.Results;

/// <summary>
/// <c>bassia workspace ...</c>: a workspace per agentic run over the monorepo, instead of branches. Commits are implicit:
/// every command that reads a workspace snapshots its folder first.
/// </summary>
internal static class WorkspaceCommands
{
	public static async Task<int> CreateAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var name = invocation.Require("name");
		var path = invocation.Get("path") is { } given ? Path.GetFullPath(given) : monorepo.DefaultWorkspacePath(name);
		if (invocation.Get("on") is { } on)
		{
			// A stacked workspace starts from its parent's work as it is in the parent's folder now.
			await monorepo.Workspaces.SnapshotAsync(await monorepo.Repo.ResolveWorkspaceAsync(on));
		}

		// Stacked: the parent's context-spec unless -context is given (the service inherits it).
		var context = invocation.Get("on") is null || ContextSwitch(invocation) is not null ? await monorepo.ResolveContextAsync(ContextSwitch(invocation)) : null;
		var (state, local) = await monorepo.Workspaces.CreateAsync(name, path, invocation.Get("on"), invocation.Get("intent") ?? "", context: context,
			lazy: monorepo.IsLazy(invocation.Get("materialize")));
		var data = await WorkspaceAsync(monorepo.Repo, state);
		var files = Materialization(local, data);
		var onLine = state.Record.Parent is { } parent && await monorepo.Repo.FindWorkspaceAsync(parent) is { Record.IsLine: true };
		if (onLine)
		{
			data["line"] = invocation.Get("on");
		}

		return Ok(invocation, (state.Record.Parent is null
			? $"Created workspace '{name}' on mainline seq {state.Record.BaseSeq} in '{local.Root}'. Edit there; 'bassia workspace check' tells whether it can land."
			: onLine
				? $"Created workspace '{name}' on line '{invocation.Get("on")}' in '{local.Root}'. It lands into the line ('bassia line deliver' takes the line's work to mainline)."
				: $"Created workspace '{name}' stacked on '{invocation.Get("on")}' in '{local.Root}'. It lands after the workspace it is stacked on.") + files, data);
	}

	public static async Task<int> CloneAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var source = await monorepo.WorkspaceAsync(invocation.Require("from"));
		await monorepo.Workspaces.SnapshotAsync(source);
		var name = invocation.Require("name");
		var path = invocation.Get("path") is { } given ? Path.GetFullPath(given) : monorepo.DefaultWorkspacePath(name);
		var (state, local) = await monorepo.Workspaces.CloneAsync(source.Id, name, path,
			ContextSwitch(invocation) is { } given2 ? await monorepo.ExpandContextAsync(given2) : null, monorepo.IsLazy(invocation.Get("materialize")));
		var data = await WorkspaceAsync(monorepo.Repo, state);
		return Ok(invocation, $"Cloned workspace '{source.Name}' as '{name}' in '{local.Root}': same base and work, a new change." + Materialization(local, data), data);
	}

	public static async Task<int> CheckoutAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.Repo.ResolveWorkspaceAsync(invocation.Require("workspace"));
		var path = invocation.Get("path") is { } given ? Path.GetFullPath(given) : monorepo.DefaultWorkspacePath(state.Name);
		var local = await monorepo.Workspaces.CheckOutAsync(state, path, monorepo.IsLazy(invocation.Get("materialize")));
		var data = await WorkspaceAsync(monorepo.Repo, (await monorepo.Repo.FindWorkspaceAsync(state.Id))!);
		return Ok(invocation, $"Checked out workspace '{state.Name}' into '{local.Root}'." + Materialization(local, data), data);
	}

	/// <summary>The -context switch's rules, or null when it was not given (then the defaults apply).</summary>
	private static IReadOnlyList<string>? ContextSwitch(Invocation invocation) => invocation.Has("context") ? invocation.List("context") : null;

	/// <summary>
	/// <c>bassia workspace context [&lt;workspace&gt;] [-set|-add|-remove &lt;rules&gt;]</c>: shows or changes the workspace's
	/// context-spec, the paths it contains. A change is an operation of the workspace (undo reverts it); the folder here
	/// follows it.
	/// </summary>
	public static async Task<int> ContextAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var current = Core.Workspaces.ContextSpec.Of(state.Record.Context);
		var edits = new[] { "set", "add", "remove" }.Where(invocation.Has).ToList();
		if (edits.Count > 1)
		{
			return Fail(invocation, "Give one of -set, -add or -remove.");
		}

		if (edits.Count == 0)
		{
			var shown = await WorkspaceAsync(monorepo.Repo, state);
			await CountPathsAsync(monorepo, state, current, shown);
			return Ok(invocation, $"Workspace '{state.Name}' contains {current} ({shown["paths_in_context"]} file(s) of its tree).", shown);
		}

		var next = edits[0] switch
		{
			"set" => await monorepo.ExpandContextAsync(invocation.List("set")),
			"add" => current.IsAll ? current : current.Add((await monorepo.ExpandContextAsync(invocation.List("add"))).Patterns),
			_ => current.Remove(invocation.List("remove"))
		};
		var (after, result) = await monorepo.Workspaces.SetContextAsync(state, next);
		var data = await WorkspaceAsync(monorepo.Repo, after);
		await CountPathsAsync(monorepo, after, next, data);
		if (result is not null)
		{
			data["files_added"] = result.Added;
			data["files_removed"] = result.Removed;
		}

		var folder = result is null ? "" : $" Its folder here: {result.Added} file(s) added, {result.Removed} removed.";
		return Ok(invocation, current.Equals(next)
			? $"Workspace '{state.Name}' already contains {next}."
			: $"Workspace '{state.Name}' now contains {next} ({data["paths_in_context"]} file(s) of its tree).{folder} 'bassia workspace undo' reverts it.", data);
	}

	/// <summary>
	/// How many files of the workspace's working tree its context-spec contains (<c>paths_in_context</c>), and of those,
	/// how many are read-only (<c>paths_read_only</c>, reported when the spec has read-only rules). Reads trees in context only.
	/// </summary>
	private static async Task CountPathsAsync(Monorepo monorepo, WorkspaceState state, Core.Workspaces.ContextSpec context, Dictionary<string, object?> data)
	{
		var tree = (await monorepo.Repo.Objects.ReadCommitAsync(state.Record.Working)).Tree;
		var all = await monorepo.Repo.Trees.DiffAsync(null, tree, "", context.IsAll ? null : context.MayContainUnder);
		var files = all.Where(change => change.New is { } leaf && leaf.Kind != EntryKind.Tree && context.Contains(change.Path)).Select(change => change.Path).ToList();
		data["paths_in_context"] = files.Count;
		if (context.HasReadOnly)
		{
			data["paths_read_only"] = files.Count(path => !context.IsWritable(path));
		}
	}

	/// <summary>How a new folder's files were made: block-cloned from the clone cache (Dev Drive), or written; and what it contains.</summary>
	private static string Materialization(Core.Workspaces.LocalWorkspace local, Dictionary<string, object?> data)
	{
		data["files_in_folder"] = local.State.Entries.Count;
		data["materialize"] = local.IsLazy ? Core.Workspaces.Materialize.Lazy : Core.Workspaces.Materialize.Full;
		if (local.Provider is not Core.Workspaces.CheckoutProvider provider)
		{
			return "";
		}

		if (local.IsLazy)
		{
			data["files_placeholders"] = provider.Placeholders;
			return $" Lazy: {provider.Placeholders} file(s) are placeholders, fetched when first read or changed.";
		}

		data["files_cloned"] = provider.Materialized;
		data["files_written"] = provider.Written;
		var contains = local.State.Context.IsAll ? "" : $" It contains {local.State.Context} ({local.State.Entries.Count} file(s)); 'bassia workspace context -add <rules>' widens that.";
		return (provider.Materialized > 0 ? $" {provider.Materialized} file(s) cloned from the clone cache, {provider.Written} written." : "") + contains;
	}

	public static async Task<int> ListAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var all = invocation.Has("all");
		var limit = invocation.Int("limit", Repository.ClosedPage, 1);
		var workspaces = await monorepo.Repo.ListWorkspacesAsync(all, closedLimit: limit);
		var closed = workspaces.Count(state => !state.IsOpen);
		var entries = new List<IReadOnlyDictionary<string, object?>>();
		foreach (var state in workspaces)
		{
			entries.Add(await WorkspaceAsync(monorepo.Repo, state));
		}

		var data = new Dictionary<string, object?>
		{
			["table"] = Table(["NAME", "ID", "STATUS", "BASE", "ON", "RUN", "LAST LAND"], workspaces.Select(state => (IReadOnlyList<string>)
			[
				state.Name, state.Id, state.Record.Status, $"seq {state.Record.BaseSeq}",
				state.Record.Parent is { } parent ? workspaces.FirstOrDefault(other => other.Id == parent)?.Name ?? parent : "mainline",
				state.Record.Run is { } run ? (Agents.AgentRunner.IsAlive(run) ? "live" : run.Status) : "-",
				state.Record.LastLand?.Outcome ?? "-"
			])),
			["workspace"] = entries
		};
		// Closed workspaces come a page at a time, newest first: a monorepo keeps thousands of them.
		var more = all && closed >= limit ? $" Only the newest {limit} closed ones are listed; -limit <n> lists more." : "";
		return Ok(invocation, $"{workspaces.Count} {(all ? "" : "open ")}workspace(s).{more}", data);
	}

	/// <summary>
	/// <c>bassia workspace conflicts</c>: the live conflict overview - every open workspace with what a landing would do
	/// now, the paths two or more open workspaces change (whoever lands second meets the first) and the hot paths. The
	/// server's on a clone; reconciled on read in a local monorepo.
	/// </summary>
	public static async Task<int> ConflictsAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var overview = await monorepo.Overview.OverviewAsync();
		var data = new Dictionary<string, object?>
		{
			["main_seq"] = overview.MainSeq,
			["can_land"] = overview.CanLand,
			["blocked"] = overview.Blocked,
			["table"] = Table(["NAME", "OUTCOME", "BASE", "TOUCHED", "CONFLICTS", "OVERLAPS", "CURRENT"], overview.Workspaces.Select(workspace => (IReadOnlyList<string>)
			[
				workspace.Name, workspace.Outcome, $"seq {workspace.BaseSeq}", workspace.Touched.ToString(), workspace.Conflicts.Count.ToString(),
				workspace.Overlaps.Count.ToString(), workspace.Current ? "yes" : "no"
			])),
			["workspace"] = overview.Workspaces.Select(workspace => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["name"] = workspace.Name,
				["id"] = workspace.Workspace,
				["owner"] = workspace.Owner,
				["status"] = workspace.Status,
				["base_seq"] = workspace.BaseSeq,
				["running"] = workspace.Running,
				["outcome"] = workspace.Outcome,
				["message"] = workspace.Message,
				["reconciled_seq"] = workspace.ReconciledSeq,
				["current"] = workspace.Current,
				["touched"] = workspace.Touched,
				["merged"] = workspace.Merged.ToList(),
				["overlaps"] = workspace.Overlaps.ToList(),
				["conflict"] = workspace.Conflicts.Select(conflict => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
				{
					["path"] = conflict.Path,
					["case"] = conflict.Case,
					["policy"] = conflict.Policy,
					["detail"] = conflict.Detail
				}).ToList()
			}).ToList(),
			["overlap"] = overview.Overlaps.Select(overlap => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["path"] = overlap.Path,
				["workspaces"] = overlap.Workspaces.ToList()
			}).ToList(),
			["hot_path"] = overview.HotPaths.Select(hot => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["path"] = hot.Path,
				["workspaces"] = hot.Workspaces,
				["conflicts"] = hot.Conflicts,
				["refused"] = hot.Refused
			}).ToList()
		};
		return Ok(invocation, $"{overview.Workspaces.Count} open workspace(s) on mainline seq {overview.MainSeq}: {overview.CanLand} can land, " +
			$"{overview.Blocked} blocked; {overview.Overlaps.Count} path(s) changed by more than one.", data);
	}

	public static async Task<int> OverlapsAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var overview = await new ContextOverview(monorepo.Repo).ComputeAsync();
		static string Name(ContextEntry entry) => entry.State.Name;
		var data = new Dictionary<string, object?>
		{
			["main_seq"] = overview.Seq,
			["files"] = overview.Files,
			["whole_monorepo"] = overview.Unnarrowed,
			["table"] = Table(["KIND", "A", "B", "BOTH WRITE", "A WRITES, B READS", "B WRITES, A READS", "EXAMPLES"], overview.Overlaps.Select(overlap => (IReadOnlyList<string>)
			[
				overlap.Kind, Name(overlap.A), Name(overlap.B), overlap.BothWrite.ToString(), overlap.AWritesBReads.ToString(), overlap.BWritesAReads.ToString(),
				string.Join(", ", overlap.BothWriteExamples.Concat(overlap.AWritesBReadsExamples).Concat(overlap.BWritesAReadsExamples).Distinct().Take(ContextOverview.Examples))
			])),
			["context"] = overview.Entries.Select(entry => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["name"] = Name(entry),
				["id"] = entry.State.Id,
				["kind"] = entry.Kind,
				["line"] = entry.Line?.Name,
				["owner"] = entry.State.Record.Owner,
				["context"] = entry.Spec.IsAll ? new List<string> { "all" } : entry.Spec.Patterns.ToList(),
				["writable"] = entry.Spec.IsAll ? new List<string> { "all" } : entry.Spec.WritablePatterns.ToList(),
				["read_only"] = entry.Spec.ReadOnlyPatterns.ToList(),
				["writable_files"] = entry.WritableFiles,
				["read_only_files"] = entry.ReadOnlyFiles
			}).ToList(),
			["overlap"] = overview.Overlaps.Select(overlap => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["kind"] = overlap.Kind,
				["a"] = Name(overlap.A),
				["b"] = Name(overlap.B),
				["both_write"] = overlap.BothWrite,
				["both_write_examples"] = overlap.BothWriteExamples.ToList(),
				["a_writes_b_reads"] = overlap.AWritesBReads,
				["a_writes_b_reads_examples"] = overlap.AWritesBReadsExamples.ToList(),
				["b_writes_a_reads"] = overlap.BWritesAReads,
				["b_writes_a_reads_examples"] = overlap.BWritesAReadsExamples.ToList()
			}).ToList()
		};
		var message = $"{overview.Entries.Count} open line(s) and workspace(s) over {overview.Files} file(s) of mainline seq {overview.Seq}: " +
			$"{overview.Overlaps.Count} overlap(s)" + (overview.Unnarrowed > 0 ? $"; {overview.Unnarrowed} hold the whole monorepo and are not paired." : ".");
		if (invocation.Get("path") is { Length: > 0 } path)
		{
			var access = overview.Lookup(path);
			data["path"] = path;
			data["access"] = access.Select(a => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["name"] = Name(a.Entry),
				["kind"] = a.Entry.Kind,
				["access"] = a.Access
			}).ToList();
			message += $" {path}: {access.Count(a => a.Access == "write")} may write it, {access.Count(a => a.Access == "read")} only read it.";
		}

		return Ok(invocation, message, data);
	}

	public static async Task<int> ShowAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		state = (await monorepo.Workspaces.SnapshotAsync(state)).Workspace;
		var data = await WorkspaceAsync(monorepo.Repo, state);
		var records = await DiffAsync(monorepo, state);
		data["changes"] = Summary(records);
		data["local"] = monorepo.Workspaces.Local(state) is not null;
		return Ok(invocation, $"Workspace '{state.Name}' ({state.Record.Status}) on {(state.Record.Parent is null ? "mainline" : "workspace " + state.Record.Parent)} " +
			$"seq {state.Record.BaseSeq}: {Summary(records)}.", data);
	}

	private static async Task<IReadOnlyList<DiffRecord>> DiffAsync(Monorepo monorepo, WorkspaceState state)
	{
		var baseTree = (await monorepo.Repo.Objects.ReadCommitAsync(state.Record.Base)).Tree;
		var workingTree = (await monorepo.Repo.Objects.ReadCommitAsync(state.Record.Working)).Tree;
		return await monorepo.Repo.Diffs.DiffAsync(baseTree, workingTree);
	}

	public static async Task<int> StatusAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var snapshot = await monorepo.Workspaces.SnapshotAsync(state);
		state = snapshot.Workspace;
		var records = await DiffAsync(monorepo, state);
		// A conflict whose file was edited but still holds markers is stored as text; it is as unresolved as before.
		var unresolved = monorepo.Workspaces.Unresolved(state).ToHashSet(StringComparer.Ordinal);
		bool IsConflict(DiffRecord record) => record.New is not null && (record.New.Kind == EntryKind.Conflict || unresolved.Contains(record.Path));
		var conflicts = records.Where(IsConflict).Select(record => record.Path).ToList();
		var data = new Dictionary<string, object?>
		{
			["workspace"] = state.Name,
			["status"] = state.Record.Status,
			["base_seq"] = state.Record.BaseSeq,
			["snapshotted"] = snapshot.Changes.Count,
			["hashed"] = snapshot.Hashed,
			["conflicts"] = conflicts.Count == 0 ? null : conflicts,
			["table"] = Table(["STATUS", "PATH", "SIZE"], records.Select(record => (IReadOnlyList<string>)
			[
				IsConflict(record) ? "conflict" : record.Status,
				record.OldPath is null ? record.Path : $"{record.OldPath} -> {record.Path}",
				record.New is null ? "-" : Size(record.New.Size)
			])),
			["change"] = Tables(records, Diff)
		};
		return Ok(invocation, $"Workspace '{state.Name}' against its base (seq {state.Record.BaseSeq}): {Summary(records)}" +
			$"{(conflicts.Count > 0 ? $"; {conflicts.Count} unresolved conflict(s): edit each file, remove its marker lines, then land" : "")}.{ClosedNote(monorepo, state)}", data);
	}

	/// <summary>What to know about the folder of a workspace that is no longer open, and how to go on; empty for an open one.</summary>
	private static string ClosedNote(Monorepo monorepo, WorkspaceState state) => state.IsOpen
		? ""
		: (monorepo.Workspaces.Local(state) is { } local ? $" It is {state.Record.Status}: edits in '{local.Root}' are no longer recorded." : $" It is {state.Record.Status}.") +
			" Go on in a new workspace ('bassia workspace create -name <name>')" +
			(monorepo.Workspaces.Local(state) is null ? "." : $"; 'bassia workspace close {state.Name} -remove' deletes this folder.");

	public static async Task<int> SnapshotAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		if (!state.IsOpen)
		{
			return Fail(invocation, $"Workspace '{state.Name}' is {state.Record.Status}, so nothing was snapshotted.{ClosedNote(monorepo, state)}");
		}

		var snapshot = await monorepo.Workspaces.SnapshotAsync(state);
		if (!snapshot.Local)
		{
			return Fail(invocation, $"Workspace '{state.Name}' has no folder on this machine; 'bassia workspace checkout {state.Name}' makes one.");
		}

		return Ok(invocation, snapshot.Changed
				? $"Snapshotted {snapshot.Changes.Count} changed path(s) of workspace '{state.Name}' ({snapshot.Hashed} hashed)."
				: $"Workspace '{state.Name}' has no changes since its last snapshot.",
			new Dictionary<string, object?>
			{
				["workspace"] = state.Name,
				["working"] = snapshot.Workspace.Record.Working.Hex,
				["hashed"] = snapshot.Hashed,
				["path"] = snapshot.Changes.Select(change => change.Path).ToList()
			});
	}

	public static async Task<int> DescribeAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var updated = await monorepo.Workspaces.Service.DescribeAsync(state.Id, invocation.Require("intent"), monorepo.User);
		return Ok(invocation, $"Workspace '{state.Name}' now says: {Short(invocation.Require("intent"))}", await WorkspaceAsync(monorepo.Repo, updated));
	}

	public static async Task<int> DiffAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		state = (await monorepo.Workspaces.SnapshotAsync(state)).Workspace;
		var records = (await DiffAsync(monorepo, state)).Where(record => invocation.Get("path") is not { } path || PathNames.IsUnder(record.Path, PathNames.Normalize(path))).ToList();
		var data = new Dictionary<string, object?> { ["workspace"] = state.Name, ["change"] = Tables(records, Diff) };
		if (invocation.Has("patch"))
		{
			var text = new System.Text.StringBuilder();
			var files = new List<IReadOnlyDictionary<string, object?>>();
			foreach (var record in records)
			{
				var patch = await monorepo.Repo.Diffs.PatchAsync(record);
				files.Add(new Dictionary<string, object?>
				{
					["path"] = record.Path,
					["added"] = patch.Added,
					["deleted"] = patch.Deleted,
					["rewritten"] = patch.Rewritten,
					["binary"] = patch.Binary,
					["summary"] = patch.Summary
				});
				text.Append(PatchText(record, patch));
			}

			ForPerson(data, records);
			data["file"] = files;
			data["patch"] = new TomlText(text.Length == 0 ? "(no changes)" : text.ToString());
		}
		else
		{
			data["stat"] = Table(["STATUS", "PATH", "OLD", "NEW"], records.Select(record => (IReadOnlyList<string>)
			[
				record.Status, record.OldPath is null ? record.Path : $"{record.OldPath} -> {record.Path}",
				record.Status == ChangeStatus.Mode ? (record.Old!.Executable ? "100755" : "100644") : record.Old is null ? "-" : Size(record.Old.Size),
				record.Status == ChangeStatus.Mode ? (record.New!.Executable ? "100755" : "100644") : record.New is null ? "-" : Size(record.New.Size)
			]));
		}

		return Ok(invocation, $"Workspace '{state.Name}' against its base: {Summary(records)}.", data);
	}

	private static LandRequest Request(Invocation invocation, WorkspaceState state, bool dryRun) =>
		new(state.Id, invocation.Has("strict"), invocation.List("reads"), LeaseTokens(invocation), invocation.Has("keep"), dryRun);

	internal static IReadOnlyList<LeaseToken> LeaseTokens(Invocation invocation) => invocation.List("lease-token").Select(item =>
	{
		var parts = item.Split(':');
		return parts.Length == 2 && long.TryParse(parts[1], out var token) ? new LeaseToken(parts[0], token) : throw invocation.Usage($"'{item}' is not <lease-id>:<token>.");
	}).ToList();

	public static async Task<int> CheckAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var result = await monorepo.Workspaces.LandAsync(state, Request(invocation, state, dryRun: true), invocation.Has("allow-markers"));
		var data = Land(result);
		data["workspace"] = state.Name;
		data["can_land"] = result.Outcome is LandOutcome.WouldLand or LandOutcome.Nothing;
		data["next"] = await NextAsync(monorepo, state, result);
		return Ok(invocation, result.Message, data);
	}

	/// <summary>The command that takes a refused (or possible) landing further, or null when there is none to name.</summary>
	private static async Task<string?> NextAsync(Monorepo monorepo, WorkspaceState state, LandResult result)
	{
		switch (result.Outcome)
		{
			case LandOutcome.WouldLand:
				return $"bassia workspace land {state.Name}";
			case LandOutcome.NeedsReplay:
				var recipe = (await monorepo.Repo.Objects.ReadCommitAsync(state.Record.Working)).Recipe;
				return recipe is not null && (recipe.Prompt ?? recipe.Command) is not null
					? $"bassia agent replay {state.Name}   (or: bassia workspace sync {state.Name}, resolve, land)"
					: $"bassia workspace sync {state.Name}, resolve what it reports, then bassia workspace land {state.Name}";
			case LandOutcome.Conflict:
				return result.Conflicts.Any(conflict => conflict.Case == "unresolved")
					? $"resolve the conflicts in '{state.Record.Path}', then bassia workspace land {state.Name}"
					: $"bassia workspace sync {state.Name}, resolve the conflicts in '{state.Record.Path}', then bassia workspace land {state.Name}";
			case LandOutcome.Rejected when result.Conflicts.FirstOrDefault(conflict => conflict.Case == "line") is { } owned:
				var lines = (await new LineService(monorepo.Repo).ListAsync()).ToList();
				return LineService.OwnerOf(lines, owned.Path) is { } owner
					? $"bassia workspace create <name> -on {owner.Name}, make the change there, then bassia workspace land <name> and bassia line deliver {owner.Name}"
					: null;
			case LandOutcome.Rejected when result.Conflicts.Any(conflict => conflict.Policy == LeaseEnforcement.LeaseRequired):
				var policy = await RepoPolicy.LoadAsync(monorepo.Repo.Trees, (await monorepo.Repo.GetMainAsync()).Tree);
				var prefixes = result.Conflicts.Select(conflict => policy.LeasePrefixFor(conflict.Path)).OfType<string>().Distinct().ToList();
				return string.Join(", ", prefixes.Select(prefix => $"bassia lease acquire {prefix} -workspace {state.Name}")) +
					$", then bassia workspace land {state.Name} -lease-token <id>:<token> (each acquire prints its own as land_with)";
			default:
				return null;
		}
	}

	public static async Task<int> LandAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var result = await monorepo.Workspaces.LandAsync(state, Request(invocation, state, dryRun: false), invocation.Has("allow-markers"));
		var data = Land(result);
		data["workspace"] = state.Name;
		if (!LandOutcome.IsSuccess(result.Outcome))
		{
			data["next"] = await NextAsync(monorepo, state, result);
			return Fail(invocation, result.Message, data);
		}

		var after = await monorepo.Repo.FindWorkspaceAsync(state.Id) ?? state;
		return Ok(invocation, result.Message + (after.IsOpen ? "" : ClosedNote(monorepo, after)), data);
	}

	public static async Task<int> SyncAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var result = await monorepo.Workspaces.SyncAsync(state, MergeDrivers.Semantic(monorepo.Config.Get("merge.semantic_driver")));
		var data = new Dictionary<string, object?>
		{
			["workspace"] = state.Name,
			["moved"] = result.Moved,
			["from_seq"] = result.FromSeq,
			["to_seq"] = result.ToSeq,
			["conflicts"] = result.Conflicts.ToList(),
			["merged"] = result.Merged.ToList()
		};
		return Ok(invocation, !result.Moved
			? $"Workspace '{state.Name}' is already on its newest base (seq {result.ToSeq})."
			: result.Conflicts.Count == 0
				? $"Rebased workspace '{state.Name}' from seq {result.FromSeq} onto seq {result.ToSeq}{(result.Merged.Count > 0 ? $", {result.Merged.Count} path(s) merged" : "")}."
				: $"Rebased workspace '{state.Name}' onto seq {result.ToSeq} with {result.Conflicts.Count} conflict(s), written with markers: {string.Join(", ", result.Conflicts.Take(5))}{(result.Conflicts.Count > 5 ? ", ..." : "")}. " +
					"Edit each file to what it should be, remove the marker lines, then land.", data);
	}

	public static async Task<int> UndoAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var (after, oldTree, newTree) = await monorepo.Workspaces.UndoAsync(state);
		var changed = await monorepo.Repo.Trees.DiffAsync(oldTree, newTree);
		var undone = after.Operation.Description;
		var done = undone.StartsWith("redo ", StringComparison.Ordinal) ? $"Redid '{undone[5..]}'" : $"Undid '{undone[5..]}'";
		var reopened = !state.IsOpen && after.IsOpen ? $" The workspace is open again{(state.Record.Status == WorkspaceStatus.Landed ? "; what it landed stays on mainline" : "")}." : "";
		return Ok(invocation, $"{done} in workspace '{state.Name}' ({changed.Count} path(s) changed). Undo again to go back.{reopened}",
			await WorkspaceAsync(monorepo.Repo, after));
	}

	public static async Task<int> RestoreAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var op = await ResolveOperationAsync(monorepo, state, invocation.Require("op"));
		var (after, _, _) = await monorepo.Workspaces.RestoreAsync(state, op);
		return Ok(invocation, $"Restored workspace '{state.Name}' to operation {op.Short}.", await WorkspaceAsync(monorepo.Repo, after));
	}

	/// <summary>An operation of the workspace's log by its seq, or by a prefix of its id of at least 4 characters.</summary>
	private static async Task<ObjectId> ResolveOperationAsync(Monorepo monorepo, WorkspaceState state, string reference)
	{
		var entries = await monorepo.Repo.LogAsync(HeadName.Workspace(state.Id)).ToListAsync();
		var bySeq = long.TryParse(reference, out var seq) ? entries.Where(entry => entry.Operation.Seq == seq).ToList() : [];
		var byId = reference.Length >= 4 ? entries.Where(entry => entry.Id.Hex.StartsWith(reference, StringComparison.OrdinalIgnoreCase)).ToList() : [];
		var matches = bySeq.Count > 0 ? bySeq : byId;
		return matches.Count switch
		{
			1 => matches[0].Id,
			0 => throw new MonorepoException($"No operation '{reference}' in workspace '{state.Name}' (give its seq, or 4+ characters of its id). Run 'bassia workspace log {state.Name}'."),
			_ => throw new MonorepoException($"'{reference}' matches several operations of workspace '{state.Name}'; give more of the id.")
		};
	}

	public static async Task<int> LogAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var limit = invocation.Int("limit", 50, 1);
		var entries = await monorepo.Repo.LogAsync(HeadName.Workspace(state.Id), limit).ToListAsync();
		return Ok(invocation, $"{entries.Count} operation(s) of workspace '{state.Name}', newest first. 'bassia workspace restore -op <id>' returns to one.",
			new Dictionary<string, object?>
			{
				["table"] = Table(["SEQ", "OPERATION", "TIME", "BY", "DESCRIPTION"], entries.Select(entry => (IReadOnlyList<string>)
					[entry.Operation.Seq.ToString(), entry.Id.Short, Time(entry.Operation.Time), entry.Operation.Agent ?? "-", entry.Operation.Description])),
				["operation"] = Tables(entries, Operation)
			});
	}

	public static async Task<int> CloseAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		if (invocation.Has("remove") && !invocation.Has("force"))
		{
			// An open workspace's edits are recorded first, as every command does; a closed one records nothing any more.
			state = (await monorepo.Workspaces.SnapshotAsync(state)).Workspace;
			if (await monorepo.Workspaces.UnrecordedAsync(state) is { Count: > 0 } lost)
			{
				return Fail(invocation, $"Workspace '{state.Name}' is {state.Record.Status}, and its folder has {lost.Count} edit(s) that are recorded nowhere: " +
					$"{Core.Workspaces.ContextBoundaryException.List(lost)}. Copy them into an open workspace, or delete them with the folder: 'bassia workspace close {state.Name} -remove -force'.",
					new Dictionary<string, object?> { ["workspace"] = state.Name, ["path"] = lost });
			}
		}

		var closed = await monorepo.Workspaces.Service.CloseAsync(state.Id, invocation.Has("abandon"), monorepo.User);
		var removed = false;
		if (invocation.Has("remove"))
		{
			removed = monorepo.Workspaces.Local(state) is not null;
			await monorepo.Workspaces.RemoveDirectoryAsync(state);
		}
		else
		{
			// A closed workspace's lazy folder is no longer served; its files stay in the backing directory.
			await monorepo.Workspaces.UnmountAsync(state);
		}

		var elsewhere = invocation.Has("remove") && !removed && state.Record.Path is { } left ? $" Its folder '{left}' on {state.Record.Host} belongs to another client or is gone: nothing was removed here." : "";
		return Ok(invocation, $"Workspace '{state.Name}' is {closed.Record.Status}{(removed ? " and its folder is removed" : "")}.{elsewhere} Its operations stay recoverable until retention ends.",
			await WorkspaceAsync(monorepo.Repo, closed));
	}

	/// <summary><c>bassia workspace revert [&lt;workspace&gt;] (-path &lt;p&gt;,... | -all)</c>: drops edits of the folder that no snapshot holds.</summary>
	public static async Task<int> RevertAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		if (invocation.Has("path") == invocation.Has("all"))
		{
			return Fail(invocation, "Say which edits to drop: -path <files or folders>, or -all.");
		}

		var reverted = await monorepo.Workspaces.RevertAsync(state, invocation.Has("all") ? null : invocation.List("path"));
		var count = reverted.Restored.Count + reverted.Removed.Count;
		var done = string.Join(" ", new[]
		{
			reverted.Restored.Count > 0 ? $"Put {reverted.Restored.Count} file(s) of workspace '{state.Name}' back as last recorded: {Core.Workspaces.ContextBoundaryException.List(reverted.Restored)}." : "",
			reverted.Removed.Count > 0 ? $"Removed {reverted.Removed.Count} new file(s) that were not recorded: {Core.Workspaces.ContextBoundaryException.List(reverted.Removed)}." : ""
		}.Where(text => text.Length > 0));
		return Ok(invocation, count == 0
				? $"Nothing to put back in workspace '{state.Name}': those files are as last recorded. 'bassia workspace undo' takes back what is recorded."
				: done,
			new Dictionary<string, object?> { ["workspace"] = state.Name, ["restored"] = reverted.Restored, ["removed"] = reverted.Removed });
	}

	/// <summary><c>bassia workspace mount [&lt;workspace&gt;]</c>: serves a lazy folder again (after a restart).</summary>
	public static async Task<int> MountAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		var local = monorepo.Workspaces.Local(state) ?? throw new MonorepoException($"Workspace '{state.Name}' has no folder on this machine; 'bassia workspace checkout {state.Name}' makes one.");
		if (!local.IsLazy)
		{
			return Ok(invocation, $"Workspace '{state.Name}' has a full folder in '{local.Root}'; there is nothing to mount.", await WorkspaceAsync(monorepo.Repo, state));
		}

		await monorepo.Workspaces.MountAsync(state);
		return Ok(invocation, $"The lazy folder of workspace '{state.Name}' is served at '{local.Root}'.", await WorkspaceAsync(monorepo.Repo, state));
	}

	/// <summary><c>bassia workspace unmount [&lt;workspace&gt;]</c>: stops serving a lazy folder.</summary>
	public static async Task<int> UnmountAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.WorkspaceAsync(invocation.Get("workspace"));
		await monorepo.Workspaces.UnmountAsync(state);
		return Ok(invocation, $"Workspace '{state.Name}''s lazy folder is not served now ('bassia workspace mount' serves it again).", await WorkspaceAsync(monorepo.Repo, state));
	}

	/// <summary>
	/// <c>bassia workspace serve &lt;workspace&gt;</c> (internal): serves a lazy folder in the foreground until it is
	/// unmounted, hydrating placeholders as they are first used. <c>workspace mount</c> starts it in the background.
	/// </summary>
	public static async Task<int> ServeAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await monorepo.Repo.ResolveWorkspaceAsync(invocation.Require("workspace"));
		var local = monorepo.Workspaces.Local(state) is { IsLazy: true } found
			? found
			: throw new MonorepoException($"Workspace '{state.Name}' has no lazy folder on this machine.");
		var logFile = Lazy.LazyFolders.LogFile(monorepo, state.Id);
		// Shared, so the log can be read (and the folder's state removed) while the server writes it (Windows locks otherwise).
		await using var log = new StreamWriter(new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
		void Log(string line)
		{
			lock (log)
			{
				log.WriteLine($"{DateTimeOffset.UtcNow:O} {line}");
			}
		}

		var hydrator = new Lazy.Hydrator(monorepo.Repo, local, Log);
		if (OperatingSystem.IsWindows())
		{
			var projfs = new Lazy.ProjFsServer(local.Files, local.Root, Lazy.ProjFsServer.ControlDirectory(local.StateFile), hydrator.Hydrate, Log);
			projfs.Run();
			return Ok(invocation, $"Served '{local.Root}' until it was stopped; {projfs.Hydrated} placeholder(s) hydrated.",
				new Dictionary<string, object?> { ["hydrated"] = projfs.Hydrated });
		}

		var server = new Lazy.FuseServer(local.Files, hydrator.Hydrate, Log);
		var exit = server.Run(local.Root);
		return exit == 0
			? Ok(invocation, $"Served '{local.Root}' until it was unmounted; {server.Hydrated} placeholder(s) hydrated.", new Dictionary<string, object?> { ["hydrated"] = server.Hydrated })
			: Fail(invocation, $"The FUSE loop of '{local.Root}' ended with {exit}.");
	}
}
