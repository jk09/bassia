namespace Bassia.Scenarios.Scenarios;

using Bassia.Scenarios.Harness;
using Xunit.Abstractions;

/// <summary>
/// Scenario: mainline is published as a git repository - one git commit per landing, in seq order, with the intent as
/// message and Change-Id / Bassia-Seq trailers - and later exports continue where the last one stopped.
/// </summary>
[Trait("Scenario", "GitExport")]
public sealed class GitExportScenarios(ITestOutputHelper output) : ScenarioTest(output)
{
	[ScenarioFact(Needs.Git)]
	public async Task Export_WritesOneGitCommitPerLanding_WithTrailers_AndMainlinesTree()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("one", "first change", new Dictionary<string, string?> { ["a.txt"] = "a\n", ["dir/b.txt"] = "b\n" });
		await alice.LandFilesAsync("two", "second change", new Dictionary<string, string?> { ["a.txt"] = "a2\n", ["dir/b.txt"] = null });
		var changeId = (await alice.OkAsync("mainline", "show", "-seq", "2")).Str("change_id");

		var target = Path.Combine(Folder, "export");
		var exported = await alice.OkAsync("export", "-git", target);
		Assert.Equal(2L, exported.Long("to_seq"));
		var git = new GitRepo(target);

		var subjects = (await git.GitAsync("log", "--reverse", "--format=%s", "main")).Split('\n');
		Assert.Equal(["first change", "second change"], subjects[^2..]);
		var head = await git.GitAsync("log", "-1", "--format=%B", "main");
		Assert.Contains($"Change-Id: {changeId}", head);
		Assert.Contains("Bassia-Seq: 2", head);
		Assert.Equal(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["a.txt"] = GitBlobs.BlobId("a2\n"u8.ToArray()) }, await GitBlobs.OfCommitAsync(git, "main"));
	}

	[ScenarioFact(Needs.Git)]
	public async Task ASecondExport_ContinuesFromTheLastExportedSeq()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("one", "one", new Dictionary<string, string?> { ["a.txt"] = "1\n" });
		var target = Path.Combine(Folder, "export");
		await alice.OkAsync("export", "-git", target);
		var git = new GitRepo(target);
		var before = int.Parse(await git.GitAsync("rev-list", "--count", "main"));

		await alice.LandFilesAsync("two", "two", new Dictionary<string, string?> { ["a.txt"] = "2\n" });
		await alice.LandFilesAsync("three", "three", new Dictionary<string, string?> { ["b.txt"] = "3\n" });
		var again = await alice.OkAsync("export", "-git", target);
		Assert.Equal(1L, again.Long("from_seq"));
		Assert.Equal(3L, again.Long("to_seq"));
		Assert.Equal(2L, again.Long("commits"));
		Assert.Equal(before + 2, int.Parse(await git.GitAsync("rev-list", "--count", "main")));

		var nothing = await alice.OkAsync("export", "-git", target);
		Assert.Equal(0L, nothing.Long("commits"));
	}

	[ScenarioFact(Needs.Git)]
	public async Task CommitsOnTopOfAnExport_StopTheNextOne_AndStayUntouched()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("one", "one", new Dictionary<string, string?> { ["a.txt"] = "1\n" });
		var target = Path.Combine(Folder, "export");
		await alice.OkAsync("export", "-git", target);
		var git = new GitRepo(target);
		await git.GitAsync("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--allow-empty", "-m", "mine");
		var mine = await git.GitAsync("rev-parse", "main");

		await alice.LandFilesAsync("two", "two", new Dictionary<string, string?> { ["a.txt"] = "2\n" });
		Assert.Contains("did not write after", (await alice.FailAsync("export", "-git", target)).Str("error"));
		Assert.Equal(mine, await git.GitAsync("rev-parse", "main"));

		await git.GitAsync("reset", "--hard", "main~1");
		await git.GitAsync("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--allow-empty", "--amend", "--no-edit", "--reset-author");
		Assert.Contains("did not write", (await alice.FailAsync("export", "-git", target)).Str("error"));
		await git.GitAsync("reset", "--hard", "main@{1}");
		Assert.Equal(1L, (await alice.OkAsync("export", "-git", target)).Long("commits"));
	}

	[ScenarioFact(Needs.Git)]
	public async Task AnExport_ContinuesInAClone_ButNotAnAmendedOne_NorAnotherMonoreposBranch()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("one", "one", new Dictionary<string, string?> { ["a.txt"] = "1\n" });
		var target = Path.Combine(Folder, "export");
		await alice.OkAsync("export", "-git", target);
		var clone = Path.Combine(Folder, "clone");
		await new GitRepo(target).GitAsync("clone", "--quiet", target, clone);
		var git = new GitRepo(clone);
		await alice.LandFilesAsync("two", "two", new Dictionary<string, string?> { ["b.txt"] = "2\n" });
		Assert.Equal(1L, (await alice.OkAsync("export", "-git", clone)).Long("commits"));

		await git.GitAsync("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "--allow-empty", "--amend", "--no-edit");
		Assert.Contains("did not write", (await alice.FailAsync("export", "-git", clone)).Str("error"));
	}

	[ScenarioFact(Needs.Git | Needs.Unix)]
	public async Task ImportingHistoryWithTwins_ImportsNothing_AndSaysWhatDoesWork()
	{
		var alice = await CloneAsync();
		var source = await GitRepo.InitAsync(Path.Combine(Folder, "twins"));
		await source.CommitAsync("plain", new Dictionary<string, string?> { ["A/x.txt"] = "x\n" });
		await source.CommitAsync("twins", new Dictionary<string, string?> { ["a/x.txt"] = "y\n" });
		await source.CommitAsync("plain again", new Dictionary<string, string?> { ["A/x.txt"] = null });

		var before = await alice.MainSeqAsync();
		Assert.Contains("Nothing was imported", (await alice.FailAsync("import", "-git", source.Path, "-history")).Str("error"));
		Assert.Equal(before, await alice.MainSeqAsync());
		await alice.OkAsync("import", "-git", source.Path);

		// Folders that clash are refused before the first of them is imported.
		before = await alice.MainSeqAsync();
		await alice.FailAsync("import", "-git", $"{source.Path},{source.Path}", "-prefix", "fresh,TWINS");
		Assert.Equal(before, await alice.MainSeqAsync());
	}

	[ScenarioFact(Needs.Git)]
	public async Task ImportThenExport_RoundTripsAGitRepository_TreeForTree()
	{
		var alice = await CloneAsync();
		var source = await GitRepo.InitAsync(Path.Combine(Folder, "source"));
		await source.CommitAsync("one", new Dictionary<string, string?> { ["x/1.txt"] = "1\n" });
		await source.CommitAsync("two", new Dictionary<string, string?> { ["x/2.txt"] = "2\n" });
		await source.CommitAsync("three", new Dictionary<string, string?> { ["x/1.txt"] = null, ["y.txt"] = "y\n" });
		await alice.OkAsync("import", "-git", source.Path, "-history", "-prefix", "src");

		var target = Path.Combine(Folder, "export");
		await alice.OkAsync("export", "-git", target);
		var exported = new GitRepo(target);
		var revisions = (await source.GitAsync("rev-list", "--reverse", "HEAD")).Split('\n');
		var exportedRevisions = (await exported.GitAsync("rev-list", "--reverse", "main")).Split('\n')[^revisions.Length..];
		for (var i = 0; i < revisions.Length; i++)
		{
			var expected = (await GitBlobs.OfCommitAsync(source, revisions[i])).ToDictionary(entry => "src/" + entry.Key, entry => entry.Value);
			Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), (await GitBlobs.OfCommitAsync(exported, exportedRevisions[i])).OrderBy(e => e.Key, StringComparer.Ordinal));
		}
	}
}
