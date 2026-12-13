#define CONTRACTS_FULL
namespace Bassia.Core.Storage;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using ContractCheck;

/// <summary>
/// The contracts of <see cref="IObjectStore"/>, from its docs, <see cref="ObjectId"/> ("the BLAKE3-256 hash of its stored
/// bytes") and "Architecture" in <c>docs/reference.md</c>. Each message starts with the clause's identifier (catalog:
/// <c>docs/contracts.md</c>). Clauses that read the store again assume no concurrent delete of the same object.
/// </summary>
[ContractClassFor(typeof(IObjectStore))]
internal sealed class ObjectStoreContracts
{
	public ObjectStoreContracts()
	{
		Dbc.Def(static (IObjectStore s, IReadOnlyList<ObjectId> ids, CancellationToken ct) => s.HasAsync(ids, ct),
			static (IObjectStore s, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires<ArgumentNullException>(ids != null, "OS-1: the ids asked about are given"),
			static (IObjectStore s, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Requires(Contract.ForAll(ids, id => !id.IsEmpty), "OS-2: an object id is a hash, never empty"),
			static (IObjectStore s, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<IReadOnlyList<bool>>().Count == ids.Count, "OS-3: has answers once per id, in order"),
			static (IObjectStore s, IReadOnlyList<ObjectId> ids, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.AgreesWithStat(s, ids, Contract.Result<IReadOnlyList<bool>>())), "OS-4: has agrees with stat"));

		Dbc.Def(static (IObjectStore s, ObjectId id, CancellationToken ct) => s.StatAsync(id, ct),
			static (IObjectStore s, ObjectId id, CancellationToken ct) => Contract.Requires(!id.IsEmpty, "OS-2: an object id is a hash, never empty"),
			static (IObjectStore s, ObjectId id, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.StatMatchesRead(s, id, Contract.Result<ObjectStat>())),
					"OS-5: stat finds exactly the objects read finds, with their id and length"));

		Dbc.Def(static (IObjectStore s, ObjectId id, ByteRange? range, CancellationToken ct) => s.ReadAsync(id, range, ct),
			static (IObjectStore s, ObjectId id, ByteRange? range, CancellationToken ct) => Contract.Requires(!id.IsEmpty, "OS-2: an object id is a hash, never empty"),
			static (IObjectStore s, ObjectId id, ByteRange? range, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || ((Contract.Result<ReadOnlyMemory<byte>?>() == null) == !ContractFacts.Holds(s, id)),
					"OS-6: read returns null exactly for objects the store does not hold"),
			static (IObjectStore s, ObjectId id, ByteRange? range, CancellationToken ct) =>
				Contract.Ensures(range != null || Contract.Result<ReadOnlyMemory<byte>?>() == null || ContractFacts.HashesTo(Contract.Result<ReadOnlyMemory<byte>?>(), id),
					"OS-7: an object read whole hashes to its id (content addressing)"),
			static (IObjectStore s, ObjectId id, ByteRange? range, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (range == null || ContractFacts.IsSlice(s, id, range.Value, Contract.Result<ReadOnlyMemory<byte>?>())),
					"OS-8: a ranged read is that range of the object, clamped to its bounds"));

		Dbc.Def(static (IObjectStore s, ObjectId id, ReadOnlyMemory<byte> bytes, CancellationToken ct) => s.PutAsync(id, bytes, ct),
			static (IObjectStore s, ObjectId id, ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
				Contract.Requires(ContractFacts.HashesTo(bytes, id), "OS-9: the id of a stored object is the hash of its bytes"),
			static (IObjectStore s, ObjectId id, ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.Holds(s, id)), "OS-10: read-after-write: a put object is held"),
			static (IObjectStore s, ObjectId id, ReadOnlyMemory<byte> bytes, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (ContractFacts.HashesTo(ContractFacts.Read(s, id), id)),
					"OS-11: objects are immutable: after a put, idempotent, the object's bytes hash to its id"));

		Dbc.Def(static (IObjectStore s, ObjectId id, long length, CancellationToken ct) => s.BeginUploadAsync(id, length, ct),
			static (IObjectStore s, ObjectId id, long length, CancellationToken ct) => Contract.Requires(!id.IsEmpty, "OS-2: an object id is a hash, never empty"),
			static (IObjectStore s, ObjectId id, long length, CancellationToken ct) => Contract.Requires(length >= 0, "OS-12: an upload has a length"),
			static (IObjectStore s, ObjectId id, long length, CancellationToken ct) =>
				Contract.Ensures(Contract.Result<UploadTicket>().Id == id, "OS-13: an upload ticket is for the object asked about"));
	}
}

/// <summary>The contracts of <see cref="IObjectStoreMaintenance"/> (catalog: <c>docs/contracts.md</c>).</summary>
[ContractClassFor(typeof(IObjectStoreMaintenance))]
internal sealed class ObjectStoreMaintenanceContracts
{
	public ObjectStoreMaintenanceContracts()
	{
		Dbc.Def(static (IObjectStoreMaintenance m, ObjectId id, CancellationToken ct) => m.DeleteAsync(id, ct),
			static (IObjectStoreMaintenance m, ObjectId id, CancellationToken ct) => Contract.Requires(!id.IsEmpty, "OM-1: an object id is a hash, never empty"),
			static (IObjectStoreMaintenance m, ObjectId id, CancellationToken ct) =>
				Contract.Ensures(!ContractFacts.Sequential || (!ContractFacts.Holds(m, id)), "OM-2: a deleted object is no longer held"));
	}
}
