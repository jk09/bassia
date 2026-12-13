namespace Bassia.Core.PropertyTests;

using Bassia.Core.Model;
using Bassia.Core.Storage;

/// <summary>A tree store behind its checking proxies, with its maintenance when it has one and the clock it runs on.</summary>
public sealed record TreeStores(ITreeStore Trees, ITreeStoreMaintenance? Maintenance, Clock Clock)
{
	public static TreeStores Memory()
	{
		var clock = new Clock();
		var store = new MemoryTreeStore { Clock = () => clock.Now };
		return new(Dbc.Make<ITreeStore>(store), Dbc.Make<ITreeStoreMaintenance>(store), clock);
	}

	public static TreeStores ObjectBacked() => new(Dbc.Make<ITreeStore>(new ObjectBackedTreeStore(new MemoryObjectStore())), null, new Clock());
}

public enum TreeAction { Put, PutUnderWrongId, Has, GetMany, Subtrees, Path, Reach, Delete, DeleteOlder, Tick }

/// <summary>
/// One call on a tree store, over a pool of nested trees: A in B, A and B in C, C and M in D - so equal subtrees repeat,
/// and a walk meets children the store lacks until they are put.
/// </summary>
public sealed record TreeStep(TreeAction Action, int[] Items, int Depth, int Limit, int[] Names)
{
	private static readonly ObjectId FileId = ObjectId.Of("file"u8);

	internal static readonly string[] NamePool = ["a", "b", "c", "x", "f", "g", "nope"];

	internal static readonly (ObjectId Id, Tree Tree)[] Pool = Build();

	private static (ObjectId, Tree)[] Build()
	{
		static (ObjectId, Tree) Of(params TreeEntry[] entries)
		{
			var tree = new Tree(entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToList());
			return (ObjectId.Of(ObjectCodec.Encode(tree)), tree);
		}

		static TreeEntry Dir(string name, ObjectId id) => new(name, EntryKind.Tree, id, 0);
		static TreeEntry File(string name) => new(name, EntryKind.File, FileId, 4);

		var a = Of(File("f"));
		var b = Of(Dir("a", a.Item1), File("g"));
		var c = Of(Dir("a", a.Item1), Dir("b", b.Item1));
		var m = Of(File("z"), File("f"));
		var d = Of(Dir("c", c.Item1), Dir("x", m.Item1));
		return [a, b, c, d, m];
	}

	private IReadOnlyList<ObjectId> Ids => Items.Select(item => Pool[item].Id).ToList();

	public void Apply(TreeStores stores)
	{
		var trees = stores.Trees;
		var root = Pool[Items.FirstOrDefault()].Id;
		switch (Action)
		{
			case TreeAction.Put: trees.PutManyAsync(Items.Select(item => Pool[item]).ToList()).GetAwaiter().GetResult(); break;
			case TreeAction.PutUnderWrongId: trees.PutManyAsync([(Pool[(Items.FirstOrDefault() + 1) % Pool.Length].Id, Pool[Items.FirstOrDefault()].Tree)]).GetAwaiter().GetResult(); break;
			case TreeAction.Has: trees.HasAsync(Ids).AsTask().GetAwaiter().GetResult(); break;
			case TreeAction.GetMany: trees.GetManyAsync(Ids).GetAwaiter().GetResult(); break;
			case TreeAction.Subtrees: trees.GetSubtreesAsync(root, Depth, Limit).GetAwaiter().GetResult(); break;
			case TreeAction.Path: trees.GetPathAsync(root, Names.Select(name => NamePool[name]).ToList()).GetAwaiter().GetResult(); break;
			case TreeAction.Reach: stores.Maintenance?.ReachAsync(Ids).GetAwaiter().GetResult(); break;
			case TreeAction.Delete: stores.Maintenance?.DeleteAsync(Ids).GetAwaiter().GetResult(); break;
			case TreeAction.DeleteOlder: stores.Maintenance?.DeleteAsync(Ids, stores.Clock.Now.AddMinutes(-Depth)).GetAwaiter().GetResult(); break;
			case TreeAction.Tick: stores.Clock.Now = stores.Clock.Now.AddMinutes(Depth + 1); break;
		}
	}

	public override string ToString()
	{
		var items = string.Join(", ", Items.Select(item => "ABCDM"[item]));
		return Action switch
		{
			TreeAction.Subtrees => $"Subtrees({"ABCDM"[Items.FirstOrDefault()]}, depth {Depth}, limit {Limit})",
			TreeAction.Path => $"Path({"ABCDM"[Items.FirstOrDefault()]}, /{string.Join("/", Names.Select(name => NamePool[name]))})",
			TreeAction.PutUnderWrongId => $"Put(id of {"ABCDM"[(Items.FirstOrDefault() + 1) % Pool.Length]}, tree {"ABCDM"[Items.FirstOrDefault()]})",
			TreeAction.DeleteOlder => $"Delete([{items}], older than now - {Depth} min)",
			TreeAction.Tick => $"Tick({Depth + 1} min)",
			_ => $"{Action}([{items}])",
		};
	}
}

public enum RegistryAction { Advance, AdvanceCandidate, RemoveCandidate, Remove, List, Get, Find, Stale, Unindexed, Record, Prune }

/// <summary>One call on the workspace registry, over small pools of ids, names, statuses, heads and times.</summary>
public sealed record RegistryStep(RegistryAction Action, int Workspace, int Name, int Status, int Head, int Expected, int Created, int Limit, int Reference)
{
	internal static readonly string[] Ids = ["w1", "w2", "w3"];

	private static readonly string[] Names = ["alpha", "alpha-2", "beta"];

	private static readonly string[] Statuses = [WorkspaceStatus.Open, WorkspaceStatus.Open, WorkspaceStatus.Landed, WorkspaceStatus.Closed];

	private static readonly string[] References = ["alpha", "al", "w", "w1", "beta", "zzz", ""];

	private static readonly ObjectId[] Heads = [.. Enumerable.Range(0, 4).Select(index => ObjectId.Of([(byte)(index + 40)]))];

	private ObjectId? ExpectedHead => Expected < Heads.Length ? Heads[Expected] : null;

	private WorkspaceSummary Summary =>
		new(Ids[Workspace], Names[Name], Statuses[Status], "agent", null, Created, Clock.Start.AddMinutes(Created),
			WorkspaceStatus.IsOpen(Statuses[Status]) ? null : Clock.Start.AddHours(1), Heads[Head], Heads[Created % Heads.Length], Heads[Name % Heads.Length]);

	private CandidateSummary Candidate =>
		new(Heads[Head], Heads[Created % Heads.Length], Heads[Name % Heads.Length], Created, IndexStep.PathPool.Take(Limit).ToList());

	public void Apply(IWorkspaceIndex index)
	{
		switch (Action)
		{
			case RegistryAction.Advance: index.AdvanceAsync(ExpectedHead, Summary).AsTask().GetAwaiter().GetResult(); break;
			case RegistryAction.AdvanceCandidate: index.AdvanceCandidateAsync(Ids[Workspace], ExpectedHead, Candidate).AsTask().GetAwaiter().GetResult(); break;
			case RegistryAction.RemoveCandidate: index.AdvanceCandidateAsync(Ids[Workspace], ExpectedHead, null).AsTask().GetAwaiter().GetResult(); break;
			case RegistryAction.Remove: index.RemoveAsync(Ids[Workspace], Heads[Expected % Heads.Length]).AsTask().GetAwaiter().GetResult(); break;
			case RegistryAction.List:
				index.ListAsync(Status % 2 == 0, Limit, Created % 2 == 0 ? null : Clock.Start.AddMinutes(Created)).GetAwaiter().GetResult();
				break;
			case RegistryAction.Get: index.GetAsync([Ids[Workspace], Ids[Name % Ids.Length], "unknown"]).GetAwaiter().GetResult(); break;
			case RegistryAction.Find: index.FindAsync(References[Reference]).GetAwaiter().GetResult(); break;
			case RegistryAction.Stale: index.StaleAsync(Created, ".bassia.toml").GetAwaiter().GetResult(); break;
			case RegistryAction.Unindexed: index.UnindexedAsync().GetAwaiter().GetResult(); break;
			case RegistryAction.Record: index.RecordAsync(Summary, Limit % 2 == 0 ? null : Candidate).AsTask().GetAwaiter().GetResult(); break;
			case RegistryAction.Prune: index.PruneAsync().AsTask().GetAwaiter().GetResult(); break;
		}
	}

	public override string ToString()
	{
		var expected = Expected < Heads.Length ? "#" + Expected : "null";
		return Action switch
		{
			RegistryAction.Advance => $"Advance({expected} -> {Ids[Workspace]} \"{Names[Name]}\" {Statuses[Status]} head #{Head} created +{Created})",
			RegistryAction.AdvanceCandidate => $"AdvanceCandidate({Ids[Workspace]}, {expected} -> #{Head}, seq {Created}, {Limit} paths)",
			RegistryAction.RemoveCandidate => $"RemoveCandidate({Ids[Workspace]}, {expected})",
			RegistryAction.Remove => $"Remove({Ids[Workspace]}, #{Expected % Heads.Length})",
			RegistryAction.List => $"List({(Status % 2 == 0 ? "open" : "closed")}, {Limit}{(Created % 2 == 0 ? "" : $", before +{Created}")})",
			RegistryAction.Get => $"Get({Ids[Workspace]}, {Ids[Name % Ids.Length]}, unknown)",
			RegistryAction.Find => $"Find(\"{References[Reference]}\")",
			RegistryAction.Stale => $"Stale({Created})",
			RegistryAction.Record => $"Record({Ids[Workspace]} \"{Names[Name]}\" {Statuses[Status]} head #{Head}{(Limit % 2 == 0 ? "" : $", candidate #{Head}")})",
			_ => $"{Action}()",
		};
	}
}

/// <summary>A step of a repair: rows recorded without moving heads (backfill), pruned, and read.</summary>
public sealed record RepairStep(RegistryStep Step)
{
	public override string ToString() => Step.ToString();
}

/// <summary>Generators of the tree and registry steps.</summary>
public sealed class DerivedSteps
{
	public static Arbitrary<TreeStep> TreeStep() =>
		Arb.From(
			from action in Gen.Frequency(
				(5, Gen.Constant(TreeAction.Put)), (1, Gen.Constant(TreeAction.PutUnderWrongId)), (2, Gen.Constant(TreeAction.Has)),
				(2, Gen.Constant(TreeAction.GetMany)), (4, Gen.Constant(TreeAction.Subtrees)), (4, Gen.Constant(TreeAction.Path)),
				(2, Gen.Constant(TreeAction.Reach)), (2, Gen.Constant(TreeAction.Delete)), (2, Gen.Constant(TreeAction.DeleteOlder)),
				(1, Gen.Constant(TreeAction.Tick)))
			from count in Gen.Choose(1, 3)
			from items in Gen.ArrayOf(Gen.Choose(0, PropertyTests.TreeStep.Pool.Length - 1), count)
			from depth in Gen.Choose(0, 3)
			from limit in Gen.Frequency((1, Gen.Constant(0)), (6, Gen.Choose(1, 6)))
			from length in Gen.Choose(0, 3)
			from names in Gen.ArrayOf(Gen.Frequency((4, Gen.Choose(0, 3)), (1, Gen.Choose(4, PropertyTests.TreeStep.NamePool.Length - 1))), length)
			select new TreeStep(action, items, depth, limit, names));

	private static Gen<PropertyTests.RegistryStep> Registry(params (int Weight, RegistryAction Action)[] actions) =>
		from action in Gen.Frequency(actions.Select(pair => (pair.Weight, Gen.Constant(pair.Action))).ToArray())
		from workspace in Gen.Choose(0, PropertyTests.RegistryStep.Ids.Length - 1)
		from name in Gen.Choose(0, 2)
		from status in Gen.Choose(0, 3)
		from head in Gen.Choose(0, 3)
		from expected in Gen.Choose(0, 4)
		from created in Gen.Choose(0, 3)
		from limit in Gen.Choose(0, 4)
		from reference in Gen.Choose(0, 6)
		select new PropertyTests.RegistryStep(action, workspace, name, status, head, expected, created, limit, reference);

	private static readonly (int, RegistryAction)[] Queries =
	[
		(2, RegistryAction.List), (2, RegistryAction.Get), (2, RegistryAction.Find), (2, RegistryAction.Stale), (1, RegistryAction.Unindexed),
	];

	public static Arbitrary<RegistryStep> RegistryStep() =>
		Arb.From(Registry([(8, RegistryAction.Advance), (3, RegistryAction.AdvanceCandidate), (1, RegistryAction.RemoveCandidate), (2, RegistryAction.Remove), .. Queries]));

	public static Arbitrary<RepairStep> RepairStep() =>
		Arb.From(Registry([(6, RegistryAction.Record), (2, RegistryAction.Prune), .. Queries]).Select(step => new RepairStep(step)));
}

/// <summary>Call sequences on the tree stores and the workspace registry; invariants and postconditions are checked after every step.</summary>
[Properties(Arbitrary = [typeof(DerivedSteps)], MaxTest = 200)]
public sealed class DerivedStoreProperties
{
	private static IWorkspaceIndex Registry() => Dbc.Make<IWorkspaceIndex>(new MemoryWorkspaceIndex(new MemoryViewStore(), new MemoryPathIndex()));

	[Property]
	public Property Memory_tree_store_calls_keep_the_contracts(TreeStep[] steps) =>
		DbcPropertyTest.CheckSequence(TreeStores.Memory, steps.Select(step => (Action<TreeStores>)step.Apply));

	[Property]
	public Property Object_backed_tree_store_calls_keep_the_contracts(TreeStep[] steps) =>
		DbcPropertyTest.CheckSequence(TreeStores.ObjectBacked, steps.Select(step => (Action<TreeStores>)step.Apply));

	[Property]
	public Property Registry_calls_keep_the_contracts(RegistryStep[] steps) =>
		DbcPropertyTest.CheckSequence(Registry, steps.Select(step => (Action<IWorkspaceIndex>)step.Apply));

	// Recording rows without moving heads leaves rows that describe no head; the swap clauses (WI-5) assume the registry
	// describes its heads, so repairs (record, prune, read) run in sequences of their own, without swaps.
	[Property]
	public Property Registry_repairs_keep_the_contracts(RepairStep[] steps) =>
		DbcPropertyTest.CheckSequence(Registry, steps.Select(step => (Action<IWorkspaceIndex>)step.Step.Apply));
}
