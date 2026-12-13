#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="ILeaseStore"/>: advisory leases with fencing tokens ("Leases" in
/// <c>docs/reference.md</c>, the <see cref="Lease"/> docs). Each message starts with the clause's identifier (catalog:
/// <c>docs/contracts.md</c>). The clauses read the live leases again, so a lease expiring in between can make one
/// report a lease as missing; they assume time to live longer than the check.
/// </summary>
[ContractClassFor(typeof(ILeaseStore))]
internal sealed class LeaseStoreContracts
{
	public LeaseStoreContracts()
	{
		Dbc.Def(static (ILeaseStore s) => Contract.Invariant(!ContractFacts.Sequential || (ContractFacts.LiveLeasesCompatible(s)),
			"LS-1: no two live leases conflict, and each holds its own fencing token"));

		Dbc.Def(static (ILeaseStore s, LeaseRequest request, CancellationToken ct) => s.AcquireAsync(request, ct),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(request != null, "LS-2: a request is given"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Requires<ArgumentException>(ContractFacts.IsNormalizable(request.Prefix), "LS-3: a lease prefix is a valid repository path"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Ensures(!Contract.Result<LeaseResult>().Granted || Contract.Result<LeaseResult>().Blocking.Count == 0,
					"LS-4: a granted lease has nothing in its way"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<LeaseResult>().Lease == null
					|| (Contract.Result<LeaseResult>().Lease!.Prefix == ContractFacts.CanonicalPrefix(request.Prefix)
						&& Contract.Result<LeaseResult>().Lease!.Mode == request.Mode && Contract.Result<LeaseResult>().Lease!.Owner == request.Owner
						&& Contract.Result<LeaseResult>().Lease!.Run == request.Run
						&& Contract.Result<LeaseResult>().Lease!.Expires == Contract.Result<LeaseResult>().Lease!.Granted + request.Ttl),
					"LS-5: a lease is the one asked for, on the canonical prefix, for its time to live"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<LeaseResult>().Lease == null || Contract.Result<LeaseResult>().Lease!.Token > Contract.OldValue(ContractFacts.HighestToken(s))),
					"LS-6: the fencing token grows with every grant"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<LeaseResult>().Lease == null || ContractFacts.ConflictsWithNoLiveLease(s, Contract.Result<LeaseResult>().Lease!)),
					"LS-7: an exclusive lease excludes every overlapping lease of another owner; intent leases coexist"),
			static (ILeaseStore s, LeaseRequest request, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.AllConflict(request, Contract.Result<LeaseResult>().Blocking), "LS-8: only conflicting leases are reported in the way"));

		Dbc.Def(static (ILeaseStore s, string id, long token, TimeSpan ttl, CancellationToken ct) => s.RenewAsync(id, token, ttl, ct),
			static (ILeaseStore s, string id, long token, TimeSpan ttl, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<Lease>() == null || (Contract.Result<Lease>().Id == id && Contract.Result<Lease>().Token == token),
					"LS-9: only the holder of the current token renews a lease"),
			static (ILeaseStore s, string id, long token, TimeSpan ttl, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<Lease>() == null || ContractFacts.SameHolding(Contract.OldValue(ContractFacts.LiveLease(s, id)), Contract.Result<Lease>())),
					"LS-10: renewing a live lease moves only its expiry"));

		Dbc.Def(static (ILeaseStore s, string id, long token, CancellationToken ct) => s.ReleaseAsync(id, token, ct),
			static (ILeaseStore s, string id, long token, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.LiveLease(s, id) == null || ContractFacts.LiveLease(s, id)!.Token != token),
					"LS-11: a released lease is no longer held by that token"));

		Dbc.Def(static (ILeaseStore s, string? prefix, CancellationToken ct) => s.ListAsync(prefix, ct),
			static (ILeaseStore s, string? prefix, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.AllOverlap(Contract.Result<IReadOnlyList<Lease>>(), prefix), "LS-12: a listing by prefix holds only leases overlapping it"),
			static (ILeaseStore s, string? prefix, CancellationToken ct) =>
				Contract.Ensures(ContractFacts.SortedByPrefix(Contract.Result<IReadOnlyList<Lease>>()), "LS-13: leases are listed by prefix"));

		Dbc.Def(static (ILeaseStore s, string id, CancellationToken ct) => s.GetAsync(id, ct),
			static (ILeaseStore s, string id, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<Lease>() == null || Contract.Result<Lease>().Id == id, "LS-14: a lease is found by its id"));
	}
}
