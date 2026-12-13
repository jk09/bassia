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
