namespace Bassia.Core.Model;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;

/// <summary>What a tree entry names.</summary>
public enum EntryKind
{
	/// <summary>A file stored as one chunk: the entry's id is the chunk's id.</summary>
	File = 0,

	/// <summary>A file of several chunks: the entry's id is a <see cref="FileObject"/>.</summary>
	Chunked = 1,

	/// <summary>A symbolic link: the entry's id is a chunk holding the link target.</summary>
	Symlink = 2,

	/// <summary>A directory: the entry's id is a <see cref="Tree"/>.</summary>
	Tree = 3,

	/// <summary>A conflicted path: the entry's id is a <see cref="ConflictObject"/>.</summary>
	Conflict = 4
}

/// <summary>A tree entry without its name: what a path holds. Sides of a conflict and diff records are leaves.</summary>
public sealed record Leaf(EntryKind Kind, ObjectId Id, long Size, bool Executable = false)
{
	public bool IsFile => Kind is EntryKind.File or EntryKind.Chunked;
}

/// <summary>One named entry of a <see cref="Tree"/>. Size and kind make listing, status and diff statistics cheap.</summary>
public sealed record TreeEntry(string Name, EntryKind Kind, ObjectId Id, long Size, bool Executable = false)
{
	public Leaf Leaf => new(Kind, Id, Size, Executable);

	public static TreeEntry Of(string name, Leaf leaf) => new(name, leaf.Kind, leaf.Id, leaf.Size, leaf.Executable);
}

/// <summary>Any object stored with a canonical encoding (everything but a raw chunk).</summary>
public abstract record StoredObject;

/// <summary>A directory: entries sorted by the ordinal order of their names, names unique.</summary>
public sealed record Tree(IReadOnlyList<TreeEntry> Entries) : StoredObject
{
	public static readonly Tree Empty = new([]);

	public TreeEntry? Find(string name)
	{
		var low = 0;
		var high = Entries.Count - 1;

		// The lookup path of every checkout and read: no loop contract is built unless checking is on.
		var loop = ContractChecks.LoopsChecked
			? ContractChecks.Loop()
				.Invariant(() => 0 <= low && high < Entries.Count && low <= high + 1, "LP-12: the search range stays within the entries")
				.Invariant(() => Contract.ForAll(0, low, index => string.CompareOrdinal(Entries[index].Name, name) < 0), "LP-13: the entries below the range sort before the name")
				.Invariant(() => Contract.ForAll(high + 1, Entries.Count, index => string.CompareOrdinal(Entries[index].Name, name) > 0), "LP-14: the entries above the range sort after the name")
				.Variant(() => high - low + 1, "LP-15: every probe halves the search range")
				.Start()
			: null;
		while (low <= high)
		{
			var middle = (low + high) / 2;
			var order = string.CompareOrdinal(Entries[middle].Name, name);
			if (order == 0)
			{
				return Entries[middle];
			}

			if (order < 0)
			{
				low = middle + 1;
			}
			else
			{
				high = middle - 1;
			}

			loop?.Step();
		}

		return null;
	}

	/// <summary>A tree of <paramref name="entries"/> in canonical order; a duplicate name is refused.</summary>
	public static Tree Of(IEnumerable<TreeEntry> entries)
	{
		var sorted = entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList();
		var index = 1;
		var loop = ContractChecks.LoopsChecked
			? ContractChecks.Loop()
				.Invariant(() => Contract.ForAll(1, Math.Max(1, Math.Min(index, sorted.Count)), at => string.CompareOrdinal(sorted[at - 1].Name, sorted[at].Name) < 0), "LP-16: the names checked so far are strictly increasing")
				.Variant(() => Math.Max(0, sorted.Count - index), "LP-17: one name checked per iteration")
				.Start()
			: null;
		while (index < sorted.Count)
		{
			if (sorted[index - 1].Name == sorted[index].Name)
			{
				throw new InvalidDataException($"A tree cannot hold two entries named '{sorted[index].Name}'.");
			}

			index++;
			loop?.Step();
		}

		return new Tree(sorted);
	}

	public long TotalSize => Entries.Sum(entry => entry.Size);
}

/// <summary>One chunk of a file: its id and length.</summary>
public sealed record ChunkRef(ObjectId Id, long Length);

/// <summary>A file of several chunks: their ids in order and the total size.</summary>
public sealed record FileObject(long Size, IReadOnlyList<ChunkRef> Chunks) : StoredObject;

/// <summary>
/// A conflicted path, in Jujutsu's removes-and-adds form: one base (or more, after repeated merges) and two or more
/// sides. A null leaf is an absent path (deleted on that side).
/// </summary>
public sealed record ConflictObject(IReadOnlyList<Leaf?> Bases, IReadOnlyList<Leaf?> Sides) : StoredObject;

/// <summary>Who made a commit: the agent (or person) and the agentic run, when there is one.</summary>
public sealed record Author(string Agent, string? Run = null)
{
	public override string ToString() => Run is null ? Agent : $"{Agent} ({Run})";
}

/// <summary>
/// How to make a commit again on a new base: the task (a prompt, or a command), the agent and its configuration. The
/// orchestrator re-runs it when a landing needs a replay; the replay keeps the commit's ChangeId.
/// </summary>
public sealed record ReplayRecipe(string? Prompt, string? Command, string? Agent, string? Model, ObjectId? TaskSpec = null);

/// <summary>
/// A snapshot of the whole tree with its history. The CommitId (hash of the encoding) changes on every snapshot,
/// rebase and landing; the <see cref="ChangeId"/> does not.
/// </summary>
public sealed record Commit(
	ObjectId Tree,
	IReadOnlyList<ObjectId> Parents,
	ChangeId ChangeId,
	Author Author,
	string Intent,
	DateTimeOffset Time,
	ReplayRecipe? Recipe = null,
	bool MachineMerged = false) : StoredObject;

/// <summary>
/// One mutation: the view it produced, why, by whom and when. Operations form one linear chain per head; on
/// <c>main</c> the <see cref="Seq"/> numbers the landings, on a workspace head its operations.
/// </summary>
public sealed record Operation(
	IReadOnlyList<ObjectId> Parents,
	ObjectId View,
	string Description,
	string? Workspace,
	string? Agent,
	string? Run,
	DateTimeOffset Time,
	long Seq) : StoredObject;

/// <summary>
/// What a head shows after an operation: named refs (<c>main</c> on mainline) and, on a workspace head, the
/// workspace's record.
/// </summary>
public sealed record View(IReadOnlyDictionary<string, ObjectId> Refs, WorkspaceRecord? Workspace = null) : StoredObject;

/// <summary>Where a workspace is in its life.</summary>
public static class WorkspaceStatus
{
	public const string Open = "open";
	public const string Landed = "landed";
	public const string NeedsReplay = "needs-replay";
	public const string Replaced = "replaced";
	public const string Closed = "closed";
	public const string Abandoned = "abandoned";

	public static bool IsOpen(string status) => status is Open or NeedsReplay;
}

/// <summary>
/// A workspace: its base (a mainline commit at <see cref="BaseSeq"/>, or the working commit of the parent workspace
/// it is stacked on), its working commit, its context-spec (the paths it contains; null: the whole monorepo), and what
/// happened to it: the agentic run working in it and its last landing.
/// </summary>
public sealed record WorkspaceRecord(
	string Id,
	string Name,
	string? Parent,
	ObjectId Base,
	long BaseSeq,
	ObjectId Working,
	string Status,
	DateTimeOffset Created,
	string Owner,
	string? Path = null,
	string? Host = null,
	RunRecord? Run = null,
	LandRecord? LastLand = null,
	string? ReplayOf = null,
	DateTimeOffset? Closed = null,
	IReadOnlyList<string>? Context = null,
	LineState? Line = null)
{
	/// <summary>Whether this workspace is a subtree line: workspaces stacked on it land into it, and it delivers to mainline.</summary>
	public bool IsLine => Line is not null;

	/// <summary>The kind the registry records: <c>line</c> for a subtree line, null for any other workspace.</summary>
	public string? Kind => Line is null ? null : WorkspaceKind.Line;
}

/// <summary>Kinds of workspaces the registry tells apart.</summary>
public static class WorkspaceKind
{
	/// <summary>A subtree line (<see cref="LineState"/>).</summary>
	public const string Line = "line";
}

/// <summary>
/// What a subtree line holds beyond any workspace: <see cref="Seq"/> numbers the landings into it (1, 2, ...);
/// <see cref="Pending"/> are the commits of those not delivered to mainline yet, oldest first - each the landed
/// workspace's commit (its change id, intent and author) on the line tree after it, whose first parent is the line's
/// commit before it; <see cref="DeliveredSeq"/> is the last line seq delivered, at <see cref="LastDelivery"/> as mainline
/// seq <see cref="LastDeliveryMainSeq"/>; <see cref="LastError"/> says why the last delivery failed, if it did.
/// </summary>
public sealed record LineState(
	long Seq,
	IReadOnlyList<ObjectId> Pending,
	long DeliveredSeq = 0,
	DateTimeOffset? LastDelivery = null,
	long? LastDeliveryMainSeq = null,
	string? LastError = null)
{
	public static readonly LineState New = new(0, []);

	/// <summary>The first line seq not delivered yet.</summary>
	public long FirstPendingSeq => DeliveredSeq + 1;
}

/// <summary>An agentic run working in a workspace.</summary>
public sealed record RunRecord(
	string RunId,
	string Command,
	string? Prompt,
	string Agent,
	string? Model,
	string Status,
	DateTimeOffset Started,
	DateTimeOffset? Finished = null,
	int? ExitCode = null,
	ObjectId? Log = null,
	string? Host = null,
	int? Pid = null,
	string? LastLine = null);

/// <summary>The status of an agentic run.</summary>
public static class RunStatus
{
	public const string Running = "running";
	public const string Succeeded = "succeeded";
	public const string Failed = "failed";
	public const string Stopped = "stopped";
}

/// <summary>The outcome of a workspace's last landing attempt.</summary>
public sealed record LandRecord(
	string Outcome,
	DateTimeOffset Time,
	long? Seq,
	ObjectId? Commit,
	IReadOnlyList<string> Conflicts,
	string Message);

/// <summary>A path a candidate changes on mainline, with its resolved content; a null leaf deletes it.</summary>
public sealed record CandidateChange(string Path, Leaf? Leaf);

/// <summary>Why a candidate cannot land as it is: the path, the case, the policy and a detail.</summary>
public sealed record CandidateConflict(string Path, string Case, string Policy, string Detail);

/// <summary>
/// An open workspace reconciled with mainline ahead of its landing: for the workspace's <see cref="Base"/> and
/// <see cref="Working"/> commits, against mainline at <see cref="MainSeq"/>, the paths it touches, the changes a
/// landing would apply (conflict policies and merge drivers already resolved), what blocks it, and the outcome a landing
/// would have. Stored behind the head <c>rc/&lt;workspace&gt;</c>; a landing that finds it current applies
/// <see cref="Changes"/> without deciding anything again.
/// </summary>
public sealed record Candidate(
	string Workspace,
	ObjectId Base,
	ObjectId Working,
	long MainSeq,
	ObjectId MainCommit,
	string Outcome,
	string Message,
	IReadOnlyList<string> Touched,
	IReadOnlyList<CandidateChange> Changes,
	IReadOnlyList<CandidateConflict> Conflicts,
	IReadOnlyList<string> Merged,
	bool MachineMerged,
	DateTimeOffset Time) : StoredObject;
