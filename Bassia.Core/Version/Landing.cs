namespace Bassia.Core.Version;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Workspaces;

/// <summary>A lease presented at landing: its id and the fencing token it was granted with.</summary>
public sealed record LeaseToken(string LeaseId, long Token);

/// <summary>
/// A request to land a workspace's working commit on mainline. <see cref="Strict"/> also rejects the landing when a
/// path under <see cref="ReadSet"/> changed since the workspace's base. <see cref="Keep"/> leaves the workspace open on
/// the new head with a fresh change; otherwise it is marked landed. <see cref="DryRun"/> only reports what would happen.
/// A workspace stacked on an open line lands into the line instead of mainline. <see cref="ExtraParents"/> and
/// <see cref="Intent"/> are set only by a line's delivery (never from the wire): the line's landings, as further parents
/// of the mainline commit, and the delivery's message; <see cref="ExpectedWorking"/> is the line commit they make up.
/// </summary>
public sealed record LandRequest(
	string Workspace,
	bool Strict = false,
	IReadOnlyList<string>? ReadSet = null,
	IReadOnlyList<LeaseToken>? Leases = null,
	bool Keep = false,
	bool DryRun = false,
	string? Agent = null,
	IReadOnlyList<ObjectId>? ExtraParents = null,
	string? Intent = null,
	ObjectId? ExpectedWorking = null);

/// <summary>A line's delivery met a landing into the line made after it read the line's landings: it is read again.</summary>
internal sealed class LineMovedException() : VersionException("The line moved while it was being delivered.");

/// <summary>Why a path keeps a workspace from landing, and what its policy did or would do.</summary>
public sealed record PathConflict(string Path, string Case, string Policy, string Detail);

/// <summary>Outcomes of a landing.</summary>
public static class LandOutcome
{
	public const string Landed = "landed";
	public const string WouldLand = "would-land";
	public const string Nothing = "nothing";
	public const string NeedsReplay = "needs-replay";
	public const string Conflict = "conflict";
	public const string Rejected = "rejected";

	public static bool IsSuccess(string outcome) => outcome is Landed or WouldLand or Nothing;
}

/// <summary>
/// The outcome of a landing: on success the new seq and commit; otherwise the conflicting paths and the current
/// mainline head the workspace has to catch up with (sync, or replay on it). <see cref="Reconciled"/>: the landing
/// applied the workspace's reconciled candidate instead of planning (the fast path). <see cref="Line"/>: the line the
/// workspace landed into (or would, or was refused by) - then <see cref="Seq"/> is the line's seq, not mainline's.
/// </summary>
public sealed record LandResult(
	string Outcome,
	string Message,
	long? Seq,
	ObjectId? Commit,
	long MainSeq,
	ObjectId MainCommit,
	IReadOnlyList<PathConflict> Conflicts,
	int Touched,
	IReadOnlyList<string> Merged,
	IReadOnlyList<string> Warnings,
	int Attempts,
	bool Reconciled = false,
	string? Line = null);

/// <summary>A landing as a watcher sees it: the new seq and the top-level prefixes it touched.</summary>
public sealed record LandedEvent(long Seq, ObjectId Commit, string Workspace, IReadOnlyList<string> Prefixes, DateTimeOffset Time);

/// <summary>A landing into a line as a watcher sees it: the line, its new seq and the workspace that landed.</summary>
public sealed record LineLandedEvent(string Line, string LineName, long LineSeq, ObjectId Commit, string Workspace, DateTimeOffset Time);

/// <summary>Lands workspaces on mainline: in-process for a local monorepo, on the server for a clone.</summary>
public interface ILanding
{
	Task<LandResult> LandAsync(LandRequest request, CancellationToken ct = default);
}

/// <summary>Delivers a subtree line's landings to mainline: in-process for a local monorepo, on the server for a clone.</summary>
public interface ILineDelivery
{
	/// <summary>Lands the line's undelivered landings on mainline as one seq (or, with <paramref name="dryRun"/>, says whether it could).</summary>
	Task<LandResult> DeliverAsync(string line, string? agent, bool dryRun = false, IReadOnlyList<LeaseToken>? leases = null, CancellationToken ct = default);
}

/// <summary>
/// The landing service: the only writer of <c>main</c> and of the path index. A landing compares the workspace's
/// touched paths with the path index since the workspace's base seq, applies its changes onto the current mainline
/// tree, writes the rebased commit (same ChangeId, new CommitId) and advances <c>main</c> by compare-and-swap; a lost race
/// repeats from the comparison, which costs only the touched paths.
///
/// When the workspace has a current reconciled candidate (<see cref="Reconciler"/>) - computed for its commits, and
/// none of its paths (nor <c>.bassia.toml</c>) changed on mainline since - the landing skips the diff, the conflict
/// policies, the merge drivers and validation: it applies the candidate's changes, checks leases and advances
/// <c>main</c>. A machine-merged candidate is used only on the very mainline it was validated on.
/// </summary>
public sealed class LandingService : ILanding, ILineDelivery
{
	private const int MaxAttempts = 100;

	private const string LeasesMissing = "The landing does not hold the leases it needs: lease each prefix below for the workspace, then land with those leases.";

	private readonly SemaphoreSlim gate = new(1, 1);

	private readonly Repository repo;

	public LandingService(Repository repo, IMergeDriver? semantic = null, IValidationHook? validator = null)
	{
		this.repo = repo;
		Planner = new LandingPlanner(repo, semantic, validator);
		Reconciler = new Reconciler(repo, Planner);
		LinePlanner = new LinePlanner(repo);
		Lines = new LineService(repo);
		Reconciler.LinePlanner = LinePlanner;
	}

	/// <summary>The decision of a landing into a line.</summary>
	public LinePlanner LinePlanner { get; }

	/// <summary>The subtree lines: create, list, log, close.</summary>
	public LineService Lines { get; }

	/// <summary>Raised after a workspace landed into a line.</summary>
	public event Action<LineLandedEvent>? LineLanded;

	/// <summary>The decision a landing makes, shared with the reconciler.</summary>
	public LandingPlanner Planner { get; }

	/// <summary>Keeps workspaces reconciled ahead of their landings, with the same planner.</summary>
	public Reconciler Reconciler { get; }

	public event Action<LandedEvent>? Landed;

	/// <summary>What a landing decided before it takes the gate: the plan for a workspace's commits on one mainline.</summary>
	private sealed record Prepared(WorkspaceRecord Record, MainState Main, RepoPolicy Policy, IReadOnlyList<string> Paths, LandingPlan Plan, ObjectId Tree, bool Reconciled);

	public async Task<LandResult> LandAsync(LandRequest request, CancellationToken ct = default)
	{
		// A workspace stacked on an open line lands into the line.
		var target = await repo.ResolveWorkspaceAsync(request.Workspace, ct);
		if (target.Record.Parent is { } parentId && await repo.FindWorkspaceAsync(parentId, ct) is { IsOpen: true, Record.IsLine: true })
		{
			return await LandIntoLineAsync(request with { Workspace = target.Id, ExtraParents = null, Intent = null }, ct);
		}

		for (var attempt = 1; attempt <= MaxAttempts; attempt++)
		{
			// Deciding - the diff, the conflict policies, merge drivers and validation - holds no lock: a landing that
			// validates for a minute keeps no other landing waiting.
			var (result, prepared) = await PrepareAsync(request, attempt, ct);
			if (result is not null && request.DryRun)
			{
				return result;
			}

			// One landing at a time commits in this process; the compare-and-swap keeps several processes or nodes correct.
			await gate.WaitAsync(ct);
			try
			{
				result ??= await CommitAsync(request, prepared!, attempt, ct);
				if (result is not null)
				{
					await RecordAsync(request, result, prepared?.Record.Working, ct);
					return result;
				}
			}
			finally
			{
				gate.Release();
			}

			// Mainline (or the workspace) moved under the plan: decide again.
		}

		var main = await repo.GetMainAsync(ct);
		var gaveUp = new LandResult(LandOutcome.Rejected, $"Mainline kept moving; gave up after {MaxAttempts} attempts.", null, null, main.Seq, main.CommitId, [], 0, [], [], MaxAttempts);
		if (!request.DryRun)
		{
			await RecordAsync(request, gaveUp, null, ct);
		}

		return gaveUp;
	}

	/// <summary>
	/// Decides a landing on the current mainline, without a lock: a result when it is refused, has nothing to land or
	/// is a dry run; otherwise the plan to commit.
	/// </summary>
	private async Task<(LandResult? Result, Prepared? Prepared)> PrepareAsync(LandRequest request, int attempt, CancellationToken ct)
	{
		var workspace = await repo.ResolveWorkspaceAsync(request.Workspace, ct);
		var record = workspace.Record;
		if (request.ExpectedWorking is { } expected && record.Working != expected)
		{
			throw new LineMovedException();
		}

		var main = await repo.GetMainAsync(ct);
		LandResult Fail(string outcome, string message, IReadOnlyList<PathConflict>? conflicts = null, int touchedCount = 0, int attempts = 0) =>
			new(outcome, message, null, null, main.Seq, main.CommitId, conflicts ?? [], touchedCount, [], [], attempts);

		if (await Planner.RefusalAsync(workspace, ct) is { } refusal)
		{
			return (Fail(refusal.Outcome, refusal.Message), null);
		}

		// A candidate for exactly these commits that would land replaces the diff and the planning below.
		var candidate = await Reconciler.GetAsync(record.Id, ct);
		if (request.Strict || !Reconciler.Matches(candidate, record) || candidate!.Outcome != LandOutcome.WouldLand)
		{
			candidate = null;
		}

		IReadOnlyList<TreeChange>? touched = null;
		async Task<LandResult?> PlanFromScratchAsync()
		{
			touched = await Planner.TouchedAsync(record, ct);
			return LandingPlanner.RefusalFor(record, touched) is { } refused
				? refused.Outcome == LandOutcome.Nothing
					? new LandResult(LandOutcome.Nothing, refused.Message, null, null, main.Seq, main.CommitId, [], 0, [], [], 0)
					: Fail(refused.Outcome, refused.Message, refused.Conflicts, touched.Count)
				: null;
		}

		if (candidate is null && await PlanFromScratchAsync() is { } early)
		{
			return (early, null);
		}

		await repo.EnsureIndexedAsync(main, ct);
		var policy = await RepoPolicy.LoadAsync(repo.Trees, main.Tree, ct);

		// The fast path: the candidate holds while none of its paths moved since it was reconciled.
		LandingPlan? plan = null;
		if (candidate is not null)
		{
			if (await Reconciler.MovedSinceAsync(candidate, main.Seq, ct) || (candidate.MachineMerged && candidate.MainSeq != main.Seq))
			{
				candidate = null;
			}
			else
			{
				var changes = candidate.Changes.Select(change => new PathChange(change.Path, change.Leaf)).ToList();
				try
				{
					var edited = await repo.Trees.EditAsync(main.Tree, changes, ct);
					plan = new LandingPlan(LandOutcome.WouldLand, edited == main.Tree
							? $"Workspace '{record.Name}' would land without changing mainline: its changes are already there."
							: $"Workspace '{record.Name}' can land on seq {main.Seq}: {candidate.Touched.Count} touched path(s), no conflicts (reconciled at seq {candidate.MainSeq}).",
						changes, [], candidate.Merged, candidate.MachineMerged, edited);
				}
				catch (PathClashException)
				{
					candidate = null;
				}
			}

			if (candidate is null && await PlanFromScratchAsync() is { } refused)
			{
				return (refused, null);
			}
		}

		var paths = candidate?.Touched ?? touched!.Select(change => change.Path).ToList();
		var owned = await OwnedByLinesAsync(record, paths, ct);
		if (owned.Count > 0)
		{
			return (Fail(LandOutcome.Rejected, OwnedMessage(record, owned), owned, paths.Count, attempt), null);
		}

		var warnings = new List<string>();
		if (request.DryRun || request.Leases is { Count: > 0 })
		{
			// A landing that presents leases, or only asks, hears about them before any merge or validation runs.
			var problems = await CheckLeasesAsync(record, request, paths, policy, warnings, ct);
			if (problems.Count > 0)
			{
				return (Fail(LandOutcome.Rejected, LeasesMissing, problems, paths.Count, attempt), null);
			}
		}

		plan ??= await Planner.PlanAsync(record, touched!, main, policy, request.Strict, request.ReadSet, ct);
		if (plan.Tree is not { } tree)
		{
			return (Fail(plan.Outcome, plan.Message, plan.Conflicts, paths.Count, attempt), null);
		}

		if (await TreeNames.ProblemsAsync(repo.Objects, tree, main.Tree, ct) is { Count: > 0 } names)
		{
			return (Fail(LandOutcome.Rejected, NamesMessage(record, names), names, paths.Count, attempt), null);
		}

		return request.DryRun
			? (new LandResult(LandOutcome.WouldLand, plan.Message, null, null, main.Seq, main.CommitId, [], paths.Count, plan.Merged, warnings, attempt, candidate is not null), null)
			: (null, new Prepared(record, main, policy, paths, plan, tree, candidate is not null));
	}

	/// <summary>
	/// Commits a plan, under the gate: on the mainline it was made for, or on a newer one that changed none of its
	/// paths (nor the policy file) - the plan's changes then apply as they are. Null when the plan no longer holds
	/// (a path moved, a machine-merged or strict plan met a newer mainline, the workspace changed, a lost race): the
	/// landing decides again.
	/// </summary>
	private async Task<LandResult?> CommitAsync(LandRequest request, Prepared prepared, int attempt, CancellationToken ct)
	{
		// A compare-and-swap lost to another node is tried again here: the plan holds or not on the mainline that won.
		for (var race = 0; race < CommitRaces; race++)
		{
			if (await CommitOnceAsync(request, prepared, attempt, ct) is var (result, lostRace) && !lostRace)
			{
				return result;
			}
		}

		return null;
	}

	/// <summary>How often one plan is committed again after losing the compare-and-swap of main, before it is planned again.</summary>
	private const int CommitRaces = 8;

	private async Task<(LandResult? Result, bool LostRace)> CommitOnceAsync(LandRequest request, Prepared prepared, int attempt, CancellationToken ct)
	{
		var record = prepared.Record;
		var plan = prepared.Plan;
		var paths = prepared.Paths;
		var main = await repo.GetMainAsync(ct);
		var tree = prepared.Tree;
		if (main.Head != prepared.Main.Head)
		{
			// A machine-merged tree was validated on the mainline it was planned on, and a strict landing reads more than it touches.
			if (plan.MachineMerged || request.Strict)
			{
				return (null, false);
			}

			await repo.EnsureIndexedAsync(main, ct);
			var versions = await repo.Paths.GetManyAsync(paths.Append(RepoPolicy.FileName).ToList(), main.Seq, ct);
			if (versions.Any(version => version is not null && version.Seq > prepared.Main.Seq))
			{
				return (null, false);
			}

			try
			{
				tree = await repo.Trees.EditAsync(main.Tree, plan.Changes, ct);
			}
			catch (PathClashException)
			{
				return (null, false);
			}

			if ((await TreeNames.ProblemsAsync(repo.Objects, tree, main.Tree, ct)).Count > 0)
			{
				// Fine alone, but not beside what landed meanwhile: deciding again says so.
				return (null, false);
			}
		}

		// The workspace must still be what was planned: not landed by another call, not snapshotted since.
		if (await repo.FindWorkspaceAsync(record.Id, ct) is not { IsOpen: true } current || current.Record.Working != record.Working || current.Record.Base != record.Base)
		{
			if (request.ExpectedWorking is not null)
			{
				throw new LineMovedException();
			}

			return (null, false);
		}

		LandResult Fail(string outcome, string message, IReadOnlyList<PathConflict> conflicts) =>
			new(outcome, message, null, null, main.Seq, main.CommitId, conflicts, paths.Count, [], [], attempt);

		// Leases are checked against the policy of the mainline this lands on (the policy file did not move, or the
		// plan would not hold), right before main moves: merging and validation took time.
		var warnings = new List<string>();
		var leaseProblems = await CheckLeasesAsync(record, request, paths, prepared.Policy, warnings, ct);
		if (leaseProblems.Count > 0)
		{
			return (Fail(LandOutcome.Rejected, LeasesMissing, leaseProblems), false);
		}

		var working = await repo.Objects.ReadCommitAsync(record.Working, ct);
		var commit = working with
		{
			Tree = tree,
			// A line's delivery keeps its landings as further parents, so history (and git export) shows each one.
			Parents = [main.CommitId, .. request.ExtraParents ?? []],
			Intent = request.Intent ?? working.Intent,
			Time = repo.Clock(),
			MachineMerged = working.MachineMerged || plan.MachineMerged
		};
		var commitId = await repo.Objects.WriteAsync(commit, ct);
		var seq = main.Seq + 1;
		var view = await repo.Objects.WriteAsync(new View(new Dictionary<string, ObjectId> { ["main"] = commitId }), ct);
		var op = await repo.Objects.WriteAsync(new Operation([main.Head], view, $"{(record.IsLine ? "deliver" : "land")} {record.Name}: {FirstLine(commit.Intent)}", record.Id,
			request.Agent ?? working.Author.Agent, working.Author.Run, repo.Clock(), seq), ct);
		var update = await repo.Views.AdvanceHeadAsync(HeadName.Main, main.Head, op, ct);
		if (!update.Success)
		{
			return (null, true);
		}

		// Index through the operation log's catch-up rather than applying this seq alone: with several landing
		// services (server nodes), the landing before this one may not be indexed yet, and seqs go in order.
		var applied = await repo.Trees.DiffAsync(main.Tree, tree, "", ct);
		await repo.EnsureIndexedAsync(await repo.MainAtAsync(op, ct), ct);
		var prefixes = applied.Select(change => PathNames.Split(change.Path)[0]).Distinct(StringComparer.Ordinal).ToList();
		Landed?.Invoke(new LandedEvent(seq, commitId, record.Id, prefixes, repo.Clock()));
		return (new LandResult(LandOutcome.Landed,
			$"{(record.IsLine ? "Delivered line" : "Landed workspace")} '{record.Name}' at seq {seq} ({paths.Count} touched path(s){(plan.Merged.Count > 0 ? $", {plan.Merged.Count} merged" : "")}{(prepared.Reconciled ? ", pre-reconciled" : "")}).",
			seq, commitId, seq, commitId, [], paths.Count, plan.Merged, warnings, attempt, prepared.Reconciled), false);
	}

	/// <summary>
	/// The lease problems of a landing under <paramref name="policy"/>, the policy of the mainline it is about to land on:
	/// presented leases that lapsed, and touched paths under a required prefix that no presented exclusive lease covers.
	/// </summary>
	private async Task<List<PathConflict>> CheckLeasesAsync(WorkspaceRecord record, LandRequest request, IReadOnlyList<string> touched,
		RepoPolicy policy, List<string> warnings, CancellationToken ct)
	{
		var (presented, problems) = await PresentedLeasesAsync(request, ct);
		var held = await repo.Leases.ListAsync(null, ct);
		foreach (var path in touched)
		{
			var covered = presented.Any(lease => lease.Mode == LeaseMode.Exclusive && LeaseRules.Covers(lease.Prefix, path));
			if (policy.EnforcementFor(path) == LeaseEnforcement.LeaseRequired && !covered)
			{
				problems.Add(new PathConflict(path, "lease", LeaseEnforcement.LeaseRequired,
					$"'{policy.LeasePrefixFor(path)}' requires an exclusive lease, and the landing presents none covering this path"));
			}

			var others = held.Where(lease => lease.Owner != record.Id && lease.Mode == LeaseMode.Exclusive && LeaseRules.Covers(lease.Prefix, path)).ToList();
			foreach (var other in others)
			{
				warnings.Add($"{path} is under '{other.Prefix}', leased exclusively by workspace '{(await repo.FindWorkspaceAsync(other.Owner, ct))?.Name ?? other.Owner}'.");
			}
		}

		return problems;
	}

	/// <summary>The presented leases that are still live with their fencing tokens, and a problem for each that is not.</summary>
	private async Task<(List<Lease> Live, List<PathConflict> Lapsed)> PresentedLeasesAsync(LandRequest request, CancellationToken ct)
	{
		var live = new List<Lease>();
		var lapsed = new List<PathConflict>();
		foreach (var token in request.Leases ?? [])
		{
			var lease = await repo.Leases.GetAsync(token.LeaseId, ct);
			if (lease is null || lease.Token != token.Token)
			{
				lapsed.Add(new PathConflict(lease?.Prefix ?? token.LeaseId, "lease", LeaseEnforcement.LeaseRequired,
					$"lease {token.LeaseId} with token {token.Token} expired or was granted to someone else"));
			}
			else
			{
				live.Add(lease);
			}
		}

		return (live, lapsed);
	}

	/// <param name="planned">The working commit the landing planned: a line's delivery that a landing into the line overtook keeps that landing.</param>
	private async Task RecordAsync(LandRequest request, LandResult result, ObjectId? planned, CancellationToken ct)
	{
		if (result.Outcome == LandOutcome.Nothing && !request.Keep)
		{
			return;
		}

		var workspace = await repo.ResolveWorkspaceAsync(request.Workspace, ct);
		await repo.UpdateWorkspaceAsync(workspace.Id, async current =>
		{
			var record = current.Record;
			var land = new LandRecord(result.Outcome, repo.Clock(), result.Seq, result.Commit,
				result.Conflicts.Select(conflict => conflict.Path).ToList(), result.Message);
			if (record.Line is { } line)
			{
				return await RecordDeliveryAsync(request, result, record, line, land, planned, ct);
			}

			if (result.Outcome != LandOutcome.Landed)
			{
				var status = result.Outcome == LandOutcome.NeedsReplay ? WorkspaceStatus.NeedsReplay : record.Status;
				if (!WorkspaceStatus.IsOpen(record.Status))
				{
					return null;
				}

				return (record with { LastLand = land, Status = status == WorkspaceStatus.NeedsReplay || record.Status == WorkspaceStatus.Open ? status : record.Status },
					$"land refused: {result.Outcome}");
			}

			if (request.Keep)
			{
				var landed = await repo.Objects.ReadCommitAsync(result.Commit!.Value, ct);
				var fresh = await repo.Objects.WriteAsync(new Commit(landed.Tree, [result.Commit.Value], ChangeId.New(), landed.Author, "", repo.Clock(), landed.Recipe), ct);
				return (record with
				{
					Base = result.Commit.Value,
					BaseSeq = result.Seq!.Value,
					Working = fresh,
					Parent = null,
					Status = WorkspaceStatus.Open,
					LastLand = land
				}, $"landed at seq {result.Seq}; continue with a new change");
			}

			return (record with { Status = WorkspaceStatus.Landed, LastLand = land, Closed = repo.Clock() }, $"landed at seq {result.Seq}");
		}, request.Agent, null, ct);
	}

	/// <summary>
	/// What a line's record becomes after a delivery: on success its base is the new mainline commit, the delivered
	/// landings leave <see cref="LineState.Pending"/>, and a landing into the line since the delivery was planned stays
	/// (rebased onto the delivered tree); otherwise the line stays open and records why.
	/// </summary>
	private async Task<(WorkspaceRecord, string)?> RecordDeliveryAsync(LandRequest request, LandResult result, WorkspaceRecord record, LineState line,
		LandRecord land, ObjectId? planned, CancellationToken ct)
	{
		if (result.Outcome == LandOutcome.WouldLand)
		{
			return null;
		}

		if (result.Outcome == LandOutcome.Nothing)
		{
			// The landings add up to no change on mainline: they are done with, nothing reaches mainline.
			var done = request.ExtraParents ?? [];
			return done.Count == 0 ? null : (record with { Line = line with
			{
				Pending = line.Pending.Where(id => !done.Contains(id)).ToList(),
				DeliveredSeq = line.DeliveredSeq + done.Count,
				LastError = null
			} }, $"delivered {done.Count} landing(s) that change nothing on mainline");
		}

		if (result.Outcome != LandOutcome.Landed)
		{
			return (record with { LastLand = land, Line = line with { LastError = result.Message } }, $"delivery refused: {result.Outcome}");
		}

		var delivered = request.ExtraParents ?? [];
		var landed = await repo.Objects.ReadCommitAsync(result.Commit!.Value, ct);
		var working = await repo.Objects.ReadCommitAsync(record.Working, ct);
		var tree = landed.Tree;
		if (planned is { } plannedId && plannedId != record.Working)
		{
			// Landings into the line after the delivery was planned: keep them on top of what was delivered.
			var plannedTree = (await repo.Objects.ReadCommitAsync(plannedId, ct)).Tree;
			var resolver = new ConflictResolver(repo.Objects, await RepoPolicy.LoadAsync(repo.Trees, landed.Tree, ct));
			tree = (await repo.Trees.MergeAsync(plannedTree, working.Tree, landed.Tree, (path, b, o, t) => resolver.ResolveAsync(path, b, o, t, ct), ct)).Tree;
		}

		var fresh = await repo.Objects.WriteAsync(new Commit(tree, [result.Commit.Value], working.ChangeId, working.Author, working.Intent, repo.Clock(), working.Recipe), ct);
		var remaining = line.Pending.Where(id => !delivered.Contains(id)).ToList();
		return (record with
		{
			Base = result.Commit.Value,
			BaseSeq = result.Seq!.Value,
			Working = fresh,
			Parent = null,
			Status = WorkspaceStatus.Open,
			LastLand = land,
			Line = line with
			{
				Pending = remaining,
				DeliveredSeq = line.DeliveredSeq + delivered.Count,
				LastDelivery = repo.Clock(),
				LastDeliveryMainSeq = result.Seq,
				LastError = null
			}
		}, $"delivered {delivered.Count} landing(s) at seq {result.Seq}");
	}

	/// <summary>
	/// Delivers a line's landings to mainline: one landing of the line (kept open on the new head) whose commit carries
	/// each delivered landing as a further parent. Nothing when it holds no undelivered landings.
	/// </summary>
	public async Task<LandResult> DeliverAsync(string line, string? agent, bool dryRun = false, IReadOnlyList<LeaseToken>? leases = null, CancellationToken ct = default)
	{
		for (var attempt = 0; ; attempt++)
		{
			try
			{
				return await DeliverOnceAsync(line, agent, dryRun, leases, ct);
			}
			catch (LineMovedException) when (attempt < 20)
			{
			}
		}
	}

	private async Task<LandResult> DeliverOnceAsync(string line, string? agent, bool dryRun, IReadOnlyList<LeaseToken>? leases, CancellationToken ct)
	{
		var state = await Lines.ResolveAsync(line, ct);
		var lineState = state.Record.Line!;
		if (!state.IsOpen)
		{
			throw new VersionException($"Line '{state.Name}' is {state.Record.Status}.");
		}

		if (lineState.Pending.Count == 0)
		{
			var main = await repo.GetMainAsync(ct);
			return new LandResult(LandOutcome.Nothing, $"Line '{state.Name}' has nothing to deliver.", null, null, main.Seq, main.CommitId, [], 0, [], [], 0);
		}

		var pending = lineState.Pending;
		var intents = new List<string>();
		foreach (var id in pending)
		{
			intents.Add(FirstLine((await repo.Objects.ReadCommitAsync(id, ct)).Intent));
		}

		var first = lineState.FirstPendingSeq;
		var last = first + pending.Count - 1;
		var intent = $"Deliver line '{state.Name}': {pending.Count} landing(s), line seq {first}{(last > first ? $"-{last}" : "")}\n\n" +
			string.Join("\n", intents.Select((text, index) => $"- {first + index}: {text}"));
		return await LandAsync(new LandRequest(state.Id, Keep: true, DryRun: dryRun, Agent: agent, Leases: leases, ExtraParents: pending, Intent: intent,
			ExpectedWorking: state.Record.Working), ct);
	}

	/// <summary>
	/// Delivers every open line that <c>.bassia.toml</c>'s <c>[lines]</c> thresholds call due: with at least
	/// <c>deliver_after_landings</c> undelivered landings, or whose oldest is older than <c>deliver_after_minutes</c>.
	/// A failed delivery is recorded on the line (<see cref="LineState.LastError"/>). Returns the deliveries made.
	/// </summary>
	public async Task<IReadOnlyList<LandResult>> DeliverDueAsync(string? only = null, CancellationToken ct = default)
	{
		var main = await repo.GetMainAsync(ct);
		var policy = await RepoPolicy.LoadAsync(repo.Trees, main.Tree, ct);
		if (policy.LineDeliverAfterLandings <= 0 && policy.LineDeliverAfterMinutes <= 0)
		{
			return [];
		}

		var results = new List<LandResult>();
		foreach (var line in await Lines.ListAsync(ct))
		{
			if ((only is not null && line.Id != only) || line.Record.Line is not { Pending.Count: > 0 } state)
			{
				continue;
			}

			var due = policy.LineDeliverAfterLandings > 0 && state.Pending.Count >= policy.LineDeliverAfterLandings;
			if (!due && policy.LineDeliverAfterMinutes > 0)
			{
				var oldest = await repo.Objects.ReadCommitAsync(state.Pending[0], ct);
				due = repo.Clock() - oldest.Time >= TimeSpan.FromMinutes(policy.LineDeliverAfterMinutes);
			}

			if (due)
			{
				try
				{
					results.Add(await DeliverAsync(line.Id, "bassia", ct: ct));
				}
				catch (VersionException ex)
				{
					await repo.UpdateWorkspaceAsync(line.Id, current => Task.FromResult<(WorkspaceRecord, string)?>(current.Record.Line is { } at
						? (current.Record with { Line = at with { LastError = ex.Message } }, "automatic delivery failed")
						: null), "bassia", null, ct);
				}
			}
		}

		return results;
	}

	/// <summary>The touched paths that an open line other than <paramref name="record"/> owns: mainline refuses them from anyone but that line.</summary>
	private async Task<List<PathConflict>> OwnedByLinesAsync(WorkspaceRecord record, IReadOnlyList<string> paths, CancellationToken ct)
	{
		var lines = (await Lines.ListAsync(ct)).Where(line => line.Id != record.Id).ToList();
		var owned = new List<PathConflict>();
		if (lines.Count == 0)
		{
			return owned;
		}

		foreach (var path in paths)
		{
			if (LineService.OwnerOf(lines, path) is { } owner)
			{
				owned.Add(new PathConflict(path, "line", "owned", $"owned by line '{owner.Name}': land it through a workspace on the line (-on {owner.Name})"));
			}
		}

		return owned;
	}

	private static string NamesMessage(WorkspaceRecord record, IReadOnlyList<PathConflict> names) =>
		$"Workspace '{record.Name}' adds {names.Count} path(s) that not every machine can hold: {TreeNames.Describe(names)}. Rename them and land again.";

	private static string OwnedMessage(WorkspaceRecord record, IReadOnlyList<PathConflict> owned) =>
		$"Workspace '{record.Name}' changes {owned.Count} path(s) that open lines own ({ContextBoundaryException.List(owned.Select(conflict => conflict.Path).ToList())}); " +
		$"only a line lands its subtree on mainline: {string.Join("; ", owned.Select(conflict => conflict.Detail).Distinct().Take(3))}.";

	/// <summary>
	/// Lands a workspace stacked on an open line into the line: its change merged onto the line's tree, as the line's next
	/// seq - a compare-and-swap of the line's head, so mainline and every other line are untouched.
	/// </summary>
	private async Task<LandResult> LandIntoLineAsync(LandRequest request, CancellationToken ct)
	{
		for (var attempt = 1; attempt <= MaxAttempts; attempt++)
		{
			var child = await repo.ResolveWorkspaceAsync(request.Workspace, ct);
			var record = child.Record;
			var line = await repo.FindWorkspaceAsync(record.Parent!, ct);
			var main = await repo.GetMainAsync(ct);
			if (line is not { IsOpen: true, Record.IsLine: true })
			{
				// The line closed meanwhile: the workspace now lands on mainline.
				return await LandAsync(request, ct);
			}

			var lineState = line.Record.Line!;
			LandResult Result(string outcome, string message, long? seq, ObjectId? commit, IReadOnlyList<PathConflict> conflicts, int touched,
				IReadOnlyList<string> merged, IReadOnlyList<string>? warnings = null) =>
				new(outcome, message, seq, commit, main.Seq, main.CommitId, conflicts, touched, merged, warnings ?? [], attempt, false, line.Name);

			if (!child.IsOpen)
			{
				return Result(LandOutcome.Rejected, $"Workspace '{record.Name}' is {record.Status}; only an open workspace can land.", null, null, [], 0, []);
			}

			var plan = await LinePlanner.PlanAsync(record, line, request.Strict, request.ReadSet, ct);
			if (plan.Tree is not { } tree)
			{
				var refused = Result(plan.Outcome, plan.Message, null, null, plan.Conflicts, plan.Touched.Count, plan.Merged);
				if (!request.DryRun && plan.Outcome != LandOutcome.Nothing)
				{
					await RecordIntoLineAsync(request, refused, null, ct);
				}

				return refused;
			}

			var lineWorking = await repo.Objects.ReadCommitAsync(line.Record.Working, ct);
			if (await TreeNames.ProblemsAsync(repo.Objects, tree, lineWorking.Tree, ct) is { Count: > 0 } names)
			{
				var refused = Result(LandOutcome.Rejected, NamesMessage(record, names), null, null, names, plan.Touched.Count, []);
				if (!request.DryRun)
				{
					await RecordIntoLineAsync(request, refused, null, ct);
				}

				return refused;
			}

			var policy = await RepoPolicy.LoadAsync(repo.Trees, lineWorking.Tree, ct);
			var warnings = new List<string>();
			var leaseProblems = await CheckLeasesAsync(record, request, plan.Touched, policy, warnings, ct);
			if (leaseProblems.Count > 0)
			{
				var refused = Result(LandOutcome.Rejected, LeasesMissing, null, null, leaseProblems, plan.Touched.Count, []);
				if (!request.DryRun)
				{
					await RecordIntoLineAsync(request, refused, null, ct);
				}

				return refused;
			}

			var lineSeq = lineState.Seq + 1;
			if (request.DryRun)
			{
				return Result(LandOutcome.WouldLand, plan.Message, null, null, [], plan.Touched.Count, plan.Merged, warnings);
			}

			// The landing: the workspace's commit on the line's new tree, its first parent the line's commit before it.
			var working = await repo.Objects.ReadCommitAsync(record.Working, ct);
			var landedId = await repo.Objects.WriteAsync(working with { Tree = tree, Parents = [line.Record.Working], Time = repo.Clock() }, ct);
			var amended = await repo.AmendAsync(lineWorking, tree, ct);
			var next = line.Record with { Working = amended, Line = lineState with { Seq = lineSeq, Pending = [.. lineState.Pending, landedId] } };
			try
			{
				await repo.CommitWorkspaceAsync(line, next, $"land {record.Name} into the line at line seq {lineSeq}: {FirstLine(working.Intent)}",
					request.Agent ?? working.Author.Agent, working.Author.Run, ct);
			}
			catch (ConcurrentUpdateException)
			{
				continue;
			}

			var result = Result(LandOutcome.Landed,
				$"Landed workspace '{record.Name}' into line '{line.Name}' at line seq {lineSeq} ({plan.Touched.Count} touched path(s){(plan.Merged.Count > 0 ? $", {plan.Merged.Count} merged" : "")}); " +
				$"{lineState.Pending.Count + 1} landing(s) wait for delivery to mainline.",
				lineSeq, landedId, [], plan.Touched.Count, plan.Merged, warnings);
			await RecordIntoLineAsync(request, result, amended, ct);
			LineLanded?.Invoke(new LineLandedEvent(line.Id, line.Name, lineSeq, landedId, record.Id, repo.Clock()));
			try
			{
				await DeliverDueAsync(line.Id, ct);
			}
			catch (Exception ex) when (ex is VersionException or IOException)
			{
				// An automatic delivery never fails the landing into the line; DeliverDueAsync records why on the line.
			}

			return result;
		}

		var gaveUp = await repo.GetMainAsync(ct);
		return new LandResult(LandOutcome.Rejected, $"The line kept moving; gave up after {MaxAttempts} attempts.", null, null, gaveUp.Seq, gaveUp.CommitId, [], 0, [], [], MaxAttempts);
	}

	/// <summary>Records a landing into a line on the workspace: landed (or kept open on the line's new commit with a fresh change), or why it was refused.</summary>
	private async Task RecordIntoLineAsync(LandRequest request, LandResult result, ObjectId? lineCommit, CancellationToken ct)
	{
		await repo.UpdateWorkspaceAsync(request.Workspace, async current =>
		{
			var record = current.Record;
			if (!WorkspaceStatus.IsOpen(record.Status))
			{
				return null;
			}

			var land = new LandRecord(result.Outcome, repo.Clock(), result.Seq, result.Commit, result.Conflicts.Select(conflict => conflict.Path).ToList(), result.Message);
			if (result.Outcome != LandOutcome.Landed)
			{
				var status = result.Outcome == LandOutcome.NeedsReplay ? WorkspaceStatus.NeedsReplay : record.Status;
				return (record with { LastLand = land, Status = status }, $"land into line refused: {result.Outcome}");
			}

			if (request.Keep)
			{
				var landed = await repo.Objects.ReadCommitAsync(result.Commit!.Value, ct);
				var fresh = await repo.Objects.WriteAsync(new Commit(landed.Tree, [lineCommit!.Value], ChangeId.New(), landed.Author, "", repo.Clock(), landed.Recipe), ct);
				return (record with { Base = lineCommit.Value, Working = fresh, Status = WorkspaceStatus.Open, LastLand = land },
					$"landed into line '{result.Line}' at line seq {result.Seq}; continue with a new change");
			}

			return (record with { Status = WorkspaceStatus.Landed, LastLand = land, Closed = repo.Clock() }, $"landed into line '{result.Line}' at line seq {result.Seq}");
		}, request.Agent, null, ct);
	}

	private static string FirstLine(string text)
	{
		var line = text.Split('\n')[0].Trim();
		return line.Length == 0 ? MainState.NoIntent : line;
	}
}
