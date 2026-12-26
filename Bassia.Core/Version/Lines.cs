namespace Bassia.Core.Version;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Workspaces;

/// <summary>
/// What landing a workspace into its line would do: the outcome, the paths it touches, what blocks it, the merged paths
/// and the line tree after it (null when it cannot land).
/// </summary>
public sealed record LinePlan(string Outcome, string Message, IReadOnlyList<string> Touched, IReadOnlyList<PathConflict> Conflicts,
	IReadOnlyList<string> Merged, ObjectId? Tree);

/// <summary>
/// The decision of a landing into a subtree line (bassia-f4e993e8). A line has no path index of its own, so the
/// workspace's change is merged onto the line's tree with the three-way tree merge <c>sync</c> uses, under the conflict
/// policies of the line's <c>.bassia.toml</c>: a path both rewrote is merged by <c>textmerge</c>, and otherwise refused
/// as <c>needs-replay</c> (or <c>conflict</c> under that policy). The workspace may only change what the line's
/// context-spec makes writable - its subtree.
/// </summary>
public sealed class LinePlanner(Repository repo)
{
	public async Task<LinePlan> PlanAsync(WorkspaceRecord child, WorkspaceState line, bool strict = false, IReadOnlyList<string>? readSet = null,
		CancellationToken ct = default)
	{
		var childBase = await repo.Objects.ReadCommitAsync(child.Base, ct);
		var childWorking = await repo.Objects.ReadCommitAsync(child.Working, ct);
		var touched = await repo.Trees.DiffAsync(childBase.Tree, childWorking.Tree, "", ct);
		var paths = touched.Select(change => change.Path).ToList();
		LinePlan Refused(string outcome, string message, IReadOnlyList<PathConflict>? conflicts = null) =>
			new(outcome, message, paths, conflicts ?? [], [], null);

		if (LandingPlanner.RefusalFor(child, touched) is { } refused)
		{
			return Refused(refused.Outcome, refused.Message, refused.Conflicts);
		}

		var spec = ContextSpec.Of(line.Record.Context);
		var outside = paths.Where(path => !spec.IsWritable(path)).ToList();
		if (outside.Count > 0)
		{
			return Refused(LandOutcome.Rejected,
				$"Workspace '{child.Name}' changes {outside.Count} path(s) outside line '{line.Name}''s subtree ({ContextBoundaryException.List(outside)}); " +
				"a line takes changes to its writable paths only.",
				outside.Select(path => new PathConflict(path, "line", "subtree", $"not writable in line '{line.Name}' ({spec})")).ToList());
		}

		var lineWorking = await repo.Objects.ReadCommitAsync(line.Record.Working, ct);
		if (strict)
		{
			// The read set holds while every declared prefix is what the workspace started from.
			var moved = new List<PathConflict>();
			foreach (var prefix in readSet ?? [])
			{
				var normalized = PathNames.Normalize(prefix);
				var before = await repo.Trees.GetAsync(childBase.Tree, normalized, ct);
				var now = await repo.Trees.GetAsync(lineWorking.Tree, normalized, ct);
				if (before?.Id != now?.Id)
				{
					moved.Add(new PathConflict(normalized, "read-set", "strict", $"changed in line '{line.Name}' since the workspace's base"));
				}
			}

			if (moved.Count > 0)
			{
				return Refused(LandOutcome.NeedsReplay, $"{moved.Count} path(s) of the read set changed since the workspace's base; sync and land again.", moved);
			}
		}

		if (line.Record.Working == child.Base)
		{
			return new LinePlan(LandOutcome.WouldLand, $"Workspace '{child.Name}' can land into line '{line.Name}': {paths.Count} touched path(s), no conflicts.",
				paths, [], [], childWorking.Tree);
		}

		var policy = await RepoPolicy.LoadAsync(repo.Trees, lineWorking.Tree, ct);
		var resolver = new ConflictResolver(repo.Objects, policy);
		var merge = await repo.Trees.MergeAsync(childBase.Tree, childWorking.Tree, lineWorking.Tree,
			(path, b, o, t) => resolver.ResolveAsync(path, b, o, t, ct), ct);
		var merged = merge.Resolved.Select(item => $"{item.Path} ({item.How})").ToList();
		if (merge.Conflicts.Count > 0)
		{
			var conflicts = merge.Conflicts.Select(path => new PathConflict(path, "both-rewrote", policy.PolicyFor(path),
				$"line '{line.Name}' changed it after the workspace's base")).ToList();
			var replay = conflicts.Any(conflict => conflict.Policy != ConflictPolicy.Conflict);
			return new LinePlan(replay ? LandOutcome.NeedsReplay : LandOutcome.Conflict,
				replay
					? $"{conflicts.Count} path(s) changed in line '{line.Name}' since the workspace's base; replay the task on the line or sync and resolve."
					: $"{conflicts.Count} path(s) conflict with line '{line.Name}'; sync the workspace to store the conflicts, resolve them, then land.",
				paths, conflicts, merged, null);
		}

		return new LinePlan(LandOutcome.WouldLand, merge.Tree == lineWorking.Tree
				? $"Workspace '{child.Name}' would land into line '{line.Name}' without changing it: its changes are already there."
				: $"Workspace '{child.Name}' can land into line '{line.Name}': {paths.Count} touched path(s), no conflicts{(merged.Count > 0 ? $", {merged.Count} merged" : "")}.",
			paths, [], merged, merge.Tree);
	}
}

/// <summary>A landing into a line as its log shows it: the line seq, the landed commit (change id, intent, author) and whether it reached mainline.</summary>
public sealed record LineLanding(long LineSeq, ObjectId Commit, Commit Landed, bool Delivered, IReadOnlyList<string> Paths);

/// <summary>
/// Subtree lines (bassia-f4e993e8): long-lived workspaces whose context-spec's writable rules are a subtree the line
/// owns. Workspaces stacked on a line land into it (<see cref="LandingService"/>), and the line delivers them to mainline
/// in batches. While a line is open, mainline refuses landings from elsewhere that touch its subtree.
/// </summary>
public sealed class LineService(Repository repo)
{
	/// <summary>Opens a line on mainline's head, owning the writable part of <paramref name="context"/>.</summary>
	public async Task<WorkspaceState> CreateAsync(string name, string owner, ContextSpec context, string intent = "", string? path = null, string? host = null,
		CancellationToken ct = default)
	{
		if (context.IsAll || !context.HasWritable)
		{
			throw new VersionException($"A line needs a context-spec with writable rules naming its subtree (such as api/,~*: owns api/, reads the rest); '{context}' names none.");
		}

		await CheckOverlapAsync(name, context, null, ct);
		var service = new WorkspaceService(repo);
		var created = await service.CreateAsync(name, owner, intent: intent.Length > 0 ? intent : $"Line '{name}'", path: path, host: host, context: context, ct: ct);
		return await repo.UpdateWorkspaceAsync(created.Id, current =>
			Task.FromResult<(WorkspaceRecord, string)?>((current.Record with { Line = LineState.New }, $"line over {string.Join(",", context.WritablePatterns)}")),
			owner, null, ct);
	}

	/// <summary>The open lines, oldest first; lines created in the same millisecond by name (their ids are random).</summary>
	public async Task<IReadOnlyList<WorkspaceState>> ListAsync(CancellationToken ct = default)
	{
		var summaries = (await repo.Workspaces.ListAsync(true, ct: ct)).Where(summary => summary.IsLine).ToList();
		return (await repo.StatesAsync(summaries, ct)).Where(state => state.Record.IsLine)
			.OrderBy(state => state.Record.Created).ThenBy(state => state.Name, StringComparer.Ordinal).ToList();
	}

	/// <summary>A line by name or id; fails when it is not a line.</summary>
	public async Task<WorkspaceState> ResolveAsync(string reference, CancellationToken ct = default)
	{
		var state = await repo.ResolveWorkspaceAsync(reference, ct);
		return state.Record.IsLine ? state : throw new VersionException($"Workspace '{state.Name}' is not a line ('bassia line list' shows the lines).");
	}

	/// <summary>The open workspaces stacked on <paramref name="line"/>.</summary>
	public async Task<IReadOnlyList<WorkspaceSummary>> MembersAsync(WorkspaceState line, CancellationToken ct = default) =>
		(await repo.Workspaces.ListAsync(true, ct: ct)).Where(summary => summary.Parent == line.Id).ToList();

	/// <summary>
	/// The landings into a line, newest first, at most <paramref name="limit"/>: those pending delivery from the line's
	/// record, and the delivered ones from the delivery commits on mainline (their extra parents).
	/// </summary>
	public async Task<IReadOnlyList<LineLanding>> LogAsync(WorkspaceState line, int limit = 50, CancellationToken ct = default)
	{
		var state = line.Record.Line ?? throw new VersionException($"Workspace '{line.Name}' is not a line.");
		var log = new List<LineLanding>();
		var seq = state.Seq;
		foreach (var id in state.Pending.Reverse())
		{
			if (log.Count >= limit)
			{
				return log;
			}

			log.Add(await LandingAsync(seq--, id, false, ct));
		}

		// Delivered landings: walk the line's own operations back for the commits its deliveries landed.
		var op = line.Operation;
		var head = line.Head;
		while (log.Count < limit && seq > 0)
		{
			var view = await repo.Objects.ReadViewAsync(op.View, ct);
			if (view.Workspace?.LastLand is { Outcome: LandOutcome.Landed, Commit: { } delivered } land && view.Workspace.Line is { } at
				&& at.LastDeliveryMainSeq == land.Seq && op.Description.StartsWith("delivered", StringComparison.Ordinal))
			{
				var commit = await repo.Objects.ReadCommitAsync(delivered, ct);
				foreach (var id in commit.Parents.Skip(1).Reverse())
				{
					if (log.Count >= limit || seq <= 0)
					{
						break;
					}

					log.Add(await LandingAsync(seq--, id, true, ct));
				}
			}

			if (op.Parents.Count == 0)
			{
				break;
			}

			head = op.Parents[0];
			op = await repo.Objects.ReadOperationAsync(head, ct);
		}

		return log;
	}

	private async Task<LineLanding> LandingAsync(long seq, ObjectId id, bool delivered, CancellationToken ct)
	{
		var commit = await repo.Objects.ReadCommitAsync(id, ct);
		var before = commit.Parents.Count > 0 ? (await repo.Objects.ReadCommitAsync(commit.Parents[0], ct)).Tree : (ObjectId?)null;
		var paths = (await repo.Trees.DiffAsync(before, commit.Tree, "", ct)).Select(change => change.Path).ToList();
		return new LineLanding(seq, id, commit, delivered, paths);
	}

	/// <summary>Closes a line; refused while it holds undelivered landings, unless <paramref name="abandon"/>.</summary>
	public async Task<WorkspaceState> CloseAsync(string reference, bool abandon, string? agent, CancellationToken ct = default)
	{
		var line = await ResolveAsync(reference, ct);
		if (!abandon && line.Record.Line!.Pending.Count > 0)
		{
			throw new VersionException($"Line '{line.Name}' holds {line.Record.Line.Pending.Count} landing(s) not delivered to mainline; " +
				$"deliver them ('bassia line deliver {line.Name}') or close with -abandon.");
		}

		return await new WorkspaceService(repo).CloseAsync(line.Id, abandon, agent, ct);
	}

	/// <summary>
	/// Refuses a line whose writable subtree overlaps an open line's: a file of mainline's head that both own, or one
	/// literal writable rule equal to or under the other's.
	/// </summary>
	public async Task CheckOverlapAsync(string name, ContextSpec context, string? except, CancellationToken ct = default)
	{
		var main = await repo.GetMainAsync(ct);
		var files = (await repo.Trees.DiffAsync(null, main.Tree, "", context.MayContainUnder, ct))
			.Where(change => change.New is { } leaf && leaf.Kind != EntryKind.Tree && context.Owns(change.Path)).Select(change => change.Path).ToList();
		foreach (var line in await ListAsync(ct))
		{
			if (line.Id == except)
			{
				continue;
			}

			var other = ContextSpec.Of(line.Record.Context);
			var shared = files.Where(other.Owns).ToList();
			var rules = (from mine in LiteralRules(context) from theirs in LiteralRules(other)
				where PathNames.IsUnder(mine, theirs) || PathNames.IsUnder(theirs, mine) select mine == theirs ? mine : $"{mine} and {theirs}").ToList();
			if (shared.Count > 0 || rules.Count > 0)
			{
				throw new VersionException($"Line '{name}' would overlap line '{line.Name}' ({other}): " +
					(shared.Count > 0 ? $"both would own {ContextBoundaryException.List(shared)}." : $"both would own {string.Join(", ", rules)}.") +
					" Lines own disjoint subtrees.");
			}
		}
	}

	/// <summary>The writable rules that are literal paths (no glob, no exclusion).</summary>
	private static IEnumerable<string> LiteralRules(ContextSpec spec) =>
		spec.WritablePatterns.Where(rule => !rule.StartsWith('!') && !rule.Contains('*') && !rule.Contains('?')).Select(rule => rule.TrimEnd('/'));

	/// <summary>
	/// Refuses a workspace on <paramref name="line"/> whose context-spec makes writable a file of the line's tree that the
	/// line does not: a workspace on a line may only narrow what the line can change.
	/// </summary>
	public async Task CheckMemberContextAsync(WorkspaceState line, ContextSpec context, CancellationToken ct = default)
	{
		var spec = ContextSpec.Of(line.Record.Context);
		var tree = (await repo.Objects.ReadCommitAsync(line.Record.Working, ct)).Tree;
		var wider = (await repo.Trees.DiffAsync(null, tree, "", context.IsAll ? null : context.MayContainUnder, ct))
			.Where(change => change.New is { } leaf && leaf.Kind != EntryKind.Tree && context.IsWritable(change.Path) && !spec.IsWritable(change.Path))
			.Select(change => change.Path).ToList();
		if (wider.Count > 0)
		{
			throw new ContextBoundaryException(wider, $"The context-spec '{context}' makes {wider.Count} path(s) writable that line '{line.Name}' does not " +
				$"({ContextBoundaryException.List(wider)}); a workspace on a line may only narrow its writable paths ({spec}).");
		}
	}

	/// <summary>Those of <paramref name="paths"/> that an open line other than <paramref name="except"/> (an id) owns: mainline takes them only from that line.</summary>
	public async Task<IReadOnlyList<OwnedPath>> OwnedAsync(IReadOnlyCollection<string> paths, string? except = null, CancellationToken ct = default)
	{
		var lines = (await ListAsync(ct)).Where(line => line.Id != except).Select(line => new OpenLine(line.Name, ContextSpec.Of(line.Record.Context))).ToList();
		return LineOwnership.Rules.Owned(lines, paths);
	}

	/// <summary>
	/// The open line that owns <paramref name="path"/>, other than <paramref name="except"/> and the line
	/// <paramref name="except"/> is stacked on; null when none does.
	/// </summary>
	public static WorkspaceState? OwnerOf(IReadOnlyList<WorkspaceState> lines, string path) =>
		lines.FirstOrDefault(line => ContextSpec.Of(line.Record.Context).Owns(path));
}
