#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="ILeaseRules"/>, from "Leases" in <c>docs/reference.md</c> and the <see cref="LeaseRuleSet"/>
/// docs. Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClassFor(typeof(ILeaseRules))]
internal sealed class LeaseRulesContracts
{
	public LeaseRulesContracts()
	{
		Dbc.Def(static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				r.Conflicts(prefixA, modeA, ownerA, prefixB, modeB, ownerB),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Requires<ArgumentNullException>(prefixA != null && prefixB != null, "LR-1: a lease prefix is a path"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(prefixA) && ContractFacts.IsNormalizable(prefixB),
					"LR-2: a lease prefix is a valid repository path"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Ensures(ownerA != ownerB || !Contract.Result<bool>(), "LR-3: leases of the same owner never conflict"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Ensures(Contract.Result<bool>() == r.Conflicts(prefixB, modeB, ownerB, prefixA, modeA, ownerA), "LR-4: conflict is symmetric"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Ensures(modeA != LeaseMode.Intent || modeB != LeaseMode.Intent || !Contract.Result<bool>(), "LR-5: intent leases coexist"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Ensures(ContractFacts.IsUnder(ContractFacts.CanonicalPrefix(prefixA).TrimEnd('/'), ContractFacts.CanonicalPrefix(prefixB))
					|| ContractFacts.IsUnder(ContractFacts.CanonicalPrefix(prefixB).TrimEnd('/'), ContractFacts.CanonicalPrefix(prefixA))
					|| !Contract.Result<bool>(),
					"LR-6: leases on disjoint prefixes never block each other"),
			static (ILeaseRules r, string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB) =>
				Contract.Ensures(ownerA == ownerB || Contract.Result<bool>() == ContractFacts.LeasesConflict(prefixA, modeA, prefixB, modeB),
					"LR-7: an exclusive lease excludes every lease of another owner at or below its prefix, and nothing else does"));

		Dbc.Def(static (ILeaseRules r, LeaseRequest request, LeaseRequest other) => r.Conflicts(request, other),
			static (ILeaseRules r, LeaseRequest request, LeaseRequest other) =>
				Contract.Requires<ArgumentNullException>(request != null && other != null, "LR-8: the requests and leases are given"),
			static (ILeaseRules r, LeaseRequest request, LeaseRequest other) =>
				Contract.Ensures(Contract.Result<bool>() == r.Conflicts(request.Prefix, request.Mode, request.Owner, other.Prefix, other.Mode, other.Owner),
					"LR-9: two requests conflict when their prefixes, modes and owners do"));

		Dbc.Def(static (ILeaseRules r, LeaseRequest request, IEnumerable<Lease> held) => r.Blocking(request, held),
			static (ILeaseRules r, LeaseRequest request, IEnumerable<Lease> held) =>
				Contract.Requires<ArgumentNullException>(request != null && held != null, "LR-8: the requests and leases are given"),
			static (ILeaseRules r, LeaseRequest request, IEnumerable<Lease> held) =>
				Contract.Ensures(Contract.ForAll(Contract.Result<IReadOnlyList<Lease>>(),
					lease => held.Contains(lease) && r.Conflicts(request.Prefix, request.Mode, request.Owner, lease.Prefix, lease.Mode, lease.Owner)),
					"LR-10: only held leases that conflict with the request block it"),
			static (ILeaseRules r, LeaseRequest request, IEnumerable<Lease> held) =>
				Contract.Ensures(Contract.ForAll(held, lease => !r.Conflicts(request.Prefix, request.Mode, request.Owner, lease.Prefix, lease.Mode, lease.Owner)
					|| Contract.Result<IReadOnlyList<Lease>>().Contains(lease)),
					"LR-11: every held lease that conflicts with the request blocks it"));

		Dbc.Def(static (ILeaseRules r, string prefix, string path) => r.Covers(prefix, path),
			static (ILeaseRules r, string prefix, string path) => Contract.Requires<ArgumentNullException>(prefix != null && path != null, "LR-1: a lease prefix is a path"),
			static (ILeaseRules r, string prefix, string path) => Contract.Ensures(Contract.Result<bool>() == ContractFacts.IsUnder(path, prefix),
				"LR-12: an exclusive lease covers its prefix and every path below it"));
	}
}
