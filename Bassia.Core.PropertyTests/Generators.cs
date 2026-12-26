namespace Bassia.Core.PropertyTests;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Text;
using Bassia.Core.Version;
using Bassia.Core.Workspaces;

/// <summary>A path as a user or caller may write it: valid or not, with either separator and stray slashes.</summary>
public sealed record RawPath(string Value)
{
	public override string ToString() => $"\"{Value.Replace("\0", "\\0", StringComparison.Ordinal)}\"";
}

/// <summary>A text whose lines often are, or almost are, conflict markers.</summary>
public sealed record MarkedText(string Value)
{
	public override string ToString() => "\"" + Value.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + "\"";
}

/// <summary>A path whose names are often ones the ignore rules or the marker rule look at.</summary>
public sealed record RecordedPath(string Value)
{
	public override string ToString() => $"\"{Value}\"";
}

/// <summary>A new name and the names of its folder, with twins, reserved names and names around the length limit.</summary>
public sealed record FolderNames(string Name, string[] Names);

/// <summary>The path of a file or folder below the root.</summary>
public sealed record LinePath(string Value)
{
	public override string ToString() => Value;
}

/// <summary>A lease prefix: from a small pool, so prefixes nest, repeat and overlap often.</summary>
public sealed record LeasePrefix(string Value)
{
	public override string ToString() => $"\"{Value}\"";
}

/// <summary>Chunker parameters and data to chunk.</summary>
public sealed record ChunkSetup(ChunkParameters Parameters, byte[] Data)
{
	public override string ToString() => $"({Parameters.Min}, {Parameters.Average}, {Parameters.Max}) over {Data.Length} bytes";
}

/// <summary>
/// The generators of the property tests, registered with <c>[Property(Arbitrary = [typeof(Generators)])]</c>. Pools are
/// small on purpose: calls then hit names, prefixes, heads and objects that already exist.
/// </summary>
public sealed class Generators
{
	internal static readonly string[] Names = ["a", "b", "src", "x.y", "Billing"];

	internal static readonly string[] Owners = ["w1", "w2", "w3"];

	internal static readonly string[] PrefixPool = ["", "src", "src/", "src/a", "src/a/", "src/a/b", "src/b", "docs", "/src/a", "src\\a\\b", "a"];

	private static Gen<string> Name() =>
		// Mostly valid names; the invalid ones exercise the preconditions (PN-3) and their rejection.
		Gen.Frequency((14, Gen.Elements(Names)), (1, Gen.Elements("", ".", "..", "a\0b")));

	internal static Gen<string> PathText() =>
		from count in Gen.Choose(0, 4)
		from names in Gen.ArrayOf(Name(), count)
		from separators in Gen.ArrayOf(Gen.Frequency((6, Gen.Constant("/")), (1, Gen.Constant("\\")), (1, Gen.Constant("//"))), count)
		from leading in Gen.Frequency((5, Gen.Constant("")), (1, Gen.Constant("/")))
		from trailing in Gen.Frequency((4, Gen.Constant("")), (1, Gen.Constant("/")))
		select leading + string.Concat(names.Select((name, index) => index == 0 ? name : separators[index] + name)) + trailing;

	public static Arbitrary<RawPath> RawPath() => Arb.From(PathText().Select(text => new RawPath(text)));

	public static Arbitrary<RecordedPath> RecordedPath() =>
		Arb.From(
			from count in Gen.Choose(0, 4)
			from names in Gen.ArrayOf(Gen.Elements(".git", ".bassia", ".bassia-workspace", "bin", "src", "a", "b", "x.log", "config", ".gitignore"), count)
			select new RecordedPath(string.Join('/', names)));

	public static Arbitrary<FolderNames> FolderNames()
	{
		var name = Gen.Elements("web", "WEB", "Web", "api", ".git", ".GIT", ".git.", ".Git ", "GIT~1", "git~2", ".gitignore", "\u00e9t\u00e9", "\u00c9T\u00c9", new string('a', 255), new string('a', 256), new string('\u00e9', 128), new string('\u00e9', 127));
		return Arb.From(
			from one in name
			from others in Gen.ArrayOf(name)
			select new FolderNames(one, others));
	}

	/// <summary>Names that the rules of <see cref="OpenLine"/> match often, <c>.bassia.toml</c> among them.</summary>
	public static Arbitrary<LinePath> LinePath() =>
		Arb.From(
			from count in Gen.Choose(1, 3)
			from names in Gen.ArrayOf(Gen.Elements("api", "web", "libs", "a.cs", "b.proto", ".bassia.toml"), count)
			select new LinePath(string.Join('/', names)));

	/// <summary>Lines over folders, globs, exclusions and read-only parts; they may overlap, which the rule must bear.</summary>
	public static Arbitrary<OpenLine> OpenLine() =>
		Arb.From(
			from name in Gen.Elements("team", "protos", "x")
			from rules in Gen.NonEmptyListOf(Gen.Elements("api/", "api", "web/libs/", "libs/*.cs", "**/*.proto", "**", "!api/web/", "~libs/", "~*", ".bassia.toml"))
			select new OpenLine(name, new ContextSpec(rules)));

	private static readonly string[] MarkerLines =
	[
		"<<<<<<< mainline", "||||||| base", ">>>>>>> workspace", "=======", "<<<<<<<", "<<<<<<<x", "<<<<<<<< eight", "<<<<<< six", " <<<<<<< indented",
		"a <<<<<<< inside", "|||||||\tbase", ">>>>>>> ", "", "code();", "Heading"
	];

	/// <summary>Lines from the pool joined with either line ending, with or without one at the end.</summary>
	public static Arbitrary<MarkedText> MarkedText() => Arb.From(Marked());

	/// <summary>A side of a conflict, some without a text.</summary>
	public static Arbitrary<ConflictSide> ConflictSide() =>
		Arb.From(
			from label in Gen.Elements("mainline", "workspace 'fix'", "x")
			from text in Gen.Frequency((1, Gen.Constant<string?>(null)), (4, Marked().Select(marked => (string?)marked.Value)))
			select new ConflictSide(label, text));

	private static Gen<MarkedText> Marked() =>
		from lines in Gen.ListOf(Gen.Elements(MarkerLines))
		from ending in Gen.Elements("\n", "\r\n")
		from last in Gen.Elements("", ending)
		select new MarkedText(string.Join(ending, lines) + last);

	public static Arbitrary<LeasePrefix> LeasePrefix() => Arb.From(Gen.Elements(PrefixPool).Select(text => new LeasePrefix(text)));

	public static Arbitrary<LeaseRequest> LeaseRequest() =>
		Arb.From(
			from prefix in Gen.Elements(PrefixPool)
			from mode in Gen.Elements(LeaseMode.Exclusive, LeaseMode.Intent)
			from owner in Gen.Elements(Owners)
			select new LeaseRequest(prefix, mode, owner, TimeSpan.FromMinutes(5)));

	public static Arbitrary<Lease> Lease() =>
		Arb.From(
			from prefix in Gen.Elements(PrefixPool).Select(PathNames.Prefix)
			from mode in Gen.Elements(LeaseMode.Exclusive, LeaseMode.Intent)
			from owner in Gen.Elements(Owners)
			from token in Gen.Choose(1, 50)
			select new Lease($"lease-{token}", prefix, mode, owner, null, token, Clock.Start, Clock.Start.AddMinutes(5)));

	public static Arbitrary<ChunkSetup> ChunkSetup() =>
		Arb.From(
			from min in Gen.Elements(64, 100, 128)
			from average in Gen.Elements(128, 256, 512).Where(average => average > min)
			from max in Gen.Elements(average + 1, average * 2, average * 4)
			from length in Gen.Frequency((1, Gen.Choose(0, min)), (4, Gen.Choose(min + 1, max * 4)))
			from data in Gen.Frequency(
				(4, Gen.ArrayOf(Gen.Choose(0, 255).Select(b => (byte)b), length)),
				(1, Gen.Constant(new byte[length])),
				(1, Gen.Choose(1, 7).Select(period => Enumerable.Range(0, length).Select(index => (byte)(index % period)).ToArray())))
			select new ChunkSetup(new ChunkParameters(min, average, max), data),
			setup => setup.Data.Length > 1 ? [setup with { Data = setup.Data[..(setup.Data.Length / 2)] }] : []);
}

/// <summary>Strings for <see cref="DbcPropertyTest.CheckCalls{T}"/> over the path and lease rules: paths, prefixes and owners.</summary>
public sealed class PathStrings
{
	public static Arbitrary<string> String() =>
		Arb.From(Gen.Frequency((6, Generators.PathText()), (2, Gen.Elements(Generators.PrefixPool)), (1, Gen.Elements(Generators.Owners))));
}

/// <summary>A clock the tests move by hand, so lease expiry is deterministic.</summary>
public sealed class Clock
{
	public static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

	public DateTimeOffset Now { get; set; } = Start;
}
