#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IViewStore"/>: heads are the only mutable pointers and move by compare-and-swap alone
/// (its docs, "Landing on mainline" and "Architecture" in <c>docs/reference.md</c>, <c>proofs/</c>' all-or-none move).
/// Each message starts with the clause's identifier (catalog: <c>docs/contracts.md</c>). The clauses compare with the
/// heads before the call, so they assume no concurrent writer of the same store while they are checked.
/// </summary>
[ContractClassFor(typeof(IViewStore))]
internal sealed class ViewStoreContracts
{
	public ViewStoreContracts()
	{
		Dbc.Def(static (IViewStore v, HeadName name, CancellationToken ct) => v.GetHeadAsync(name, ct),
			static (IViewStore v, HeadName name, CancellationToken ct) => Contract.Requires(ContractFacts.IsHeadName(name), "VS-1: a head has a name"));

		Dbc.Def(static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) => v.AdvanceHeadAsync(name, expected, next, ct),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Requires(ContractFacts.IsHeadName(name), "VS-1: a head has a name"),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Requires(!next.IsEmpty, "VS-2: a head points at an object"),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<HeadUpdate>().Success == (Contract.OldValue(ContractFacts.Head(v, name)) == expected)),
					"VS-3: a swap succeeds exactly when the head is where the caller expected (none for a new head)"),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Ensures(!Contract.Result<HeadUpdate>().Success || (Contract.Result<HeadUpdate>().Current == next && (!ContractFacts.Sequential || ContractFacts.Head(v, name) == next)),
					"VS-4: a successful swap moves the head to next and reports it"),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<HeadUpdate>().Success
					|| (ContractFacts.Head(v, name) == Contract.OldValue(ContractFacts.Head(v, name)) && Contract.Result<HeadUpdate>().Current == ContractFacts.Head(v, name))),
					"VS-5: a stale swap leaves the head where it is and returns it instead of failing"),
			static (IViewStore v, HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.OthersUnchanged(Contract.OldValue(ContractFacts.Heads(v)), ContractFacts.Heads(v), name),
					"VS-6: a swap or delete changes no other head"));

		Dbc.Def(static (IViewStore v, HeadName name, ObjectId expected, CancellationToken ct) => v.DeleteHeadAsync(name, expected, ct),
			static (IViewStore v, HeadName name, ObjectId expected, CancellationToken ct) =>
				Contract.Requires(ContractFacts.IsHeadName(name), "VS-1: a head has a name"),
			static (IViewStore v, HeadName name, ObjectId expected, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<bool>() == (Contract.OldValue(ContractFacts.Head(v, name)) == expected)),
					"VS-7: a head is deleted exactly when it still points at the expected object"),
			static (IViewStore v, HeadName name, ObjectId expected, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (Contract.Result<bool>() ? ContractFacts.Head(v, name) == null : ContractFacts.Head(v, name) == Contract.OldValue(ContractFacts.Head(v, name))),
					"VS-8: a delete removes the head, or leaves it as it was"),
			static (IViewStore v, HeadName name, ObjectId expected, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ContractFacts.OthersUnchanged(Contract.OldValue(ContractFacts.Heads(v)), ContractFacts.Heads(v), name),
					"VS-6: a swap or delete changes no other head"));
	}
}
