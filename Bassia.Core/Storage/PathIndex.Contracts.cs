#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IPathIndex"/>: mainline's path versions by seq and the mainline index (its docs,
/// "Landing on mainline" and "Mainline index" in <c>docs/reference.md</c>). Each message starts with the clause's
/// identifier (catalog: <c>docs/contracts.md</c>). Only the landing service writes the index, so the clauses compare
/// with its state before the call.
/// </summary>
[ContractClassFor(typeof(IPathIndex))]
internal sealed class PathIndexContracts
{
	public PathIndexContracts()
	{
		Dbc.Def(static (IPathIndex p) => Contract.Invariant(!ContractFacts.Sequential || (ContractFacts.IndexedSeq(p) >= 0), "PI-1: seqs start at 0"));
		// PI-2 (retired): the mainline index may hold landings above the indexed seq - a path index being rebuilt keeps them.

		Dbc.Def(static (IPathIndex p, string path, long seq, CancellationToken ct) => p.GetAsync(path, seq, ct),
			static (IPathIndex p, string path, long seq, CancellationToken ct) => Contract.Requires<ArgumentNullException>(path != null, "PI-3: the arguments are given"),
			static (IPathIndex p, string path, long seq, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<PathVersion>() == null || (Contract.Result<PathVersion>().Path == path && Contract.Result<PathVersion>().Seq <= seq),
					"PI-4: a lookup finds a version of that path from at or before the seq asked about"));

		Dbc.Def(static (IPathIndex p, IReadOnlyList<string> paths, long seq, CancellationToken ct) => p.GetManyAsync(paths, seq, ct),
			static (IPathIndex p, IReadOnlyList<string> paths, long seq, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(paths != null && Contract.ForAll(paths, path => path != null), "PI-3: the arguments are given"),
			static (IPathIndex p, IReadOnlyList<string> paths, long seq, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.SameVersions(Contract.Result<IReadOnlyList<PathVersion?>>(), ContractFacts.Versions(p, paths, seq))),
					"PI-5: a batched lookup answers like one lookup per path, in order"));

		Dbc.Def(static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) => p.ApplyAsync(seq, changes, entry, ct),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(changes != null, "PI-3: the arguments are given"),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Requires(entry == null || entry.Seq == seq, "PI-6: the landing recorded with a seq's changes is that seq's"),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.IndexedSeq(p) == Math.Max(Contract.OldValue(ContractFacts.IndexedSeq(p)), seq)),
					"PI-7: the indexed seq is the highest seq applied so far"),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (seq > Contract.OldValue(ContractFacts.IndexedSeq(p))
					|| (ContractFacts.SameVersions(Contract.OldValue(ContractFacts.Versions(p, changes, seq)), ContractFacts.Versions(p, changes, seq))
						&& ContractFacts.EntryCount(p) == Contract.OldValue(ContractFacts.EntryCount(p)))),
					"PI-8: applying a seq again is a no-op"),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (seq <= Contract.OldValue(ContractFacts.IndexedSeq(p)) || ContractFacts.ChangesApplied(p, changes, seq)),
					"PI-9: from a new seq on, each changed path holds its last change there (a null leaf is a deletion)"),
			static (IPathIndex p, long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (seq <= Contract.OldValue(ContractFacts.IndexedSeq(p)) || entry == null || Equals(ContractFacts.Entry(p, seq), entry)),
					"PI-10: a landing is recorded with its seq's changes"));

		Dbc.Def(static (IPathIndex p, long seq, CancellationToken ct) => p.GetEntryAsync(seq, ct),
			static (IPathIndex p, long seq, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<MainlineEntry>() == null || Contract.Result<MainlineEntry>().Seq == seq, "PI-11: the landing found is the one at that seq"));

		Dbc.Def(static (IPathIndex p, long fromSeq, int count, CancellationToken ct) => p.ListEntriesAsync(fromSeq, count, ct),
			static (IPathIndex p, long fromSeq, int count, CancellationToken ct) => Contract.Requires(count >= 0, "PI-12: a page has a size"),
			static (IPathIndex p, long fromSeq, int count, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<IReadOnlyList<MainlineEntry>>().Count <= count
					&& Contract.ForAll(Contract.Result<IReadOnlyList<MainlineEntry>>(), entry => entry.Seq <= fromSeq)
					&& ContractFacts.StrictlyDescending(Contract.Result<IReadOnlyList<MainlineEntry>>()),
					"PI-13: a page of landings is at or below the seq asked about, newest first, at most the size asked for"));

		Dbc.Def(static (IPathIndex p, IReadOnlyList<MainlineEntry> entries, CancellationToken ct) => p.RecordEntriesAsync(entries, ct),
			static (IPathIndex p, IReadOnlyList<MainlineEntry> entries, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(entries != null && Contract.ForAll(entries, entry => entry != null), "PI-3: the arguments are given"),
			// PI-14 (retired): a backfill also records landings above the indexed seq, into a bare or rebuilding index.
			static (IPathIndex p, IReadOnlyList<MainlineEntry> entries, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.ForAll(entries, entry => ContractFacts.Entry(p, entry.Seq) != null)), "PI-15: every seq recorded is held"),
			static (IPathIndex p, IReadOnlyList<MainlineEntry> entries, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.KeptHeld(Contract.OldValue(ContractFacts.EntriesAt(p, entries)), ContractFacts.EntriesAt(p, entries))),
					"PI-16: landings the index holds are left as they are"),
			static (IPathIndex p, IReadOnlyList<MainlineEntry> entries, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.EntryCount(p) >= Contract.OldValue(ContractFacts.EntryCount(p))), "PI-17: a backfill loses no landing"));
	}
}
