namespace Bassia.Core.PropertyTests;

using System.Text;
using Bassia.Core.Model;
using Bassia.Core.Storage;

/// <summary>An object store behind its two checking proxies: the trait and maintenance.</summary>
public sealed record ObjectStores(IObjectStore Objects, IObjectStoreMaintenance Maintenance)
{
	public static ObjectStores Over<T>(T store) where T : IObjectStore, IObjectStoreMaintenance =>
		new(Dbc.Make<IObjectStore>(store), Dbc.Make<IObjectStoreMaintenance>(store));
}

public enum ObjectAction { Put, PutUnderWrongId, Has, Stat, Read, ReadRange, BeginUpload, Delete }

/// <summary>One call on an object store, over a pool of contents so calls meet objects that are there.</summary>
public sealed record ObjectStep(ObjectAction Action, int Item, int Other, long Offset, long Length)
{
	internal static readonly byte[][] Contents =
	[
		[], Encoding.UTF8.GetBytes("a"), Encoding.UTF8.GetBytes("hello, bassia"),
		Enumerable.Range(0, 300).Select(index => (byte)(index * 7)).ToArray(), Encoding.UTF8.GetBytes("b"),
	];

	internal static ObjectId Id(int item) => ObjectId.Of(Contents[item]);

	public void Apply(ObjectStores stores)
	{
		var objects = stores.Objects;
		switch (Action)
		{
			case ObjectAction.Put: objects.PutAsync(Id(Item), Contents[Item]).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.PutUnderWrongId: objects.PutAsync(Id(Other), Contents[Item]).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.Has: objects.HasAsync([Id(Item), Id(Other), Id(Item)]).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.Stat: objects.StatAsync(Id(Item)).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.Read: objects.ReadAsync(Id(Item)).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.ReadRange: objects.ReadAsync(Id(Item), new ByteRange(Offset, Length)).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.BeginUpload: objects.BeginUploadAsync(Id(Item), Length).AsTask().GetAwaiter().GetResult(); break;
			case ObjectAction.Delete: stores.Maintenance.DeleteAsync(Id(Item)).AsTask().GetAwaiter().GetResult(); break;
		}
	}

	public override string ToString() => Action switch
	{
		ObjectAction.PutUnderWrongId => $"Put(id of #{Other}, bytes of #{Item})",
		ObjectAction.Has => $"Has(#{Item}, #{Other}, #{Item})",
		ObjectAction.ReadRange => $"Read(#{Item}, {Offset}..+{Length})",
		ObjectAction.BeginUpload => $"BeginUpload(#{Item}, {Length})",
		_ => $"{Action}(#{Item})",
	};
}

public enum HeadAction { Get, Advance, Delete }

/// <summary>One call on a view store, over a pool of heads and objects.</summary>
public sealed record HeadStep(HeadAction Action, int Head, int Expected, int Next)
{
	internal static readonly string?[] Heads = ["main", "ws/a", "ws/b", "rc/a", "name/x", null];

	internal static readonly ObjectId[] Ids = [.. Enumerable.Range(0, 4).Select(index => ObjectId.Of([(byte)index]))];

	private HeadName Name => new(Heads[Head]!);

	// Expected: an index into Ids, or Ids.Length for "no head yet".
	private ObjectId? ExpectedId => Expected < Ids.Length ? Ids[Expected] : null;

	public void Apply(IViewStore views)
	{
		switch (Action)
		{
			case HeadAction.Get: views.GetHeadAsync(Name).AsTask().GetAwaiter().GetResult(); break;
			case HeadAction.Advance: views.AdvanceHeadAsync(Name, ExpectedId, Ids[Next]).AsTask().GetAwaiter().GetResult(); break;
			case HeadAction.Delete: views.DeleteHeadAsync(Name, Ids[Expected % Ids.Length]).AsTask().GetAwaiter().GetResult(); break;
		}
	}

	public override string ToString() => Action switch
	{
		HeadAction.Advance => $"Advance({Heads[Head] ?? "<none>"}, {(Expected < Ids.Length ? "#" + Expected : "null")} -> #{Next})",
		HeadAction.Delete => $"Delete({Heads[Head] ?? "<none>"}, #{Expected % Ids.Length})",
		_ => $"Get({Heads[Head] ?? "<none>"})",
	};
}

public enum IndexAction { Apply, ApplyWithEntry, ApplyWithWrongEntry, Get, GetMany, GetEntry, ListEntries, RecordEntries, Counts }

/// <summary>One call on a path index, over a pool of paths and small seqs.</summary>
public sealed record IndexStep(IndexAction Action, int Seq, int[] Paths, int[] Leaves, int Count)
{
	internal static readonly string[] PathPool = ["a", "a/b", "a/c", "d", "a/b/e"];

	private static readonly ObjectId[] Ids = [.. Enumerable.Range(0, 3).Select(index => ObjectId.Of([(byte)(index + 10)]))];

	internal static MainlineEntry Entry(long seq) =>
		new(seq, Ids[0], Ids[1], Ids[2], Ids[(int)(seq % 3)], seq == 0 ? null : $"ws-{seq}", Clock.Start.AddMinutes(seq));

	// Leaf index 0 is a deletion; others a file.
	private static Leaf? LeafOf(int leaf) => leaf == 0 ? null : new Leaf(EntryKind.File, Ids[leaf % Ids.Length], leaf);

	private IReadOnlyList<PathChange> Changes => Paths.Select((path, index) => new PathChange(PathPool[path], LeafOf(Leaves[index % Leaves.Length]))).ToList();

	public void Apply(IPathIndex index)
	{
		switch (Action)
		{
			case IndexAction.Apply: index.ApplyAsync(Seq, Changes).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.ApplyWithEntry: index.ApplyAsync(Seq, Changes, Entry(Seq)).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.ApplyWithWrongEntry: index.ApplyAsync(Seq, Changes, Entry(Seq + 1)).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.Get: index.GetAsync(PathPool[Paths.FirstOrDefault()], Seq).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.GetMany: index.GetManyAsync(Paths.Select(path => PathPool[path]).ToList(), Seq).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.GetEntry: index.GetEntryAsync(Seq).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.ListEntries: index.ListEntriesAsync(Seq, Count).GetAwaiter().GetResult(); break;
			case IndexAction.RecordEntries: index.RecordEntriesAsync(Paths.Select(path => Entry(path)).ToList()).AsTask().GetAwaiter().GetResult(); break;
			case IndexAction.Counts:
				index.EntryCountAsync().AsTask().GetAwaiter().GetResult();
				index.IndexedSeqAsync().AsTask().GetAwaiter().GetResult();
				break;
		}
	}

	public override string ToString() => Action switch
	{
		IndexAction.Apply or IndexAction.ApplyWithEntry or IndexAction.ApplyWithWrongEntry =>
			$"{Action}({Seq}, [{string.Join(", ", Changes.Select(change => change.Path + (change.Leaf is null ? " deleted" : " = #" + change.Leaf.Size)))}])",
		IndexAction.Get => $"Get({PathPool[Paths.FirstOrDefault()]}, {Seq})",
		IndexAction.GetMany => $"GetMany([{string.Join(", ", Paths.Select(path => PathPool[path]))}], {Seq})",
		IndexAction.ListEntries => $"ListEntries({Seq}, {Count})",
		IndexAction.RecordEntries => $"RecordEntries(seqs {string.Join(", ", Paths)})",
		IndexAction.GetEntry => $"GetEntry({Seq})",
		_ => "EntryCount(), IndexedSeq()",
	};
}

/// <summary>A lease store behind its checking proxy, with the clock it runs on and the leases granted so far.</summary>
public sealed record LeaseStores(ILeaseStore Leases, Clock Clock, List<Lease> Granted)
{
	public static LeaseStores Make()
	{
		var clock = new Clock();
		return new(Dbc.Make<ILeaseStore>(new MemoryLeaseStore { Clock = () => clock.Now }), clock, []);
	}
}

public enum LeaseAction { Acquire, Renew, RenewWithOldToken, Release, ReleaseWithOldToken, List, Get, Tick }

/// <summary>One call on a lease store: requests over the prefix pool, renewals and releases of what was granted.</summary>
public sealed record LeaseStep(LeaseAction Action, LeaseRequest Request, int Which, int Minutes)
{
	private Lease? Pick(LeaseStores stores) => stores.Granted.Count == 0 ? null : stores.Granted[Which % stores.Granted.Count];

	public void Apply(LeaseStores stores)
	{
		var leases = stores.Leases;
		var lease = Pick(stores);
		switch (Action)
		{
			case LeaseAction.Acquire:
				var result = leases.AcquireAsync(Request with { Ttl = TimeSpan.FromMinutes(Minutes) }).AsTask().GetAwaiter().GetResult();
				if (result.Lease is { } granted)
				{
					stores.Granted.Add(granted);
				}

				break;
			case LeaseAction.Renew when lease is not null: leases.RenewAsync(lease.Id, lease.Token, TimeSpan.FromMinutes(Minutes)).AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.RenewWithOldToken when lease is not null: leases.RenewAsync(lease.Id, lease.Token - 1, TimeSpan.FromMinutes(Minutes)).AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.Release when lease is not null: leases.ReleaseAsync(lease.Id, lease.Token).AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.ReleaseWithOldToken when lease is not null: leases.ReleaseAsync(lease.Id, lease.Token - 1).AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.List: leases.ListAsync(Which % 2 == 0 ? null : Request.Prefix).AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.Get: leases.GetAsync(lease?.Id ?? "none").AsTask().GetAwaiter().GetResult(); break;
			case LeaseAction.Tick: stores.Clock.Now = stores.Clock.Now.AddMinutes(Minutes); break;
		}
	}

	public override string ToString() => Action switch
	{
		LeaseAction.Acquire => $"Acquire({Request.Prefix}, {Request.Mode}, {Request.Owner}, {Minutes} min)",
		LeaseAction.List => $"List({(Which % 2 == 0 ? "all" : Request.Prefix)})",
		LeaseAction.Tick => $"Tick({Minutes} min)",
		_ => $"{Action}(granted #{Which})",
	};
}

/// <summary>Generators of the store steps.</summary>
public static class StoreSteps
{
	private static readonly Gen<int> Item = Gen.Choose(0, PropertyTests.ObjectStep.Contents.Length - 1);

	public static Arbitrary<ObjectStep> ObjectStep() =>
		Arb.From(
			from action in Gen.Frequency(
				(5, Gen.Constant(ObjectAction.Put)), (1, Gen.Constant(ObjectAction.PutUnderWrongId)), (2, Gen.Constant(ObjectAction.Has)),
				(2, Gen.Constant(ObjectAction.Stat)), (2, Gen.Constant(ObjectAction.Read)), (3, Gen.Constant(ObjectAction.ReadRange)),
				(1, Gen.Constant(ObjectAction.BeginUpload)), (2, Gen.Constant(ObjectAction.Delete)))
			from item in Item
			from other in Item
			from offset in Gen.Frequency((4, Gen.Choose(0, 20).Select(value => (long)value)), (1, Gen.Elements(-1L, 299L, 300L, 1000L)))
			from length in Gen.Frequency((4, Gen.Choose(0, 20).Select(value => (long)value)), (1, Gen.Elements(-1L, 300L, long.MaxValue / 2)))
			select new ObjectStep(action, item, other, offset, length));

	public static Arbitrary<HeadStep> HeadStep() =>
		Arb.From(
			from action in Gen.Frequency((2, Gen.Constant(HeadAction.Get)), (6, Gen.Constant(HeadAction.Advance)), (2, Gen.Constant(HeadAction.Delete)))
			from head in Gen.Frequency((20, Gen.Choose(0, 4)), (1, Gen.Constant(5)))
			from expected in Gen.Choose(0, PropertyTests.HeadStep.Ids.Length)
			from next in Gen.Choose(0, PropertyTests.HeadStep.Ids.Length - 1)
			select new HeadStep(action, head, expected, next));

	public static Arbitrary<IndexStep> IndexStep() =>
		Arb.From(
			from action in Gen.Frequency(
				(4, Gen.Constant(IndexAction.Apply)), (4, Gen.Constant(IndexAction.ApplyWithEntry)), (1, Gen.Constant(IndexAction.ApplyWithWrongEntry)),
				(2, Gen.Constant(IndexAction.Get)), (2, Gen.Constant(IndexAction.GetMany)), (1, Gen.Constant(IndexAction.GetEntry)),
				(2, Gen.Constant(IndexAction.ListEntries)), (2, Gen.Constant(IndexAction.RecordEntries)), (1, Gen.Constant(IndexAction.Counts)))
			from seq in Gen.Choose(0, 8)
			from count in Gen.Choose(0, 4)
			from paths in Gen.ArrayOf(Gen.Choose(0, PropertyTests.IndexStep.PathPool.Length - 1), count)
			from leaves in Gen.ArrayOf(Gen.Choose(0, 3), 4)
			from page in Gen.Frequency((6, Gen.Choose(0, 5)), (1, Gen.Constant(-1)))
			select new IndexStep(action, seq, paths, leaves, page));

	public static Arbitrary<LeaseStep> LeaseStep() =>
		Arb.From(
			from action in Gen.Frequency(
				(6, Gen.Constant(LeaseAction.Acquire)), (2, Gen.Constant(LeaseAction.Renew)), (1, Gen.Constant(LeaseAction.RenewWithOldToken)),
				(2, Gen.Constant(LeaseAction.Release)), (1, Gen.Constant(LeaseAction.ReleaseWithOldToken)), (2, Gen.Constant(LeaseAction.List)),
				(1, Gen.Constant(LeaseAction.Get)), (2, Gen.Constant(LeaseAction.Tick)))
			from request in Generators.LeaseRequest().Generator
			from which in Gen.Choose(0, 9)
			from minutes in Gen.Frequency((6, Gen.Choose(1, 10)), (1, Gen.Constant(0)))
			select new LeaseStep(action, request, which, minutes));
}

/// <summary>Call sequences on the stores; invariants and postconditions are checked after every step.</summary>
[Properties(Arbitrary = [typeof(StoreSteps)], MaxTest = 200)]
public sealed class StoreProperties
{
	[Property]
	public Property Memory_object_store_calls_keep_the_contracts(ObjectStep[] steps) =>
		DbcPropertyTest.CheckSequence(() => ObjectStores.Over(new MemoryObjectStore()), steps.Select(step => (Action<ObjectStores>)step.Apply));

	[Property(MaxTest = 60)]
	public Property Disk_object_store_calls_keep_the_contracts(ObjectStep[] steps)
	{
		var root = Directory.CreateTempSubdirectory("bassia-props-").FullName;
		try
		{
			return DbcPropertyTest.CheckSequence(() => ObjectStores.Over(new DiskObjectStore(root)), steps.Select(step => (Action<ObjectStores>)step.Apply));
		}
		finally
		{
			Directory.Delete(root, recursive: true);
		}
	}

	[Property]
	public Property View_store_calls_keep_the_contracts(HeadStep[] steps) =>
		DbcPropertyTest.CheckSequence(() => Dbc.Make<IViewStore>(new MemoryViewStore()), steps.Select(step => (Action<IViewStore>)step.Apply));

	[Property]
	public Property Path_index_calls_keep_the_contracts(IndexStep[] steps) =>
		DbcPropertyTest.CheckSequence(() => Dbc.Make<IPathIndex>(new MemoryPathIndex()), steps.Select(step => (Action<IPathIndex>)step.Apply));

	[Property]
	public Property Lease_store_calls_keep_the_contracts(LeaseStep[] steps) =>
		DbcPropertyTest.CheckSequence(LeaseStores.Make, steps.Select(step => (Action<LeaseStores>)step.Apply));
}
