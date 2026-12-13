namespace Bassia.Core.PropertyTests;

using Bassia.Core.Model;
using Bassia.Core.Storage;

/// <summary>Properties of the path rules (<see cref="IPathNames"/>, contracts PN-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class PathNamesProperties
{
	private static IPathNames Make() => Dbc.Make<IPathNames>(new PathNameRules());

	[Property]
	public Property IsValidName_keeps_the_contracts(RawPath name) => DbcPropertyTest.Check(Make, p => p.IsValidName(name.Value));

	[Property]
	public Property Normalize_keeps_the_contracts(RawPath path) => DbcPropertyTest.Check(Make, p => p.Normalize(path.Value));

	[Property]
	public Property Split_keeps_the_contracts(RawPath path) => DbcPropertyTest.Check(Make, p => p.Split(path.Value));

	[Property]
	public Property Join_keeps_the_contracts(RawPath parent, RawPath name) => DbcPropertyTest.Check(Make, p => p.Join(parent.Value, name.Value));

	[Property]
	public Property Parent_and_Name_keep_the_contracts(RawPath path) =>
		DbcPropertyTest.Check(Make, p => (p.Parent(path.Value), p.Name(path.Value)));

	[Property]
	public Property IsUnder_keeps_the_contracts(RawPath path, RawPath prefix) => DbcPropertyTest.Check(Make, p => p.IsUnder(path.Value, prefix.Value));

	[Property]
	public Property Overlap_keeps_the_contracts(RawPath a, RawPath b) => DbcPropertyTest.Check(Make, p => p.Overlap(a.Value, b.Value));

	[Property]
	public Property Prefix_keeps_the_contracts(RawPath prefix) => DbcPropertyTest.Check(Make, p => p.Prefix(prefix.Value));

	[Property]
	public Property Ancestors_keep_the_contracts(RawPath prefix) => DbcPropertyTest.Check(Make, p => p.Ancestors(prefix.Value).ToList());

	[Property]
	public Property Ancestors_of_canonical_prefixes_keep_the_contracts(LeasePrefix prefix) =>
		DbcPropertyTest.Check(Make, p => p.Ancestors(PathNames.Prefix(prefix.Value)).ToList());

	[Property]
	public Property Any_calls_keep_the_contracts() =>
		DbcPropertyTest.CheckCalls(Make, new CallOptions { ArbMap = ArbMap.Default.Merge<PathStrings>() });
}

/// <summary>Properties of the lease rules (<see cref="ILeaseRules"/>, contracts LR-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class LeaseRulesProperties
{
	private static ILeaseRules Make() => Dbc.Make<ILeaseRules>(new LeaseRuleSet());

	[Property]
	public Property Conflicts_keeps_the_contracts(LeasePrefix a, LeaseMode modeA, bool sameOwner, LeasePrefix b, LeaseMode modeB) =>
		DbcPropertyTest.Check(Make, r => r.Conflicts(a.Value, modeA, "w1", b.Value, modeB, sameOwner ? "w1" : "w2"));

	[Property]
	public Property Conflicts_on_any_paths_keeps_the_contracts(RawPath a, LeaseMode modeA, RawPath b, LeaseMode modeB) =>
		DbcPropertyTest.Check(Make, r => r.Conflicts(a.Value, modeA, "w1", b.Value, modeB, "w2"));

	[Property]
	public Property Conflicts_of_requests_keeps_the_contracts(LeaseRequest request, LeaseRequest other) =>
		DbcPropertyTest.Check(Make, r => r.Conflicts(request, other));

	[Property]
	public Property Blocking_keeps_the_contracts(LeaseRequest request, Lease[] held) => DbcPropertyTest.Check(Make, r => r.Blocking(request, held));

	[Property]
	public Property Covers_keeps_the_contracts(LeasePrefix prefix, RawPath path) =>
		DbcPropertyTest.Check(Make, r => r.Covers(PathNames.Prefix(prefix.Value), path.Value));

	[Property]
	public Property Any_calls_keep_the_contracts() =>
		DbcPropertyTest.CheckCalls(Make, new CallOptions { ArbMap = ArbMap.Default.Merge<PathStrings>().Merge<Generators>() });
}

/// <summary>Properties of content-defined chunking (<see cref="IChunker"/>, contracts CH-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 150)]
public sealed class ChunkerProperties
{
	[Property]
	public Property Cut_keeps_the_contracts(ChunkSetup setup) =>
		DbcPropertyTest.Check(() => Dbc.Make<IChunker>(new Chunker(setup.Parameters)), c => c.Cut(setup.Data));

	[Property]
	public Property Split_keeps_the_contracts(ChunkSetup setup) =>
		DbcPropertyTest.Check(() => Dbc.Make<IChunker>(new Chunker(setup.Parameters)), c => c.Split(setup.Data).ToList());

	[Property(MaxTest = 3)]
	public Property Split_with_the_default_parameters_keeps_the_contracts(int seed) =>
		DbcPropertyTest.Check(() => Dbc.Make<IChunker>(new Chunker()), c =>
		{
			// 9 MiB of pseudo-random bytes: several chunks between the 256 KiB minimum and the 4 MiB maximum.
			var data = new byte[9 * 1024 * 1024];
			new Random(seed).NextBytes(data);
			return c.Split(data).ToList();
		});
}
