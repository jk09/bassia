namespace Bassia.Core.PropertyTests;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Text;
using Bassia.Core.Version;
using Bassia.Core.Workspaces;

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

/// <summary>Properties of which paths a workspace records (<see cref="IRecordedPaths"/>, contracts RP-*), under the default and further ignore rules.</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class RecordedPathsProperties
{
	private static readonly RepoPolicy More = RepoPolicy.Parse("[ignore]\npaths = [\"a/\", \"*.log\", \"src/b\"]\n");

	private static IRecordedPaths Make(bool more) => Dbc.Make<IRecordedPaths>(new RecordedPaths(more ? More : RepoPolicy.Default));

	[Property]
	public Property IsRecorded_keeps_the_contracts(RecordedPath path, bool more) => DbcPropertyTest.Check(() => Make(more), r => r.IsRecorded(path.Value));

	[Property]
	public Property IsRecordedInto_keeps_the_contracts(RecordedPath folder, bool more) => DbcPropertyTest.Check(() => Make(more), r => r.IsRecordedInto(folder.Value));

	[Property]
	public Property Any_paths_keep_the_contracts(RawPath path, bool more) => DbcPropertyTest.Check(() => Make(more), r => (r.IsRecorded(path.Value), r.IsRecordedInto(path.Value)));
}

/// <summary>Properties of the names a folder may get (<see cref="ITreeNames"/>, contracts TN-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class TreeNamesProperties
{
	[Property]
	public Property Problem_keeps_the_contracts(FolderNames folder) =>
		DbcPropertyTest.Check(() => Dbc.Make<ITreeNames>(new TreeNameRules()), t => t.Problem(folder.Name, folder.Names));
}

/// <summary>Properties of which paths open lines own (<see cref="ILineOwnership"/>, contracts LO-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class LineOwnershipProperties
{
	private static ILineOwnership Make() => Dbc.Make<ILineOwnership>(new LineOwnershipRules());

	[Property]
	public Property Owned_keeps_the_contracts(OpenLine[] lines, LinePath[] paths) =>
		DbcPropertyTest.Check(Make, o => o.Owned(lines, paths.Select(path => path.Value).ToList()));

	/// <summary>The rule an import relies on: every file below a folder that a line owns whole is that line's.</summary>
	[Property]
	public bool Every_file_under_a_lines_folder_is_owned(LinePath folder, LinePath[] files)
	{
		var line = new OpenLine("team", new ContextSpec([folder.Value + "/", "~*"]));
		var paths = files.Select(file => PathNames.Join(folder.Value, file.Value)).ToList();
		return Make().Owned([line], paths).SequenceEqual(paths.Select(path => new OwnedPath(path, line)));
	}
}

/// <summary>Properties of the conflict markers (<see cref="IConflictMarkers"/>, contracts CM-*).</summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class ConflictMarkersProperties
{
	private static IConflictMarkers Make() => Dbc.Make<IConflictMarkers>(new ConflictMarkerRules());

	[Property]
	public Property HasMarkers_keeps_the_contracts(MarkedText text) => DbcPropertyTest.Check(Make, m => m.HasMarkers(text.Value));

	[Property]
	public Property Materialize_keeps_the_contracts(MarkedText? baseText, ConflictSide first, ConflictSide second, ConflictSide[] more) =>
		DbcPropertyTest.Check(Make, m => m.Materialize(baseText?.Value, [first, second, .. more]));

	/// <summary>Resolving means removing the marker lines: what is left is recognized as resolved when no side had markers of its own.</summary>
	[Property]
	public bool Removing_the_marker_lines_resolves_a_conflict(NonNull<string> ours, NonNull<string> theirs)
	{
		var (a, b) = (ours.Get.Replace('<', '('), theirs.Get.Replace('<', '('));
		(a, b) = (a.Replace('>', ')').Replace('|', '/'), b.Replace('>', ')').Replace('|', '/'));
		var written = ConflictMarkers.Materialize(null, [new ConflictSide("mainline", a), new ConflictSide("mine", b)]);
		var kept = written.Split('\n').Where(line => !(line.StartsWith("<<<<<<< ") || line.StartsWith("||||||| ") || line.StartsWith(">>>>>>> ") || line == "======="));
		return ConflictMarkers.HasMarkers(written) && !ConflictMarkers.HasMarkers(string.Join('\n', kept));
	}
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
