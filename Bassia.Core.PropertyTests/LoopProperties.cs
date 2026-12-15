namespace Bassia.Core.PropertyTests;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using System.Text;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Text;
using Bassia.Core.Version;

/// <summary>
/// Properties of the loop contracts (<c>LP-*</c>, <see cref="ContractChecks.Loop"/>): the property tests turn
/// <see cref="ContractChecks.Sequential"/> on, so every loop below checks its invariants and variant on each iteration,
/// and a loop contract failure is a <see cref="ContractViolationException"/> that fails the property.
/// </summary>
[Properties(Arbitrary = [typeof(Generators)], MaxTest = 300)]
public sealed class LoopProperties
{
	[Fact]
	public void Loop_contracts_are_checked_in_the_property_tests()
	{
		var i = 0;
		var loop = ContractChecks.Loop().Variant(() => 5).Start();
		i++;

		var exception = Assert.Throws<ContractViolationException>(loop.Step);
		Assert.Equal(ContractFailureKind.Invariant, exception.Kind);
		Assert.StartsWith("loop variant", exception.ContractText, StringComparison.Ordinal);
		Assert.Equal(1, i);
	}

	/// <summary>LP-1, LP-2 over the chunker's split loop; the chunks also tile the buffer (CH-4).</summary>
	[Property]
	public Property Split_keeps_its_loop_contract(ChunkSetup setup)
	{
		var chunks = new Chunker(setup.Parameters).Split(setup.Data).ToList();
		return (chunks.Sum(chunk => chunk.Length) == setup.Data.Length).ToProperty();
	}

	/// <summary>LP-3, LP-4 over the ancestors loop, on any path.</summary>
	[Property]
	public Property Ancestors_keep_their_loop_contract(RawPath path) =>
		(new PathNameRules().Ancestors(path.Value).First() == "").ToProperty();

	/// <summary>
	/// LP-5 to LP-8 over the common prefix and suffix loops of the line diff. Lines come from a pool of three, so the
	/// texts share prefixes, suffixes and middles often. The matches are an increasing list of equal line pairs.
	/// </summary>
	[Property]
	public Property Matches_keep_their_loop_contracts(byte[] oldPicks, byte[] newPicks)
	{
		string[] pool = ["a", "b", "c"];
		var a = oldPicks.Select(pick => pool[pick % pool.Length]).ToList();
		var b = newPicks.Select(pick => pool[pick % pool.Length]).ToList();

		var matches = LineDiff.Matches(a, b);

		var equal = matches.All(match => a[match.Old] == b[match.New]);
		var increasing = matches.Zip(matches.Skip(1)).All(pair => pair.Second.Old > pair.First.Old && pair.Second.New > pair.First.New);
		return (equal && increasing).ToProperty().Label($"matches {string.Join(' ', matches)}");
	}

	/// <summary>LP-12 to LP-15 over the binary search of <see cref="Tree.Find"/>: names from a pool of 20, so probes hit and miss.</summary>
	[Property]
	public Property Find_keeps_its_loop_contract(byte[] picks, byte probe)
	{
		var tree = Tree.Of(picks.Select(pick => $"n{pick % 20:00}").Distinct().Select(name => new TreeEntry(name, EntryKind.File, Id(name), 1)));
		var name = $"n{probe % 22:00}";
		return (tree.Find(name) == tree.Entries.FirstOrDefault(entry => entry.Name == name)).ToProperty();
	}

	/// <summary>LP-16, LP-17 over the duplicate check of <see cref="Tree.Of"/>: a pool of 8 names makes duplicates common.</summary>
	[Property]
	public Property Of_keeps_its_loop_contract(byte[] picks)
	{
		var names = picks.Select(pick => $"n{pick % 8}").ToList();
		var duplicates = names.Count != names.Distinct().Count();
		try
		{
			var tree = Tree.Of(names.Select(name => new TreeEntry(name, EntryKind.File, Id(name), 1)));
			return (!duplicates && tree.Entries.Select(entry => entry.Name).SequenceEqual(names.Order(StringComparer.Ordinal))).ToProperty();
		}
		catch (InvalidDataException)
		{
			return duplicates.ToProperty();
		}
	}

	/// <summary>
	/// LP-18 to LP-20 over the merge walk of the tree diff: two flat trees over a pool of 10 names, each with one of
	/// three contents. The changed paths are exactly the names whose content differs (added, deleted or modified).
	/// </summary>
	[Property]
	public Property Diff_keeps_its_loop_contract(byte[] oldPicks, byte[] newPicks)
	{
		var objects = new ObjectAccess(new MemoryObjectStore());
		var before = Files(oldPicks);
		var after = Files(newPicks);
		var oldTree = Write(objects, before);
		var newTree = Write(objects, after);

		var changes = new Trees(objects).DiffAsync(oldTree, newTree, "", null).GetAwaiter().GetResult();

		var expected = before.Keys.Union(after.Keys)
			.Where(name => !before.TryGetValue(name, out var o) || !after.TryGetValue(name, out var n) || o != n)
			.Order(StringComparer.Ordinal);
		return changes.Select(change => change.Path).SequenceEqual(expected).ToProperty();
	}

	/// <summary>
	/// LP-21 to LP-24 over the walks back along mainline: a mainline of up to 15 landings written the way a landing
	/// writes them (seq = parent's seq + 1). Mainline at any seq is that landing, and a fresh path index catches up to
	/// the head.
	/// </summary>
	[Property(MaxTest = 50)]
	public Property Mainline_walks_keep_their_loop_contracts(byte landings, byte at)
	{
		var repo = new Repository(new MemoryObjectStore(), new MemoryViewStore(), new MemoryPathIndex(), new MemoryLeaseStore());
		var main = repo.InitializeAsync("test").GetAwaiter().GetResult();
		var count = landings % 16;
		for (var landing = 1; landing <= count; landing++)
		{
			main = Land(repo, main, landing);
		}

		var seq = count == 0 ? 0 : at % (count + 1);
		var state = repo.MainAtSeqAsync(seq).GetAwaiter().GetResult();
		repo.EnsureIndexedAsync(main).GetAwaiter().GetResult();
		var indexed = repo.Paths.IndexedSeqAsync().AsTask().GetAwaiter().GetResult();
		return (state.Seq == seq && indexed == count).ToProperty().Label($"at {state.Seq}, indexed {indexed}");
	}

	private static ObjectId Id(string text) => ObjectId.Of(Encoding.UTF8.GetBytes(text));

	private static Dictionary<string, int> Files(byte[] picks)
	{
		var files = new Dictionary<string, int>();
		foreach (var pick in picks)
		{
			files[$"f{pick % 10}"] = pick / 10 % 3;
		}

		return files;
	}

	private static ObjectId Write(ObjectAccess objects, Dictionary<string, int> files)
	{
		var entries = files.Select(file => TreeEntry.Of(file.Key, objects.WriteContentAsync(Encoding.UTF8.GetBytes($"content {file.Value}")).GetAwaiter().GetResult()));
		return objects.WriteAsync(Tree.Of(entries)).GetAwaiter().GetResult();
	}

	// A landing as Landing.CommitAsync writes it: a commit on the previous one, a view naming it, an operation at seq + 1.
	private static MainState Land(Repository repo, MainState main, int landing)
	{
		var tree = Write(repo.Objects, new Dictionary<string, int> { [$"f{landing % 4}"] = landing % 3 });
		var commit = repo.Objects.WriteAsync(new Commit(tree, [main.CommitId], ChangeId.New(), new Author("test"), $"landing {landing}", repo.Clock())).GetAwaiter().GetResult();
		var view = repo.Objects.WriteAsync(new View(new Dictionary<string, ObjectId> { ["main"] = commit })).GetAwaiter().GetResult();
		var op = repo.Objects.WriteAsync(new Operation([main.Head], view, $"land {landing}", null, "test", null, repo.Clock(), main.Seq + 1)).GetAwaiter().GetResult();
		Assert.True(repo.Views.AdvanceHeadAsync(HeadName.Main, main.Head, op).GetAwaiter().GetResult().Success);
		return repo.GetMainAsync().GetAwaiter().GetResult();
	}
}
