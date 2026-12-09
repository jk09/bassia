namespace Bassia.Tests.Core;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Core.Workspaces;

/// <summary>Subtree lines (bassia-f4e993e8): teams land into their own subtree, and the line delivers to mainline in batches.</summary>
public sealed class LineTests
{
	private static readonly Dictionary<string, string?> Monorepo = new()
	{
		["README.md"] = "# acme\n",
		["api/server.cs"] = "class Server {}\n",
		["api/client.cs"] = "class Client {}\n",
		["web/app.js"] = "app();\n",
		["libs/shared/util.cs"] = "util\n"
	};

	private static async Task<TestRepo> SetupAsync(string? policy = null)
	{
		var repo = await TestRepo.CreateAsync();
		var files = new Dictionary<string, string?>(Monorepo);
		if (policy is not null)
		{
			files[RepoPolicy.FileName] = policy;
		}

		await repo.CommitAsync(files);
		return repo;
	}

	private static Task<WorkspaceState> LineAsync(TestRepo repo, string name = "api", string rules = "api/,~*,~libs/") =>
		repo.Landing.Lines.CreateAsync(name, "lead", ContextSpec.Parse([rules]));

	private static async Task<WorkspaceState> MemberAsync(TestRepo repo, WorkspaceState line, string name, IReadOnlyDictionary<string, string?> edits, string? intent = null)
	{
		var state = await repo.Workspaces.CreateAsync(name, "agent-" + name, line.Id, intent ?? name);
		return await repo.EditAsync(state, edits);
	}

	[Fact]
	public async Task LandingsIntoALine_LeaveMainlineAlone_AndADeliveryLandsThemAsOneSeqWithEachAsAParent()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		Assert.True(line.Record.IsLine);
		Assert.Equal(["api/", "~*", "~libs/"], line.Record.Context);
		var mainBefore = await repo.Repo.GetMainAsync();

		var first = await MemberAsync(repo, line, "fix-server", new Dictionary<string, string?> { ["api/server.cs"] = "class Server { int port; }\n" });
		var landed = await repo.LandAsync(first);
		Assert.Equal(LandOutcome.Landed, landed.Outcome);
		Assert.Equal("api", landed.Line);
		Assert.Equal(1, landed.Seq);
		var second = await MemberAsync(repo, line, "fix-client", new Dictionary<string, string?> { ["api/client.cs"] = "class Client { int retries; }\n" });
		Assert.Equal(LandOutcome.WouldLand, (await repo.LandAsync(second, dryRun: true)).Outcome);
		Assert.Equal(2, (await repo.LandAsync(second)).Seq);

		Assert.Equal(mainBefore.Head, (await repo.Repo.GetMainAsync()).Head);
		Assert.Equal(WorkspaceStatus.Landed, (await repo.Repo.FindWorkspaceAsync(first.Id))!.Record.Status);
		line = (await repo.Repo.FindWorkspaceAsync(line.Id))!;
		Assert.Equal(2, line.Record.Line!.Seq);
		Assert.Equal(2, line.Record.Line.Pending.Count);
		var lineFiles = await repo.FilesAsync((await repo.Repo.Objects.ReadCommitAsync(line.Record.Working)).Tree);
		Assert.Equal("class Server { int port; }\n", lineFiles["api/server.cs"]);
		Assert.Equal("class Client { int retries; }\n", lineFiles["api/client.cs"]);

		var delivered = await repo.Landing.DeliverAsync("api", "lead");
		Assert.Equal(LandOutcome.Landed, delivered.Outcome);
		Assert.Equal(mainBefore.Seq + 1, delivered.Seq);
		var main = await repo.Repo.GetMainAsync();
		Assert.Equal("class Server { int port; }\n", (await repo.MainFilesAsync())["api/server.cs"]);
		Assert.Equal("class Client { int retries; }\n", (await repo.MainFilesAsync())["api/client.cs"]);
		Assert.Equal(3, main.Commit.Parents.Count);
		Assert.Equal(["fix-server", "fix-client"], await Task.WhenAll(main.Commit.Parents.Skip(1).Select(async id => (await repo.Repo.Objects.ReadCommitAsync(id)).Intent)));
		Assert.StartsWith("Deliver line 'api': 2 landing(s), line seq 1-2", main.Commit.Intent);

		line = (await repo.Repo.FindWorkspaceAsync(line.Id))!;
		Assert.True(line.IsOpen);
		Assert.Empty(line.Record.Line!.Pending);
		Assert.Equal(2, line.Record.Line.DeliveredSeq);
		Assert.Equal(main.Seq, line.Record.Line.LastDeliveryMainSeq);
		Assert.Equal(main.Seq, line.Record.BaseSeq);
		Assert.Equal(LandOutcome.Nothing, (await repo.Landing.DeliverAsync("api", "lead")).Outcome);

		var log = await repo.Landing.Lines.LogAsync(line);
		Assert.Equal([2L, 1L], log.Select(entry => entry.LineSeq));
		Assert.All(log, entry => Assert.True(entry.Delivered));
		Assert.Equal(["api/client.cs"], log[0].Paths);
	}

	[Fact]
	public async Task AWorkspaceOnALine_MayChangeOnlyItsSubtree()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		var member = await MemberAsync(repo, line, "sneaky", new Dictionary<string, string?> { ["api/server.cs"] = "x\n", ["web/app.js"] = "hacked();\n" });
		var refused = await repo.LandAsync(member);
		Assert.Equal(LandOutcome.Rejected, refused.Outcome);
		Assert.Equal(["web/app.js"], refused.Conflicts.Select(conflict => conflict.Path));
		Assert.Equal(0, (await repo.Repo.FindWorkspaceAsync(line.Id))!.Record.Line!.Seq);

		await Assert.ThrowsAsync<ContextBoundaryException>(() => repo.Workspaces.CreateAsync("wider", "x", line.Id, context: ContextSpec.Parse(["api/,web/"])));
		var narrower = await repo.Workspaces.CreateAsync("narrower", "x", line.Id, context: ContextSpec.Parse(["api/server.cs,~*"]));
		Assert.Equal(["api/server.cs", "~*"], narrower.Record.Context);
	}

	[Fact]
	public async Task AnOpenLine_OwnsItsSubtree_OnMainline()
	{
		var repo = await SetupAsync();
		await LineAsync(repo);
		var outsider = await repo.WorkspaceAsync("outsider", new Dictionary<string, string?> { ["api/server.cs"] = "class Mine {}\n" });
		var refused = await repo.LandAsync(outsider);
		Assert.Equal(LandOutcome.Rejected, refused.Outcome);
		Assert.Contains("line 'api'", refused.Conflicts.Single().Detail);
		Assert.Equal(LandOutcome.Landed, (await repo.LandAsync(await repo.WorkspaceAsync("web", new Dictionary<string, string?> { ["web/app.js"] = "app(2);\n" }))).Outcome);

		// Once the line closes, its subtree is everyone's again.
		await repo.Landing.Lines.CloseAsync("api", false, "lead");
		Assert.Equal(LandOutcome.Landed, (await repo.LandAsync(await repo.WorkspaceAsync("outsider-2", new Dictionary<string, string?> { ["api/server.cs"] = "class Mine {}\n" }))).Outcome);
	}

	[Fact]
	public async Task Lines_OwnDisjointSubtrees_AndLandIndependently()
	{
		var repo = await SetupAsync();
		var api = await LineAsync(repo);
		var web = await LineAsync(repo, "web", "web/,~*");
		await Assert.ThrowsAsync<VersionException>(() => LineAsync(repo, "api-2", "api/client.cs"));
		await Assert.ThrowsAsync<VersionException>(() => LineAsync(repo, "everything", "all"));
		await Assert.ThrowsAsync<VersionException>(() => LineAsync(repo, "read-only", "~api/"));

		var mainBefore = (await repo.Repo.GetMainAsync()).Head;
		var results = await Task.WhenAll(
			MemberAsync(repo, api, "a1", new Dictionary<string, string?> { ["api/server.cs"] = "a1\n" }).ContinueWith(task => repo.LandAsync(task.Result)).Unwrap(),
			MemberAsync(repo, web, "w1", new Dictionary<string, string?> { ["web/app.js"] = "w1\n" }).ContinueWith(task => repo.LandAsync(task.Result)).Unwrap());
		Assert.All(results, result => Assert.Equal(LandOutcome.Landed, result.Outcome));
		Assert.Equal(mainBefore, (await repo.Repo.GetMainAsync()).Head);
		Assert.Equal(["api", "web"], (await repo.Landing.Lines.ListAsync()).Select(line => line.Name));

		Assert.Equal(LandOutcome.Landed, (await repo.Landing.DeliverAsync("web", "lead")).Outcome);
		Assert.Equal(LandOutcome.Landed, (await repo.Landing.DeliverAsync("api", "lead")).Outcome);
		var main = await repo.MainFilesAsync();
		Assert.Equal("a1\n", main["api/server.cs"]);
		Assert.Equal("w1\n", main["web/app.js"]);
	}

	[Fact]
	public async Task TwoLandingsIntoALine_ThatRewroteTheSamePath_AskTheSecondToReplay()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		var first = await MemberAsync(repo, line, "one", new Dictionary<string, string?> { ["api/server.cs"] = "one\n" });
		var second = await MemberAsync(repo, line, "two", new Dictionary<string, string?> { ["api/server.cs"] = "two\n" });
		var other = await MemberAsync(repo, line, "three", new Dictionary<string, string?> { ["api/client.cs"] = "three\n" });
		Assert.Equal(LandOutcome.Landed, (await repo.LandAsync(first)).Outcome);
		var refused = await repo.LandAsync(second);
		Assert.Equal(LandOutcome.NeedsReplay, refused.Outcome);
		Assert.Equal(["api/server.cs"], refused.Conflicts.Select(conflict => conflict.Path));
		Assert.Equal(WorkspaceStatus.NeedsReplay, (await repo.Repo.FindWorkspaceAsync(second.Id))!.Record.Status);
		Assert.Equal(LandOutcome.Landed, (await repo.LandAsync(other)).Outcome);

		// The overview shows workspaces on a line with the line they land into.
		var overview = await repo.Landing.Reconciler.OverviewAsync();
		var row = overview.Workspaces.Single(workspace => workspace.Name == "two");
		Assert.Equal("api", row.Line);
		Assert.Equal(LandOutcome.NeedsReplay, row.Outcome);
		Assert.True(overview.Workspaces.Single(workspace => workspace.Name == "api").IsLine);
	}

	[Fact]
	public async Task ALine_FollowsMainlineInItsReadOnlyPaths_AndDeliversOverMainlineChanges()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		var member = await MemberAsync(repo, line, "fix", new Dictionary<string, string?> { ["api/server.cs"] = "fixed\n" });
		await repo.CommitAsync(new Dictionary<string, string?> { ["libs/shared/util.cs"] = "util v2\n" }, "libs");
		Assert.Equal(LandOutcome.Landed, (await repo.LandAsync(member)).Outcome);

		var synced = await repo.Workspaces.SyncAsync(line.Id, null, "lead");
		Assert.True(synced.Moved);
		Assert.Empty(synced.Conflicts);
		line = synced.Workspace;
		var lineFiles = await repo.FilesAsync((await repo.Repo.Objects.ReadCommitAsync(line.Record.Working)).Tree);
		Assert.Equal("util v2\n", lineFiles["libs/shared/util.cs"]);
		Assert.Equal("fixed\n", lineFiles["api/server.cs"]);

		// A workspace opened on the line before the sync sees mainline's change on its own sync.
		var later = await repo.Workspaces.CreateAsync("later", "x", line.Id);
		var laterFiles = await repo.FilesAsync((await repo.Repo.Objects.ReadCommitAsync(later.Record.Working)).Tree);
		Assert.Equal("util v2\n", laterFiles["libs/shared/util.cs"]);

		await repo.CommitAsync(new Dictionary<string, string?> { ["web/app.js"] = "app(3);\n" }, "web");
		Assert.Equal(LandOutcome.Landed, (await repo.Landing.DeliverAsync("api", "lead")).Outcome);
		var main = await repo.MainFilesAsync();
		Assert.Equal("fixed\n", main["api/server.cs"]);
		Assert.Equal("app(3);\n", main["web/app.js"]);
		Assert.Equal("util v2\n", main["libs/shared/util.cs"]);
	}

	[Fact]
	public async Task ALine_IsDeliveredAutomatically_WhenItsPolicyThresholdIsReached()
	{
		var repo = await SetupAsync("[lines]\ndeliver_after_landings = 2\n");
		var line = await LineAsync(repo);
		var seq = (await repo.Repo.GetMainAsync()).Seq;
		await repo.LandAsync(await MemberAsync(repo, line, "one", new Dictionary<string, string?> { ["api/server.cs"] = "one\n" }));
		Assert.Equal(seq, (await repo.Repo.GetMainAsync()).Seq);
		await repo.LandAsync(await MemberAsync(repo, line, "two", new Dictionary<string, string?> { ["api/client.cs"] = "two\n" }));
		Assert.Equal(seq + 1, (await repo.Repo.GetMainAsync()).Seq);
		Assert.Empty((await repo.Repo.FindWorkspaceAsync(line.Id))!.Record.Line!.Pending);
		Assert.Equal("two\n", (await repo.MainFilesAsync())["api/client.cs"]);
	}

	[Fact]
	public async Task ALine_WithUndeliveredLandings_ClosesOnlyWhenAbandoned()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		await repo.LandAsync(await MemberAsync(repo, line, "one", new Dictionary<string, string?> { ["api/server.cs"] = "one\n" }));
		await Assert.ThrowsAsync<VersionException>(() => repo.Landing.Lines.CloseAsync("api", false, "lead"));
		Assert.Equal(WorkspaceStatus.Abandoned, (await repo.Landing.Lines.CloseAsync("api", true, "lead")).Record.Status);
		Assert.Empty(await repo.Landing.Lines.ListAsync());
	}

	[Fact]
	public async Task AKeptWorkspace_StaysOnTheLine_WithAFreshChange()
	{
		var repo = await SetupAsync();
		var line = await LineAsync(repo);
		var member = await MemberAsync(repo, line, "keeper", new Dictionary<string, string?> { ["api/server.cs"] = "one\n" });
		var result = await repo.Landing.LandAsync(new LandRequest(member.Id, Keep: true));
		Assert.Equal(LandOutcome.Landed, result.Outcome);
		member = (await repo.Repo.FindWorkspaceAsync(member.Id))!;
		Assert.True(member.IsOpen);
		Assert.Equal(line.Id, member.Record.Parent);
		member = await repo.EditAsync(member, new Dictionary<string, string?> { ["api/server.cs"] = "two\n" });
		Assert.Equal(2, (await repo.LandAsync(member)).Seq);
	}

	[Fact]
	public void ALineRecord_RoundTrips_AndRecordsWithoutOneKeepTheirEncoding()
	{
		var id = ObjectId.Of([1, 2, 3]);
		var plain = new WorkspaceRecord("w1", "n", null, id, 3, id, WorkspaceStatus.Open, DateTimeOffset.FromUnixTimeMilliseconds(1000), "me");
		var line = plain with { Line = new LineState(4, [id], 2, DateTimeOffset.FromUnixTimeMilliseconds(2000), 9, "boom") };
		var withContext = line with { Context = ["api/", "~*"] };
		foreach (var record in new[] { plain, line, withContext, plain with { Context = ["api/"] } })
		{
			var view = (View)ObjectCodec.Decode(ObjectCodec.Encode(new View(new Dictionary<string, ObjectId>(), record)));
			Assert.Equal(record.Line, view.Workspace!.Line, LineStateComparer.Instance);
			Assert.Equal(record.Context, view.Workspace.Context);
			Assert.Equal(record.IsLine ? WorkspaceKind.Line : null, view.Workspace.Kind);
		}
	}

	private sealed class LineStateComparer : IEqualityComparer<LineState?>
	{
		public static readonly LineStateComparer Instance = new();

		public bool Equals(LineState? x, LineState? y) => x is null || y is null
			? x is null && y is null
			: x.Seq == y.Seq && x.Pending.SequenceEqual(y.Pending) && x.DeliveredSeq == y.DeliveredSeq && x.LastDelivery == y.LastDelivery
				&& x.LastDeliveryMainSeq == y.LastDeliveryMainSeq && x.LastError == y.LastError;

		public int GetHashCode(LineState? obj) => 0;
	}
}
