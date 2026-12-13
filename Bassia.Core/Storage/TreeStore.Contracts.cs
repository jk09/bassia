#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="ITreeStore"/>, from its docs and "Trees" in <c>docs/reference.md</c> (a tree's id is the
/// BLAKE3 hash of its canonical encoding wherever it is kept). Each message starts with the clause's identifier
/// (catalog: <c>docs/contracts.md</c>). Clauses that read the store again are sequential (<see cref="ContractChecks.Sequential"/>).
/// </summary>
[ContractClassFor(typeof(ITreeStore))]
internal sealed class TreeStoreContracts
{
	public TreeStoreContracts()
	{
		Dbc.Def(static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) => t.HasAsync(ids, ct),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(ids != null, "TS-1: the arguments are given"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires(Contract.ForAll(ids, id => !id.IsEmpty), "TS-2: a tree id is a hash, never empty"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<IReadOnlyList<bool>>().Count == ids.Count, "TS-3: has answers once per id, in order"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.HasAgreesWithGet(t, ids, Contract.Result<IReadOnlyList<bool>>()),
					"TS-4: has agrees with what a read finds"));

		Dbc.Def(static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) => t.GetManyAsync(ids, ct),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(ids != null, "TS-1: the arguments are given"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires(Contract.ForAll(ids, id => !id.IsEmpty), "TS-2: a tree id is a hash, never empty"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(Contract.ForAll(Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>().Keys, id => ids.Contains(id)),
					"TS-5: a read returns only trees asked for"),
			static (ITreeStore t, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.AllTreesHashed(Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-6: every tree returned hashes to its id (content addressing)"));

		Dbc.Def(static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) => t.GetSubtreesAsync(root, depth, limit, ct),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Requires(!root.IsEmpty, "TS-2: a tree id is a hash, never empty"),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Requires(depth >= 0 && limit >= 0, "TS-7: a walk has a depth and a limit"),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>().Count <= limit, "TS-8: a walk returns at most its limit of trees"),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.AllTreesHashed(Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-6: every tree returned hashes to its id (content addressing)"),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.SubtreesWellFormed(root, depth, Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-9: a walk returns the root and trees below it, none deeper than asked"),
			static (ITreeStore t, ObjectId root, int depth, int limit, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.SubtreesComplete(t, root, depth, limit, Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-10: a walk below its limit leaves out no tree within its depth that the store holds"));

		Dbc.Def(static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) => t.GetPathAsync(root, names, ct),
			static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(names != null && Contract.ForAll(names, name => name != null), "TS-1: the arguments are given"),
			static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) =>
				Contract.Requires(!root.IsEmpty, "TS-2: a tree id is a hash, never empty"),
			static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.AllTreesHashed(Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-6: every tree returned hashes to its id (content addressing)"),
			static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.PathWellFormed(root, names, Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-11: a path lookup returns exactly the trees along the path, stopping where a name is absent or not a directory"),
			static (ITreeStore t, ObjectId root, IReadOnlyList<string> names, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.PathComplete(t, root, names, Contract.Result<IReadOnlyDictionary<ObjectId, Tree>>()),
					"TS-12: a path lookup stops short only of a tree the store does not hold"));

		Dbc.Def(static (ITreeStore t, IReadOnlyList<(ObjectId Id, Tree Tree)> trees, CancellationToken ct) => t.PutManyAsync(trees, ct),
			static (ITreeStore t, IReadOnlyList<(ObjectId Id, Tree Tree)> trees, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(trees != null, "TS-1: the arguments are given"),
			static (ITreeStore t, IReadOnlyList<(ObjectId Id, Tree Tree)> trees, CancellationToken ct) =>
				Contract.Requires(ContractFacts.AllTreesHashed(trees), "TS-13: each id is the hash of its tree's canonical encoding"),
			static (ITreeStore t, IReadOnlyList<(ObjectId Id, Tree Tree)> trees, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || Contract.ForAll(trees, item => ContractFacts.HoldsTree(t, item.Id)),
					"TS-14: read-after-write: every tree put is held"));
	}
}

/// <summary>The contracts of <see cref="ITreeStoreMaintenance"/>, from its docs and "Garbage collection and scrubbing" (catalog: <c>docs/contracts.md</c>).</summary>
[ContractClassFor(typeof(ITreeStoreMaintenance))]
internal sealed class TreeStoreMaintenanceContracts
{
	public TreeStoreMaintenanceContracts()
	{
		Dbc.Def(static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> roots, CancellationToken ct) => m.ReachAsync(roots, ct),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> roots, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(roots != null, "TM-1: the arguments are given"),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> roots, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.ReachIsClosure(m, roots, Contract.Result<TreeReach>()),
					"TM-2: the reach is every tree held below the roots (roots included) and every non-directory entry of them, each once"));

		Dbc.Def(static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> ids, DateTimeOffset? olderThan, CancellationToken ct) => m.DeleteAsync(ids, olderThan, ct),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> ids, DateTimeOffset? olderThan, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(ids != null, "TM-1: the arguments are given"),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> ids, DateTimeOffset? olderThan, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<int>() >= 0 && Contract.Result<int>() <= Enumerable.Count(Enumerable.Distinct(ids)),
					"TM-3: a delete counts at most the trees it was given"),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> ids, DateTimeOffset? olderThan, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || Contract.Result<int>() == Contract.OldValue(ContractFacts.HeldTreeCount(m, ids)) - ContractFacts.HeldTreeCount(m, ids),
					"TM-4: a delete returns how many of the trees went"),
			static (ITreeStoreMaintenance m, IReadOnlyList<ObjectId> ids, DateTimeOffset? olderThan, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || olderThan != null || ContractFacts.HeldTreeCount(m, ids) == 0,
					"TM-5: a delete without a cutoff removes every tree it was given"));
	}
}
