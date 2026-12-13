namespace Bassia.Core.PropertyTests;

using System.Diagnostics.Contracts;
using Bassia.Core.Contracts;
using Bassia.Core.Model;
using Bassia.Core.Text;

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
}
