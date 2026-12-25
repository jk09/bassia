namespace Bassia.Core.Contracts;

using Bassia.Core.Model;
using Bassia.Core.Storage;

/// <summary>
/// Pure helpers the contract clauses call. A clause is an expression tree, which cannot hold patterns, collection
/// literals or calls that leave out optional arguments; and the traits are asynchronous, so the clauses that read a
/// store's state wait on it here. Rules restated here (names, paths, lease conflicts) are written independently of the
/// implementations they check.
/// </summary>
internal static class ContractFacts
{
	/// <summary>Whether a line of <paramref name="text"/> is a conflict marker (CM-2).</summary>
	public static bool HasMarkerLine(string text) =>
		text.Split('\n').Any(line => line.Length > 7 && line[7] == ' ' && line[0] is '<' or '|' or '>' && line[..7].All(c => c == line[0]));

	/// <summary>Whether the sequential clauses are checked (<see cref="ContractChecks.Sequential"/>).</summary>
	public static bool Sequential => ContractChecks.Sequential;

	// --- Waiting on a store --------------------------------------------------------------------------------------------

	public static T Wait<T>(ValueTask<T> task) => task.IsCompletedSuccessfully ? task.Result : task.AsTask().GetAwaiter().GetResult();

	public static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

	// --- Paths ---------------------------------------------------------------------------------------------------------

	public static bool IsValidName(string name) =>
		name.Length > 0 && name != "." && name != ".." && !name.Contains('/') && !name.Contains('\\') && !name.Contains('\0');

	/// <summary>The names of a user-supplied path that normalizing keeps: separators either way, no empty or "." names.</summary>
	public static IReadOnlyList<string> MeaningfulNames(string path) =>
		path.Replace('\\', '/').Split('/').Where(name => name.Length > 0 && name != ".").ToList();

	public static bool IsNormalizable(string path) => MeaningfulNames(path).All(IsValidName);

	public static bool IsCanonicalPath(string path) => path.Length == 0 || path.Split('/').All(IsValidName);

	public static bool IsUnder(string path, string prefix)
	{
		var trimmed = prefix.TrimEnd('/');
		return trimmed.Length == 0 || path == trimmed || (path.Length > trimmed.Length && path[trimmed.Length] == '/'
			&& string.CompareOrdinal(path, 0, trimmed, 0, trimmed.Length) == 0);
	}

	/// <summary>A prefix in canonical form ("a/b/", or "" for the root), restated from "Leases" in the reference.</summary>
	public static string CanonicalPrefix(string prefix)
	{
		var joined = string.Join("/", MeaningfulNames(prefix));
		return joined.Length == 0 ? "" : joined + "/";
	}

	// --- Leases --------------------------------------------------------------------------------------------------------

	/// <summary>
	/// Whether leases of different owners conflict, from "Leases" in the reference: an exclusive lease excludes every
	/// lease on its prefix or below it; intent leases coexist; an exclusive lease takes only intent on its ancestors, so
	/// it blocks nothing above it that is intent only.
	/// </summary>
	public static bool LeasesConflict(string prefixA, LeaseMode modeA, string prefixB, LeaseMode modeB)
	{
		var a = CanonicalPrefix(prefixA);
		var b = CanonicalPrefix(prefixB);
		return (modeA == LeaseMode.Exclusive && IsUnder(b.TrimEnd('/'), a)) || (modeB == LeaseMode.Exclusive && IsUnder(a.TrimEnd('/'), b));
	}

	public static bool LeasesConflict(LeaseRequest request, Lease lease) =>
		request.Owner != lease.Owner && LeasesConflict(request.Prefix, request.Mode, lease.Prefix, lease.Mode);

	public static bool LeasesConflict(Lease a, Lease b) => a.Owner != b.Owner && LeasesConflict(a.Prefix, a.Mode, b.Prefix, b.Mode);

	public static IReadOnlyList<Lease> LiveLeases(ILeaseStore store) => Wait(store.ListAsync(null, CancellationToken.None));

	public static Lease? LiveLease(ILeaseStore store, string id) => Wait(store.GetAsync(id, CancellationToken.None));

	/// <summary>The highest fencing token among the live leases, 0 when there are none.</summary>
	public static long HighestToken(ILeaseStore store) => LiveLeases(store).Select(lease => lease.Token).DefaultIfEmpty(0).Max();

	/// <summary>Whether a renewed lease is the lease it was before, with only its expiry moved.</summary>
	public static bool SameHolding(Lease? before, Lease after) =>
		before is not null && before.Id == after.Id && before.Prefix == after.Prefix && before.Mode == after.Mode && before.Owner == after.Owner
		&& before.Run == after.Run && before.Token == after.Token && before.Granted == after.Granted;

	/// <summary>Whether a granted lease conflicts with no other live lease of the store.</summary>
	public static bool ConflictsWithNoLiveLease(ILeaseStore store, Lease lease) =>
		LiveLeases(store).All(other => other.Id == lease.Id || !LeasesConflict(lease, other));

	public static bool AllConflict(LeaseRequest request, IReadOnlyList<Lease> leases) => leases.All(lease => LeasesConflict(request, lease));

	/// <summary>Whether no two live leases conflict and every fencing token is unique.</summary>
	public static bool LiveLeasesCompatible(ILeaseStore store)
	{
		var live = LiveLeases(store);
		return live.Select(lease => lease.Token).Distinct().Count() == live.Count
			&& live.All(a => live.All(b => a.Id == b.Id || !LeasesConflict(a, b)));
	}

	public static bool AllOverlap(IReadOnlyList<Lease> leases, string? prefix) =>
		prefix is null || leases.All(lease => IsUnder(lease.Prefix.TrimEnd('/'), prefix.TrimEnd('/')) || IsUnder(prefix.TrimEnd('/'), lease.Prefix.TrimEnd('/')));

	public static bool SortedByPrefix(IReadOnlyList<Lease> leases) =>
		leases.Zip(leases.Skip(1)).All(pair => string.CompareOrdinal(pair.First.Prefix, pair.Second.Prefix) <= 0);

	// --- Objects -------------------------------------------------------------------------------------------------------

	public static bool HashesTo(ReadOnlyMemory<byte> bytes, ObjectId id) => !id.IsEmpty && ObjectId.Of(bytes.Span) == id;

	public static bool HashesTo(ReadOnlyMemory<byte>? bytes, ObjectId id) => bytes is { } value && HashesTo(value, id);

	public static bool Holds(IObjectStore store, ObjectId id) => Wait(store.HasAsync([id], CancellationToken.None))[0];

	/// <summary>Whether a store (seen through another of its interfaces) holds an object; false for a non-store.</summary>
	public static bool Holds(object store, ObjectId id) => ContractChecks.Unwrap(store) is IObjectStore objects && Holds(objects, id);

	/// <summary>Whether every answer of a <c>Has</c> agrees with a <c>Stat</c> of the same id.</summary>
	public static bool AgreesWithStat(IObjectStore store, IReadOnlyList<ObjectId> ids, IReadOnlyList<bool> held) =>
		held.Count == ids.Count && ids.Select((id, index) => held[index] == Stat(store, id) is not null).All(agrees => agrees);

	public static ObjectStat? Stat(IObjectStore store, ObjectId id) => Wait(store.StatAsync(id, CancellationToken.None));

	public static ReadOnlyMemory<byte>? Read(IObjectStore store, ObjectId id) => Wait(store.ReadAsync(id, null, CancellationToken.None));

	/// <summary>Whether a ranged read is the range of the whole object, clamped to its bounds.</summary>
	public static bool IsSlice(IObjectStore store, ObjectId id, ByteRange range, ReadOnlyMemory<byte>? result)
	{
		var whole = Read(store, id);
		if (whole is not { } bytes || result is not { } part)
		{
			return whole is null == result is null;
		}

		var offset = (int)Math.Clamp(range.Offset, 0, bytes.Length);
		var length = (int)Math.Clamp(range.Length, 0, bytes.Length - offset);
		return part.Span.SequenceEqual(bytes.Span.Slice(offset, length));
	}

	/// <summary>Whether a stat agrees with a whole read: both missing, or the stat's length is the read's.</summary>
	public static bool StatMatchesRead(IObjectStore store, ObjectId id, ObjectStat? stat)
	{
		var bytes = Read(store, id);
		return stat is null ? bytes is null : bytes is { } value && stat.Id == id && stat.Length == value.Length;
	}

	// --- Heads ---------------------------------------------------------------------------------------------------------

	public static bool IsHeadName(HeadName name) => !string.IsNullOrEmpty(name.Value);

	public static ObjectId? Head(IViewStore views, HeadName name) => Wait(views.GetHeadAsync(name, CancellationToken.None));

	public static IReadOnlyDictionary<string, ObjectId> Heads(IViewStore views) =>
		views.ListHeadsAsync("", CancellationToken.None).ToBlockingEnumerable().ToDictionary(head => head.Name.Value, head => head.Head, StringComparer.Ordinal);

	/// <summary>Whether every head but <paramref name="name"/> is as it was.</summary>
	public static bool OthersUnchanged(IReadOnlyDictionary<string, ObjectId> before, IReadOnlyDictionary<string, ObjectId> after, HeadName name) =>
		before.Where(head => head.Key != name.Value).All(head => after.TryGetValue(head.Key, out var now) && now == head.Value)
		&& after.Keys.Where(key => key != name.Value).All(before.ContainsKey);

	// --- Path index ----------------------------------------------------------------------------------------------------

	public static long IndexedSeq(IPathIndex index) => Wait(index.IndexedSeqAsync(CancellationToken.None));

	public static long EntryCount(IPathIndex index) => Wait(index.EntryCountAsync(CancellationToken.None));

	public static PathVersion? Version(IPathIndex index, string path, long seq) => Wait(index.GetAsync(path, seq, CancellationToken.None));

	public static MainlineEntry? Entry(IPathIndex index, long seq) => Wait(index.GetEntryAsync(seq, CancellationToken.None));

	/// <summary>The versions, as of <paramref name="seq"/>, of the paths <paramref name="changes"/> names.</summary>
	public static IReadOnlyList<PathVersion?> Versions(IPathIndex index, IReadOnlyList<PathChange> changes, long seq) =>
		changes.Select(change => Version(index, change.Path, seq)).ToList();

	public static IReadOnlyList<PathVersion?> Versions(IPathIndex index, IReadOnlyList<string> paths, long seq) =>
		paths.Select(path => Version(index, path, seq)).ToList();

	public static bool SameVersions(IReadOnlyList<PathVersion?> a, IReadOnlyList<PathVersion?> b) => a.Count == b.Count && a.Zip(b).All(pair => Equals(pair.First, pair.Second));

	/// <summary>Whether each changed path's version at <paramref name="seq"/> is the last change of it in the landing.</summary>
	public static bool ChangesApplied(IPathIndex index, IReadOnlyList<PathChange> changes, long seq) =>
		changes.All(change => Equals(Version(index, change.Path, seq), new PathVersion(change.Path, seq, LastLeaf(changes, change.Path))));

	/// <summary>The entries the index holds at the seqs of <paramref name="entries"/>.</summary>
	public static IReadOnlyList<MainlineEntry?> EntriesAt(IPathIndex index, IReadOnlyList<MainlineEntry> entries) =>
		entries.Select(entry => Entry(index, entry.Seq)).ToList();

	/// <summary>The leaf the last change of <paramref name="path"/> in a landing gives it.</summary>
	public static Leaf? LastLeaf(IReadOnlyList<PathChange> changes, string path) => changes.Last(change => change.Path == path).Leaf;

	/// <summary>Whether the entries the index held before are the same now (the ones it did not hold may be anything).</summary>
	public static bool KeptHeld(IReadOnlyList<MainlineEntry?> before, IReadOnlyList<MainlineEntry?> after) =>
		before.Count == after.Count && before.Zip(after).All(pair => pair.First is null || Equals(pair.First, pair.Second));

	public static bool StrictlyDescending(IReadOnlyList<MainlineEntry> entries) => entries.Zip(entries.Skip(1)).All(pair => pair.First.Seq > pair.Second.Seq);

	// --- Trees ---------------------------------------------------------------------------------------------------------

	/// <summary>Whether a tree's id is the hash of its canonical encoding.</summary>
	public static bool TreeHashesTo(Tree tree, ObjectId id) => !id.IsEmpty && ObjectId.Of(ObjectCodec.Encode(tree)) == id;

	public static bool AllTreesHashed(IReadOnlyDictionary<ObjectId, Tree> trees) => trees.All(pair => TreeHashesTo(pair.Value, pair.Key));

	public static bool AllTreesHashed(IReadOnlyList<(ObjectId Id, Tree Tree)> trees) => trees.All(item => item.Tree is not null && TreeHashesTo(item.Tree, item.Id));

	/// <summary>The trees a store holds among <paramref name="ids"/>, read with <c>GetMany</c>: unlike <c>Has</c>, a read is not a use that delays collection.</summary>
	public static IReadOnlyDictionary<ObjectId, Tree> HeldTrees(ITreeStore store, IReadOnlyList<ObjectId> ids) =>
		Wait(store.GetManyAsync(ids, CancellationToken.None));

	public static bool HoldsTree(ITreeStore store, ObjectId id) => HeldTrees(store, [id]).ContainsKey(id);

	/// <summary>Whether a tree store, seen through its maintenance interface, holds a tree; false when it is not a tree store.</summary>
	public static bool HoldsTree(object store, ObjectId id) => ContractChecks.Unwrap(store) is ITreeStore trees && HoldsTree(trees, id);

	public static int HeldTreeCount(object store, IReadOnlyList<ObjectId> ids) =>
		ContractChecks.Unwrap(store) is ITreeStore trees ? HeldTrees(trees, ids.Distinct().ToList()).Count : 0;

	public static bool HasAgreesWithGet(ITreeStore store, IReadOnlyList<ObjectId> ids, IReadOnlyList<bool> held)
	{
		var trees = HeldTrees(store, ids);
		return held.Count == ids.Count && ids.Select((id, index) => held[index] == trees.ContainsKey(id)).All(agrees => agrees);
	}

	/// <summary>
	/// The trees a subtree answer holds, by level from <paramref name="root"/> (shortest), or null when one of them is not
	/// reachable from the root through the answer itself.
	/// </summary>
	private static Dictionary<ObjectId, int>? Levels(ObjectId root, IReadOnlyDictionary<ObjectId, Tree> trees)
	{
		var levels = new Dictionary<ObjectId, int>();
		if (trees.Count == 0)
		{
			return levels;
		}

		if (!trees.ContainsKey(root))
		{
			return null;
		}

		var queue = new Queue<ObjectId>([root]);
		levels[root] = 0;
		while (queue.TryDequeue(out var id))
		{
			foreach (var entry in trees[id].Entries.Where(entry => entry.Kind == EntryKind.Tree))
			{
				if (trees.ContainsKey(entry.Id) && levels.TryAdd(entry.Id, levels[id] + 1))
				{
					queue.Enqueue(entry.Id);
				}
			}
		}

		return levels.Count == trees.Count ? levels : null;
	}

	/// <summary>Whether a subtree answer is the root and trees below it, connected through the answer, none deeper than <paramref name="depth"/>.</summary>
	public static bool SubtreesWellFormed(ObjectId root, int depth, IReadOnlyDictionary<ObjectId, Tree> trees) =>
		Levels(root, trees) is { } levels && levels.Values.All(level => level <= depth);

	/// <summary>
	/// Whether a subtree answer that stopped below its limit left out nothing the store holds: no root it holds, and no
	/// child directory (above <paramref name="depth"/>) of a returned tree.
	/// </summary>
	public static bool SubtreesComplete(ITreeStore store, ObjectId root, int depth, int limit, IReadOnlyDictionary<ObjectId, Tree> trees)
	{
		if (trees.Count >= limit)
		{
			return true;
		}

		if (trees.Count == 0)
		{
			return limit == 0 || !HoldsTree(store, root);
		}

		var levels = Levels(root, trees) ?? [];
		var missing = levels.Where(pair => pair.Value < depth)
			.SelectMany(pair => trees[pair.Key].Entries.Where(entry => entry.Kind == EntryKind.Tree && !trees.ContainsKey(entry.Id)).Select(entry => entry.Id))
			.Distinct().ToList();
		return missing.Count == 0 || HeldTrees(store, missing).Count == 0;
	}

	/// <summary>The walk a path answer describes: the ids along it, and the id where it stopped for want of a tree (or null).</summary>
	private static (HashSet<ObjectId> Along, ObjectId? Lacking) Walk(ObjectId root, IReadOnlyList<string> names, IReadOnlyDictionary<ObjectId, Tree> trees)
	{
		var along = new HashSet<ObjectId>();
		var id = root;
		for (var index = 0; ; index++)
		{
			if (!trees.TryGetValue(id, out var tree))
			{
				return (along, id);
			}

			along.Add(id);
			if (index == names.Count || tree.Find(names[index]) is not { Kind: EntryKind.Tree } entry)
			{
				return (along, null);
			}

			id = entry.Id;
		}
	}

	/// <summary>Whether a path answer is exactly the trees along the path from the root, as far as it goes.</summary>
	public static bool PathWellFormed(ObjectId root, IReadOnlyList<string> names, IReadOnlyDictionary<ObjectId, Tree> trees) =>
		Walk(root, names, trees).Along.SetEquals(trees.Keys);

	/// <summary>Whether a path answer stopped only where the store holds no tree: it did not stop short of one it holds.</summary>
	public static bool PathComplete(ITreeStore store, ObjectId root, IReadOnlyList<string> names, IReadOnlyDictionary<ObjectId, Tree> trees) =>
		Walk(root, names, trees).Lacking is not { } lacking || !HoldsTree(store, lacking);

	/// <summary>Whether a reach is the closure of the roots over the trees the store holds, with every non-directory entry of them.</summary>
	public static bool ReachIsClosure(object maintenance, IReadOnlyList<ObjectId> roots, TreeReach reach)
	{
		if (ContractChecks.Unwrap(maintenance) is not ITreeStore store)
		{
			return true;
		}

		var trees = new Dictionary<ObjectId, Tree>();
		var level = roots.Distinct().ToList();
		while (level.Count > 0)
		{
			var found = HeldTrees(store, level);
			foreach (var (id, tree) in found)
			{
				trees[id] = tree;
			}

			level = found.Values.SelectMany(tree => tree.Entries).Where(entry => entry.Kind == EntryKind.Tree && !trees.ContainsKey(entry.Id))
				.Select(entry => entry.Id).Distinct().ToList();
		}

		var leaves = trees.Values.SelectMany(tree => tree.Entries).Where(entry => entry.Kind != EntryKind.Tree).Select(entry => entry.Leaf).ToHashSet();
		return reach.Trees.SetEquals(trees.Keys) && leaves.SetEquals(reach.Leaves) && reach.Leaves.Count == leaves.Count;
	}

	// --- Workspace registry --------------------------------------------------------------------------------------------

	public static IReadOnlyList<WorkspaceSummary> Workspaces(IWorkspaceIndex index, bool open) =>
		Wait(index.ListAsync(open, int.MaxValue, null, CancellationToken.None));

	/// <summary>Every workspace the registry holds, open and closed.</summary>
	public static IReadOnlyList<WorkspaceSummary> AllWorkspaces(IWorkspaceIndex index) => [.. Workspaces(index, true), .. Workspaces(index, false)];

	public static WorkspaceSummary? Row(IWorkspaceIndex index, string id) => Wait(index.GetAsync([id], CancellationToken.None)).FirstOrDefault();

	public static ObjectId? RowHead(IWorkspaceIndex index, string id) => Row(index, id)?.Head;

	public static ObjectId? RowCandidate(IWorkspaceIndex index, string id) => Row(index, id)?.Candidate;

	public static int RowCount(IWorkspaceIndex index) => AllWorkspaces(index).Count;

	public static ObjectId? IdOf(CandidateSummary? candidate) => candidate?.Id;

	/// <summary>Whether a row is <paramref name="expected"/> with its candidate set to <paramref name="candidate"/>.</summary>
	public static bool IsRow(WorkspaceSummary? row, WorkspaceSummary expected, ObjectId? candidate) => row is not null && row == expected with { Candidate = candidate };

	public static bool OldestFirst(IReadOnlyList<WorkspaceSummary> list) =>
		list.Zip(list.Skip(1)).All(pair => pair.First.Created < pair.Second.Created
			|| (pair.First.Created == pair.Second.Created && string.CompareOrdinal(pair.First.Id, pair.Second.Id) < 0));

	public static bool NewestFirst(IReadOnlyList<WorkspaceSummary> list) =>
		list.Zip(list.Skip(1)).All(pair => pair.First.Created > pair.Second.Created
			|| (pair.First.Created == pair.Second.Created && string.CompareOrdinal(pair.First.Id, pair.Second.Id) > 0));

	public static bool DistinctIds(IEnumerable<WorkspaceSummary> list) => list.Select(summary => summary.Id).Distinct().Count() == list.Count();

	/// <summary>What a reference may mean: a workspace named exactly so, or an open one whose id or name starts with it.</summary>
	public static bool Matches(WorkspaceSummary summary, string reference) =>
		summary.Name == reference || (summary.IsOpen && (summary.Id.StartsWith(reference, StringComparison.Ordinal) || summary.Name.StartsWith(reference, StringComparison.Ordinal)));

	public static bool SameIds(IEnumerable<string> a, IEnumerable<string> b) => a.ToHashSet().SetEquals(b);

	/// <summary>Whether the stale workspaces are open ones, in the registry's oldest-first order, and include every open one without a candidate.</summary>
	public static bool StaleWellFormed(IWorkspaceIndex index, IReadOnlyList<string> stale)
	{
		var open = Workspaces(index, true);
		var order = open.Select((summary, position) => (summary.Id, position)).ToDictionary(pair => pair.Id, pair => pair.position);
		return stale.All(order.ContainsKey) && stale.Zip(stale.Skip(1)).All(pair => order[pair.First] < order[pair.Second])
			&& open.Where(summary => summary.Candidate is null).All(summary => stale.Contains(summary.Id));
	}

	/// <summary>Whether no workspace is listed both open and closed, and each list holds only its kind.</summary>
	public static bool RegistryConsistent(IWorkspaceIndex index)
	{
		var open = Workspaces(index, true);
		var closed = Workspaces(index, false);
		return open.All(summary => summary.IsOpen) && closed.All(summary => !summary.IsOpen) && DistinctIds([.. open, .. closed]);
	}

	// --- Chunks --------------------------------------------------------------------------------------------------------

	/// <summary>Whether chunks tile a buffer: from offset 0, each starting where the last ended, none empty, to its end.</summary>
	public static bool Tiles(IEnumerable<(int Offset, int Length)> chunks, int length)
	{
		var next = 0;
		foreach (var (offset, size) in chunks)
		{
			if (offset != next || size <= 0)
			{
				return false;
			}

			next += size;
		}

		return next == length;
	}
}
