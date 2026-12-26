namespace Bassia.Core.Version;

using System.Security.Cryptography;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Workspaces;

/// <summary>What a sync did: the workspace's new state, the trees before and after, conflicts stored and paths merged.</summary>
public sealed record SyncResult(WorkspaceState Workspace, ObjectId OldTree, ObjectId NewTree, long FromSeq, long ToSeq,
	IReadOnlyList<string> Conflicts, IReadOnlyList<string> Merged, bool Moved);

/// <summary>
/// Workspace operations on the version core: create (on mainline or stacked on another workspace), clone, amend the
/// working commit, sync (rebase onto the newest base), undo and restore, record a run, close. Each one writes the
/// workspace's new record as one operation on the workspace's own head, so workspaces never contend with each other.
/// </summary>
public sealed class WorkspaceService(Repository repo)
{
	public Repository Repository => repo;

	public static string NewId() => "w" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(5));

	public async Task<WorkspaceState> CreateAsync(string name, string owner, string? on = null, string intent = "", ReplayRecipe? recipe = null,
		ChangeId? changeId = null, string? path = null, string? host = null, string? replayOf = null, ContextSpec? context = null, CancellationToken ct = default)
	{
		CheckName(name);
		await CheckFreeAsync(name, ct);
		ObjectId baseId;
		long baseSeq;
		string? parent = null;
		if (on is null)
		{
			var main = await repo.GetMainAsync(ct);
			baseId = main.CommitId;
			baseSeq = main.Seq;
		}
		else
		{
			var parentState = await repo.ResolveWorkspaceAsync(on, ct);
			if (!parentState.IsOpen)
			{
				throw new VersionException($"Workspace '{parentState.Name}' is {parentState.Record.Status}; stack on an open workspace or on mainline.");
			}

			baseId = parentState.Record.Working;
			baseSeq = parentState.Record.BaseSeq;
			parent = parentState.Id;
			// A stacked workspace contains what its parent contains, unless it was given its own context-spec; on a line, it
			// may only narrow what the line can change.
			if (context is not null && parentState.Record.IsLine)
			{
				await new LineService(repo).CheckMemberContextAsync(parentState, context, ct);
			}

			context ??= ContextSpec.Of(parentState.Record.Context);
		}

		var baseCommit = await repo.Objects.ReadCommitAsync(baseId, ct);
		var working = new Commit(baseCommit.Tree, [baseId], changeId ?? ChangeId.New(), new Author(owner), intent, repo.Clock(), recipe);
		var workingId = await repo.Objects.WriteAsync(working, ct);
		var record = new WorkspaceRecord(NewId(), name, parent, baseId, baseSeq, workingId, WorkspaceStatus.Open, repo.Clock(), owner, path, host,
			ReplayOf: replayOf, Context: context?.ToStored());
		return await OpenAsync(record, parent is null ? $"create on seq {baseSeq}" : $"create stacked on {parent}", owner, ct);
	}

	/// <summary>A new workspace with the same base and the same work as <paramref name="source"/>, as a new change; it
	/// contains what the source contains unless <paramref name="context"/> says otherwise.</summary>
	public async Task<WorkspaceState> CloneAsync(string source, string name, string owner, string? path = null, string? host = null,
		ContextSpec? context = null, CancellationToken ct = default)
	{
		CheckName(name);
		await CheckFreeAsync(name, ct);
		var from = await repo.ResolveWorkspaceAsync(source, ct);
		var working = await repo.Objects.ReadCommitAsync(from.Record.Working, ct);
		var copy = working with { ChangeId = ChangeId.New(), Author = new Author(owner), Time = repo.Clock() };
		var copyId = await repo.Objects.WriteAsync(copy, ct);
		var record = new WorkspaceRecord(NewId(), name, from.Record.Parent, from.Record.Base, from.Record.BaseSeq, copyId, WorkspaceStatus.Open,
			repo.Clock(), owner, path, host, Context: (context ?? ContextSpec.Of(from.Record.Context)).ToStored());
		if (context is not null)
		{
			await CheckContainsChangesAsync(from.Name, copyId, from.Record.Base, context, ct);
		}

		return await OpenAsync(record, $"clone of {from.Name}", owner, ct);
	}

	/// <summary>Amends the working commit with a new tree (a snapshot); returns the state unchanged if the tree is the same.</summary>
	public Task<WorkspaceState> SetTreeAsync(string id, ObjectId tree, string description, string? agent, string? run, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, async current =>
		{
			var working = await repo.Objects.ReadCommitAsync(current.Record.Working, ct);
			if (working.Tree == tree)
			{
				return null;
			}

			var amended = await repo.AmendAsync(working, tree, ct);
			return (current.Record with { Working = amended }, description);
		}, agent, run, ct);

	/// <summary>
	/// Changes the workspace's context-spec, as an operation of its own (so undo reverts it). A spec that would leave out
	/// a path the workspace changed against its base is refused, naming the paths.
	/// </summary>
	public Task<WorkspaceState> SetContextAsync(string id, ContextSpec context, string? agent, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, async current =>
		{
			if (ContextSpec.Of(current.Record.Context).Equals(context))
			{
				return null;
			}

			if (!current.IsOpen)
			{
				throw new VersionException($"Workspace '{current.Name}' is {current.Record.Status}; only an open workspace's context-spec can change.");
			}

			await CheckContainsChangesAsync(current.Name, current.Record.Working, current.Record.Base, context, ct);
			return (current.Record with { Context = context.ToStored() }, $"context: {context}");
		}, agent, null, ct);

	/// <summary>The paths the working commit changed against the base that <paramref name="context"/> leaves out or makes read-only.</summary>
	public async Task<IReadOnlyList<string>> OutsideContextAsync(ObjectId working, ObjectId baseCommit, ContextSpec context, CancellationToken ct = default)
	{
		if (context.IsAll)
		{
			return [];
		}

		var tree = (await repo.Objects.ReadCommitAsync(working, ct)).Tree;
		var baseTree = (await repo.Objects.ReadCommitAsync(baseCommit, ct)).Tree;
		return (await repo.Trees.DiffAsync(baseTree, tree, "", ct)).Select(change => change.Path).Where(path => !context.IsWritable(path)).ToList();
	}

	private async Task CheckContainsChangesAsync(string name, ObjectId working, ObjectId baseCommit, ContextSpec context, CancellationToken ct)
	{
		var outside = await OutsideContextAsync(working, baseCommit, context, ct);
		if (outside.Count > 0)
		{
			throw new ContextBoundaryException(outside, $"The context-spec '{context}' leaves out (or makes read-only) {outside.Count} path(s) workspace '{name}' changed: " +
				$"{ContextBoundaryException.List(outside)}. Keep them in context and writable, or undo those changes first.");
		}
	}

	/// <summary>Changes the working commit's intent: the text a landing records as its message.</summary>
	public Task<WorkspaceState> DescribeAsync(string id, string intent, string? agent, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, async current =>
		{
			var working = await repo.Objects.ReadCommitAsync(current.Record.Working, ct);
			var amended = await repo.Objects.WriteAsync(working with { Intent = intent, Time = repo.Clock() }, ct);
			return (current.Record with { Working = amended }, "describe");
		}, agent, null, ct);

	/// <summary>Replaces the working commit with <paramref name="amend"/>'s version of it (tree, intent, author).</summary>
	public Task<WorkspaceState> AmendWorkingAsync(string id, Func<Commit, Commit> amend, string description, string? agent, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, async current =>
		{
			var working = await repo.Objects.ReadCommitAsync(current.Record.Working, ct);
			var amended = await repo.Objects.WriteAsync(amend(working) with { ChangeId = working.ChangeId, Parents = working.Parents }, ct);
			return amended == current.Record.Working ? null : (current.Record with { Working = amended }, description);
		}, agent, null, ct);

	/// <summary>Sets the replay recipe of the working commit (the task that made it).</summary>
	public Task<WorkspaceState> SetRecipeAsync(string id, ReplayRecipe recipe, Author author, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, async current =>
		{
			var working = await repo.Objects.ReadCommitAsync(current.Record.Working, ct);
			var amended = await repo.Objects.WriteAsync(working with { Recipe = recipe, Author = author, Time = repo.Clock() }, ct);
			return (current.Record with { Working = amended }, RecordTask);
		}, author.Agent, author.Run, ct);

	/// <summary>
	/// Rebases the working commit onto the newest base: the parent workspace's working commit while the parent is open,
	/// otherwise mainline's head. Paths both sides changed go through <paramref name="resolver"/>; what it cannot merge is
	/// stored as conflicts in the workspace.
	/// </summary>
	public async Task<SyncResult> SyncAsync(string id, ConflictResolver? resolver, string? agent, CancellationToken ct = default)
	{
		for (var attempt = 0; ; attempt++)
		{
			var current = await repo.FindWorkspaceAsync(id, ct) ?? throw new VersionException($"No workspace '{id}'.");
			var record = current.Record;
			if (!current.IsOpen)
			{
				throw new VersionException($"Workspace '{record.Name}' is {record.Status}; only an open workspace can sync.");
			}

			ObjectId newBase;
			long newSeq;
			string? parent = record.Parent;
			if (parent is not null && await repo.FindWorkspaceAsync(parent, ct) is { IsOpen: true } parentState)
			{
				newBase = parentState.Record.Working;
				newSeq = parentState.Record.BaseSeq;
			}
			else
			{
				var main = await repo.GetMainAsync(ct);
				newBase = main.CommitId;
				newSeq = main.Seq;
				parent = null;
			}

			var working = await repo.Objects.ReadCommitAsync(record.Working, ct);
			if (newBase == record.Base)
			{
				return new SyncResult(current, working.Tree, working.Tree, record.BaseSeq, record.BaseSeq, [], [], false);
			}

			var oldBase = await repo.Objects.ReadCommitAsync(record.Base, ct);
			var target = await repo.Objects.ReadCommitAsync(newBase, ct);
			resolver ??= new ConflictResolver(repo.Objects, await RepoPolicy.LoadAsync(repo.Trees, target.Tree, ct));
			var merge = await repo.Trees.MergeAsync(oldBase.Tree, working.Tree, target.Tree,
				(path, b, o, t) => resolver.ResolveAsync(path, b, o, t, ct), ct);
			var rebased = await repo.Objects.WriteAsync(working with
			{
				Tree = merge.Tree,
				Parents = [newBase],
				Time = repo.Clock(),
				MachineMerged = working.MachineMerged || resolver.MachineMerged
			}, ct);
			var next = record with { Base = newBase, BaseSeq = newSeq, Working = rebased, Parent = parent, Status = WorkspaceStatus.Open };
			try
			{
				var state = await repo.CommitWorkspaceAsync(current, next,
					$"sync onto {(parent is null ? $"seq {newSeq}" : $"workspace {parent}")}{(merge.Conflicts.Count > 0 ? $", {merge.Conflicts.Count} conflict(s)" : "")}",
					agent, null, ct);
				return new SyncResult(state, working.Tree, merge.Tree, record.BaseSeq, newSeq, merge.Conflicts,
					merge.Resolved.Select(item => $"{item.Path} ({item.How})").ToList(), true);
			}
			catch (ConcurrentUpdateException) when (attempt < 20)
			{
			}
		}
	}

	/// <summary>Restores the record of the operation before the head: a new operation, so undo itself can be undone.</summary>
	public async Task<(WorkspaceState State, ObjectId OldTree, ObjectId NewTree)> UndoAsync(string id, string? agent, CancellationToken ct = default)
	{
		var current = await repo.ResolveWorkspaceAsync(id, ct);
		// Operations that changed no work (a checkout elsewhere, a refused landing, a run's record) are not what someone wants back.
		var last = current;
		while (last.Operation.Parents.Count > 0)
		{
			var before = await repo.WorkspaceAtAsync(last.Operation.Parents[0], ct);
			if (last.Operation.Description != RecordTask && !SameWork(last.Record, before.Record))
			{
				break;
			}

			last = before;
		}

		if (last.Operation.Parents.Count == 0)
		{
			throw new VersionException($"Workspace '{current.Name}' has nothing to undo: its first operation created it.");
		}

		if (current.Record.IsLine && !(await repo.WorkspaceAtAsync(last.Operation.Parents[0], ct)).Record.IsLine)
		{
			throw new VersionException($"Line '{current.Name}' has nothing to undo: its last change made it a line. Close it with 'bassia line close {current.Name}'.");
		}

		return await RestoreAsync(current.Id, last.Operation.Parents[0], agent, UndoOf(last.Operation.Description), ct);
	}

	/// <summary>The operation a run starts with in an existing workspace: it notes the task and changes no file.</summary>
	public const string RecordTask = "record the task";

	private static bool SameWork(WorkspaceRecord a, WorkspaceRecord b) =>
		a.Working == b.Working && a.Base == b.Base && a.BaseSeq == b.BaseSeq
		&& (a.Status == b.Status || WorkspaceStatus.IsOpen(a.Status) && WorkspaceStatus.IsOpen(b.Status)) && a.Name == b.Name && a.Parent == b.Parent
		&& (a.Context ?? []).SequenceEqual(b.Context ?? [], StringComparer.Ordinal)
		&& a.Line?.Seq == b.Line?.Seq && a.Line?.DeliveredSeq == b.Line?.DeliveredSeq && a.Line?.Pending.Count == b.Line?.Pending.Count;

	private const string Undid = "undo ";
	private const string Redid = "redo ";

	/// <summary>What undoing an operation is called: undoing an undo is a redo, and undoing a redo an undo again, however often it goes back and forth.</summary>
	public static string UndoOf(string description) =>
		description.StartsWith(Undid, StringComparison.Ordinal) ? Redid + description[Undid.Length..]
		: description.StartsWith(Redid, StringComparison.Ordinal) ? Undid + description[Redid.Length..]
		: Undid + description;

	/// <summary>Restores the workspace to what operation <paramref name="op"/> of its own log recorded.</summary>
	public async Task<(WorkspaceState State, ObjectId OldTree, ObjectId NewTree)> RestoreAsync(string id, ObjectId op, string? agent,
		string? description = null, CancellationToken ct = default)
	{
		var current = await repo.ResolveWorkspaceAsync(id, ct);
		var target = await repo.WorkspaceAtAsync(op, ct);
		if (target.Id != current.Id)
		{
			throw new VersionException($"Operation {op.Short} belongs to another workspace.");
		}

		var oldTree = (await repo.Objects.ReadCommitAsync(current.Record.Working, ct)).Tree;
		var restored = target.Record with { Path = current.Record.Path, Host = current.Record.Host, Run = current.Record.Run };
		var state = await repo.CommitWorkspaceAsync(current, restored, description ?? $"restore operation {op.Short}", agent, null, ct);
		var newTree = (await repo.Objects.ReadCommitAsync(restored.Working, ct)).Tree;
		return (state, oldTree, newTree);
	}

	public Task<WorkspaceState> CloseAsync(string id, bool abandon, string? agent, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, current =>
		{
			if (!current.IsOpen)
			{
				// Closed already: how it ended stays what it was.
				return Task.FromResult<(WorkspaceRecord, string)?>(null);
			}

			var status = abandon ? WorkspaceStatus.Abandoned : current.Record.Status is WorkspaceStatus.Landed or WorkspaceStatus.Replaced
				? current.Record.Status
				: WorkspaceStatus.Closed;
			return Task.FromResult<(WorkspaceRecord, string)?>((current.Record with { Status = status, Closed = current.Record.Closed ?? repo.Clock() },
				abandon ? "abandon" : "close"));
		}, agent, null, ct);

	public Task<WorkspaceState> SetStatusAsync(string id, string status, string description, string? agent, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, current => Task.FromResult<(WorkspaceRecord, string)?>(
			(current.Record with { Status = status, Closed = WorkspaceStatus.IsOpen(status) ? null : repo.Clock() }, description)), agent, null, ct);

	public Task<WorkspaceState> RecordRunAsync(string id, RunRecord run, string description, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, current => Task.FromResult<(WorkspaceRecord, string)?>((current.Record with { Run = run }, description)),
			run.Agent, run.RunId, ct);

	public Task<WorkspaceState> SetPathAsync(string id, string? path, string? host, string? agent = null, CancellationToken ct = default) =>
		repo.UpdateWorkspaceAsync(id, current => Task.FromResult<(WorkspaceRecord, string)?>(
			current.Record.Path == path && current.Record.Host == host ? null : (current.Record with { Path = path, Host = host }, "move")), agent, null, ct);

	/// <summary>Fails when a new workspace cannot be called <paramref name="name"/>: not a name, or held by an open workspace.</summary>
	public async Task CheckNameAsync(string name, CancellationToken ct = default)
	{
		CheckName(name);
		await CheckFreeAsync(name, ct);
	}

	/// <summary>Fails early, before anything is written, when an open workspace holds <paramref name="name"/>.</summary>
	private async Task CheckFreeAsync(string name, CancellationToken ct)
	{
		if (await repo.OpenWorkspaceNamedAsync(name, ct) is { } holder)
		{
			throw new WorkspaceNameTakenException(name, holder.Id);
		}
	}

	/// <summary>
	/// Writes a new workspace's first operation, then reserves its name. A create that loses the reservation to a
	/// concurrent one removes its workspace again, so two open workspaces never share a name.
	/// </summary>
	private async Task<WorkspaceState> OpenAsync(WorkspaceRecord record, string description, string owner, CancellationToken ct)
	{
		var state = await repo.CommitWorkspaceAsync(null, record, description, owner, null, ct);
		try
		{
			await repo.ClaimWorkspaceNameAsync(state, ct);
		}
		catch (VersionException)
		{
			await repo.Workspaces.RemoveAsync(state.Id, state.Head, CancellationToken.None);
			throw;
		}

		return state;
	}

	private static void CheckName(string name)
	{
		if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':'))
		{
			throw new VersionException(string.IsNullOrWhiteSpace(name)
				? "A workspace needs a name (1-100 characters, no slashes or colons)."
				: $"'{name}' is not a valid workspace name (1-100 characters, no slashes or colons).");
		}
	}
}
