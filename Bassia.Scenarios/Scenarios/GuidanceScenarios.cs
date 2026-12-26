namespace Bassia.Scenarios.Scenarios;

using Bassia.Scenarios.Harness;
using Xunit.Abstractions;

/// <summary>
/// Scenario: something is mistyped, missing or in the way, and bassia says what, and what to do next, without having
/// done half of it: suggestions, refused releases, conflicts left in a file, two clients editing one workspace, agents
/// that are not installed, closed workspaces, the next step of a refused landing.
/// </summary>
[Trait("Scenario", "Guidance")]
public sealed class GuidanceScenarios(ITestOutputHelper output) : ScenarioTest(output)
{
	[ScenarioFact]
	public async Task MistypedCommands_AreAnsweredWithASuggestion_AndVersionIsUnderstood()
	{
		var alice = await CloneAsync();
		var typo = await alice.RunAsync("wrkspace", "list");
		Assert.Equal(2, typo.ExitCode);
		Assert.Contains("Did you mean 'bassia workspace'", typo.Stderr + typo.Stdout);
		var bare = await alice.RunAsync("land", "x");
		Assert.Equal(2, bare.ExitCode);
		Assert.Contains("bassia workspace land", bare.Stderr + bare.Stdout);
		Assert.Equal((await alice.OkAsync("version")).Str("version"), (await alice.OkAsync("--version")).Str("version"));
	}

	[ScenarioFact]
	public async Task RemovingAFolderWithLaterEdits_IsRefused_UnlessForced()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("done", "done", new Dictionary<string, string?> { ["a.txt"] = "1\n" });
		alice.Write("done", "a.txt", "written after the landing\n");
		alice.Write("done", "b.txt", "new\n");
		var refused = await alice.FailAsync("workspace", "close", "done", "-remove");
		Assert.Contains("a.txt, b.txt", refused.Str("error"));
		Assert.Equal("written after the landing\n", alice.Read("done", "a.txt"));
		await alice.OkAsync("workspace", "close", "done", "-remove", "-force");
		Assert.False(Directory.Exists(alice.WorkspacePath("done")));
	}

	[ScenarioFact]
	public async Task AnEditToAReadOnlyPath_BlocksUntilItIsReverted()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["api/a.txt"] = "a\n", ["web/w.txt"] = "w\n" });
		await alice.OkAsync("workspace", "create", "work", "-context", "api/,~web/");
		alice.Write("work", "api/a.txt", "a2\n");
		alice.Write("work", "web/w.txt", "w2\n");
		alice.Write("work", "web/new.txt", "n\n");
		Assert.Contains("bassia workspace revert -path web/new.txt,web/w.txt", (await alice.FailAsync("workspace", "snapshot", "work")).Str("error"));
		await alice.OkAsync("workspace", "revert", "work", "-path", "web");
		Assert.Equal("w\n", alice.Read("work", "web/w.txt"));
		Assert.False(File.Exists(alice.PathIn("work", "web/new.txt")));
		Assert.Equal("a2\n", alice.Read("work", "api/a.txt"));
		Assert.Equal("landed", (await alice.OkAsync("workspace", "land", "work")).Str("outcome"));
		Assert.Equal("a2\n", await alice.CatAsync("api/a.txt"));
	}

	[ScenarioFact]
	public async Task Revert_BringsBackDeletedFolders_AndWhatOtherThingsReplaced()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["api/lib/l.txt"] = "l\n", ["web/w.txt"] = "w\n", ["f.txt"] = "f\n" });
		await alice.OkAsync("workspace", "create", "work");
		Directory.Delete(alice.PathIn("work", "api/lib"), true);
		Directory.Delete(alice.PathIn("work", "web"), true);
		File.WriteAllText(alice.PathIn("work", "web"), "a file now");
		File.Delete(alice.PathIn("work", "f.txt"));
		alice.Write("work", "f.txt/inner.txt", "a folder now");
		alice.Write("work", "new/deep/n.txt", "n");
		await alice.OkAsync("workspace", "revert", "work", "-all");
		Assert.Equal(("l\n", "w\n", "f\n"), (alice.Read("work", "api/lib/l.txt"), alice.Read("work", "web/w.txt"), alice.Read("work", "f.txt")));
		Assert.False(Directory.Exists(alice.PathIn("work", "new")));
		Assert.Contains("root", (await alice.FailAsync("workspace", "revert", "work", "-path", "nope.txt")).Str("error"));
	}

	[ScenarioFact]
	public async Task AFolderLeftForAnotherClient_IsNotOverwritten_WhileItHoldsEdits()
	{
		var alice = await CloneAsync("one", "alice");
		var other = await CloneAsync("two", "alice");
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["m.txt"] = "m\n" });
		await alice.OkAsync("workspace", "create", "work");
		await other.OkAsync("workspace", "checkout", "work");
		other.Write("work", "m.txt", "from two\n");
		await other.OkAsync("workspace", "snapshot", "work");

		alice.Write("work", "m.txt", "typed in the old folder\n");
		Assert.Contains("m.txt", (await alice.FailAsync("agent", "start", "-workspace", "work", "-run", "echo x> x.txt")).Str("error"));
		Assert.Contains("m.txt", (await alice.FailAsync("workspace", "checkout", "work")).Str("error"));
		Assert.Equal("typed in the old folder\n", alice.Read("work", "m.txt"));

		alice.Write("work", "m.txt", "m\n");
		await alice.OkAsync("workspace", "checkout", "work");
		Assert.Equal("from two\n", alice.Read("work", "m.txt"));

		// The move is not what undo takes back: the edit made in the other client is.
		await alice.OkAsync("workspace", "undo", "work");
		Assert.Equal("m\n", alice.Read("work", "m.txt"));
	}

	[ScenarioFact]
	public async Task MovingAWorkspaceWithinAClient_RecordsTheOldFolder_WhichIsNoWorkspaceAfterwards()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("workspace", "create", "work");
		alice.Write("work", "typed.txt", "typed\n");
		var moved = Path.Combine(alice.Root, "workspaces", "work-b");
		await alice.OkAsync("workspace", "checkout", "work", "-path", moved);
		Assert.Equal("typed\n", File.ReadAllText(Path.Combine(moved, "typed.txt")));
		var old = await alice.RunInAsync(alice.WorkspacePath("work"), "workspace", "status");
		Assert.NotEqual(0, old.ExitCode);
		Assert.Contains("Name the workspace", old.Stdout + old.Stderr);
	}

	[ScenarioFact]
	public async Task HowAWorkspaceEnded_StaysWhatItWas_AndUndoNamesWhatItUndid()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("workspace", "create", "spike");
		alice.Write("spike", "a.txt", "a\n");
		Assert.Contains("snapshot", (await alice.OkAsync("workspace", "undo", "spike")).Str("message"));
		await alice.OkAsync("workspace", "close", "spike", "-abandon");
		Assert.Contains("abandoned", (await alice.OkAsync("workspace", "close", "spike", "-remove", "-force")).Str("message"));
	}

	[ScenarioFact]
	public async Task ACommandInAFolderTheWorkspaceLeft_IsRefused_AndTouchesNothing()
	{
		var alice = await CloneAsync("one", "alice");
		var other = await CloneAsync("two", "alice");
		await alice.OkAsync("workspace", "create", "work");
		await other.OkAsync("workspace", "checkout", "work");
		var next = Path.Combine(alice.Root, "workspaces", "work-new");
		await alice.OkAsync("workspace", "checkout", "work", "-path", next);
		File.WriteAllText(Path.Combine(next, "precious.txt"), "p");
		foreach (var command in (string[][])[["workspace", "revert", "-all"], ["workspace", "land"], ["workspace", "status"]])
		{
			var refused = await alice.RunInAsync(alice.WorkspacePath("work"), command);
			Assert.NotEqual(0, refused.ExitCode);
			Assert.Contains("work-new", refused.Stdout + refused.Stderr);
		}

		Assert.True(File.Exists(Path.Combine(next, "precious.txt")));
		await alice.OkInAsync(next, "workspace", "status");
	}

	[ScenarioFact]
	public async Task CheckingOutIntoTheFolderItIsIn_ChangesNothing_HoweverThePathIsSpelled()
	{
		var alice = await CloneAsync();
		var folder = alice.WorkspacePath("work") + Path.DirectorySeparatorChar;
		await alice.OkAsync("workspace", "create", "work", "-path", folder);
		await alice.OkAsync("workspace", "checkout", "work");
		await alice.OkAsync("workspace", "checkout", "work", "-path", folder);
		if (!OperatingSystem.IsWindows())
		{
			var link = Path.Combine(Folder, "link");
			Directory.CreateSymbolicLink(link, alice.WorkspacePath("work"));
			await alice.OkAsync("workspace", "checkout", "work", "-path", link);
		}

		alice.Write("work", "a.txt", "a\n");
		await alice.OkAsync("workspace", "checkout", "work");
		Assert.Equal("a\n", alice.Read("work", "a.txt"));
		Assert.Equal("landed", (await alice.OkAsync("workspace", "land", "work")).Str("outcome"));
	}

	[ScenarioFact]
	public async Task UndoAfterARun_LeavesTheEditMadeBeforeIt()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("workspace", "create", "work");
		alice.Write("work", "mine.txt", "m\n");
		await alice.OkAsync("agent", "start", "-workspace", "work", "-run", "echo r> run.txt");
		await alice.OkAsync("workspace", "undo", "work");
		Assert.False(File.Exists(alice.PathIn("work", "run.txt")));
		Assert.True(File.Exists(alice.PathIn("work", "mine.txt")));
		await alice.OkAsync("agent", "start", "-workspace", "work", "-run", "cd .");
		await alice.OkAsync("workspace", "undo", "work");
	}

	[ScenarioFact]
	public async Task Undo_PassesOverARefusedLanding_ToTheEdit()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["a.txt"] = "0\n" });
		await alice.OkAsync("workspace", "create", "first");
		await alice.OkAsync("workspace", "create", "second");
		alice.Write("first", "a.txt", "1\n");
		alice.Write("second", "a.txt", "2\n");
		await alice.OkAsync("workspace", "land", "first");
		await alice.FailAsync("workspace", "land", "second");
		await alice.OkAsync("workspace", "undo", "second");
		Assert.Equal("0\n", alice.Read("second", "a.txt"));
	}

	[ScenarioFact(Needs.Unix)]
	public async Task ARunThatMakesTwins_FailsWithTheReason_InItsRecord()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["duo/a.txt"] = "a\n" });
		await alice.RunAsync("agent", "start", "-name", "twins", "-run", "mkdir DUO && echo z> DUO/z.txt");
		var run = Assert.Single((await alice.OkAsync("agent", "list")).Tables("run"));
		Assert.Equal("failed", run.Str("status"));
		Assert.Contains("only by case", (await alice.RunAsync("agent", "logs", run.Str("run_id"))).Stdout);
	}

	[ScenarioFact]
	public async Task HelpForAnyCommand_IsHelp()
	{
		var alice = await CloneAsync();
		foreach (var topic in (string[][])[["init"], ["status"], ["workspace"], ["agent"], ["workspace", "land"]])
		{
			var help = await alice.RunAsync(["help", .. topic]);
			Assert.Equal(0, help.ExitCode);
			Assert.Contains("bassia " + string.Join(' ', topic), help.Stdout);
		}
	}

	[ScenarioFact]
	public async Task ReleasingALease_ThatIsGoneOrNotYours_SaysSo()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("workspace", "create", "work");
		var lease = await alice.OkAsync("lease", "acquire", "src", "-workspace", "work");
		var token = lease.Long("token").ToString();
		Assert.Contains("no live lease", (await alice.FailAsync("lease", "release", "-id", "nope", "-token", "1")).Str("error"));
		Assert.Contains("fencing token", (await alice.FailAsync("lease", "release", "-id", lease.Str("id"), "-token", "999999")).Str("error"));
		await alice.OkAsync("lease", "release", "-id", lease.Str("id"), "-token", token);
		await alice.FailAsync("lease", "release", "-id", lease.Str("id"), "-token", token);
	}

	[ScenarioFact]
	public async Task AConflictWithItsMarkersLeft_DoesNotLand_UntilTheyAreRemoved()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?>
		{
			[".bassia.toml"] = "[conflicts]\ndefault = \"conflict\"\n",
			["a.txt"] = "one\n"
		});
		await alice.OkAsync("workspace", "create", "first");
		await alice.OkAsync("workspace", "create", "second");
		alice.Write("first", "a.txt", "first\n");
		alice.Write("second", "a.txt", "second\n");
		await alice.OkAsync("workspace", "land", "first");
		await alice.OkAsync("workspace", "sync", "second");
		Assert.Contains("<<<<<<< ", alice.Read("second", "a.txt"));

		// Half resolved: a line added, the markers still there.
		alice.Write("second", "a.txt", alice.Read("second", "a.txt") + "more\n");
		var refused = await alice.FailAsync("workspace", "land", "second");
		Assert.Contains("second", refused.Str("next"));
		Assert.Equal("first\n", await alice.CatAsync("a.txt"));

		alice.Write("second", "a.txt", "both\n");
		Assert.Equal("landed", (await alice.OkAsync("workspace", "land", "second")).Str("outcome"));
		Assert.Equal("both\n", await alice.CatAsync("a.txt"));
	}

	[ScenarioFact]
	public async Task AFolderWhoseWorkspaceAnotherClientTookOver_Says_ThatItIsNoLongerRecorded()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["a.txt"] = "one\n" });
		await alice.OkAsync("workspace", "create", "shared");

		// A workspace has one folder: a second client checks it out, and the first goes on editing its own.
		var bob = await CloneAsync("bob");
		var folder = Path.Combine(bob.Root, "workspaces", "shared");
		await bob.OkAsync("workspace", "checkout", "shared", "-path", folder);
		bob.Write("shared", "a.txt", "from bob\n");
		await bob.OkAsync("workspace", "snapshot", "shared");
		alice.Write("shared", "a.txt", "from alice\n");
		var status = await alice.OkAsync("workspace", "status", "shared");
		Assert.Contains(status.Strings("warnings"), warning => warning.Contains("not recorded") && warning.Contains(folder));
		Assert.Equal("from bob\n", bob.Read("shared", "a.txt"));
	}

	[ScenarioFact]
	public async Task AnAgentThatIsNotInstalled_IsNamed_BeforeAWorkspaceIsMade()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("config", "set", "agent.command", "no-such-agent-7f3a -p");
		Assert.Contains("no-such-agent-7f3a", (await alice.FailAsync("agent", "start", "-prompt", "do it")).Str("error"));
		Assert.Empty((await alice.OkAsync("workspace", "list")).Tables("workspace"));
	}

	[ScenarioFact]
	public async Task ALandedWorkspace_SaysThatItsFolderIsNoLongerRecorded_AndUndoingAnUndoIsARedo()
	{
		var alice = await CloneAsync();
		await alice.OkAsync("workspace", "create", "done");
		alice.Write("done", "a.txt", "one\n");
		await alice.OkAsync("workspace", "snapshot", "done");
		Assert.StartsWith("Undid", (await alice.OkAsync("workspace", "undo", "done")).Str("message"));
		Assert.StartsWith("Redid", (await alice.OkAsync("workspace", "undo", "done")).Str("message"));
		Assert.Contains("bassia workspace create", (await alice.OkAsync("workspace", "land", "done")).Str("message"));
		alice.Write("done", "a.txt", "lost?\n");
		Assert.Contains("nothing was snapshotted", (await alice.FailAsync("workspace", "snapshot", "done")).Str("error"));
	}

	[ScenarioFact]
	public async Task ARewrittenFile_IsShownWhole()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["a.txt"] = "one\ntwo\nthree\n" });
		await alice.OkAsync("workspace", "create", "rewrite");
		alice.Write("rewrite", "a.txt", "alpha\nbeta\ngamma\n");
		var diff = await alice.RunAsync("workspace", "diff", "rewrite", "-patch");
		Assert.Equal(0, diff.ExitCode);
		Assert.Contains("rewritten", diff.Stdout);
		Assert.Contains("-two", diff.Stdout);
		Assert.Contains("+beta", diff.Stdout);
	}

	[ScenarioFact]
	public async Task AnExportedRepository_HasItsFilesCheckedOut()
	{
		var alice = await CloneAsync();
		await alice.LandFilesAsync("seed", "seed", new Dictionary<string, string?> { ["a.txt"] = "one\n" });
		var target = Path.Combine(Folder, "mirror");
		await alice.OkAsync("export", "-git", target);

		// Line endings follow the user's git (core.autocrlf, on by default on Windows): git itself must see nothing changed.
		Assert.Equal("one\n", File.ReadAllText(Path.Combine(target, "a.txt")).ReplaceLineEndings("\n"));
		Assert.Equal("", (await new GitRepo(target).GitAsync("status", "--porcelain")).Trim());
	}
}
