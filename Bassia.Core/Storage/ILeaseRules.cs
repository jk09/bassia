#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;

/// <summary>
/// Hierarchical lease compatibility (<see cref="LeaseRules"/>): exclusive leases exclude every overlapping lease below
/// or at their prefix, intent leases coexist, leases of one owner never conflict. Contracts <c>LR-*</c> in
/// <see cref="LeaseRulesContracts"/> (catalog: <c>docs/contracts.md</c>).
/// </summary>
[ContractClass(typeof(LeaseRulesContracts))]
public interface ILeaseRules
{
	/// <summary>Whether a lease on <paramref name="prefixA"/> and one on <paramref name="prefixB"/> cannot be held together.</summary>
	[Pure]
	bool Conflicts(string prefixA, LeaseMode modeA, string ownerA, string prefixB, LeaseMode modeB, string ownerB);

	/// <summary>Whether two requests cannot be granted together.</summary>
	[Pure]
	bool Conflicts(LeaseRequest request, LeaseRequest other);

	/// <summary>The leases of <paramref name="held"/> that stand in the way of <paramref name="request"/>.</summary>
	[Pure]
	IReadOnlyList<Lease> Blocking(LeaseRequest request, IEnumerable<Lease> held);

	/// <summary>Whether an exclusive lease on <paramref name="prefix"/> covers <paramref name="path"/>.</summary>
	[Pure]
	bool Covers(string prefix, string path);
}
