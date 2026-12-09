namespace Bassia.Tests.Core;

using Bassia.Core.Version;
using Bassia.Core.Workspaces;

/// <summary>The overview of every open context-spec and their overlaps (bassia-fd0e93c7).</summary>
public sealed class ContextOverviewTests
{
	private static async Task<TestRepo> SetupAsync()
	{
		var repo = await TestRepo.CreateAsync();
		await repo.CommitAsync(new Dictionary<string, string?>
		{
			["README.md"] = "# acme\n",
			["api/server.cs"] = "server\n",
			["api/client.cs"] = "client\n",
			["web/app.js"] = "app\n",
			["libs/shared/util.cs"] = "util\n"
		});
		return repo;
	}

	private static Task<WorkspaceState> WorkspaceAsync(TestRepo repo, string name, string? rules, string? on = null) =>
		repo.Workspaces.CreateAsync(name, "dev", on, name, context: rules is null ? null : ContextSpec.Parse([rules]));

	[Fact]
	public async Task Overlaps_AreClassifiedByKind_OnMainlinesFiles()
	{
		var repo = await SetupAsync();
		var api = await repo.Landing.Lines.CreateAsync("api", "lead", ContextSpec.Parse(["api/,~*,~libs/"]));
		await repo.Landing.Lines.CreateAsync("web", "lead", ContextSpec.Parse(["web/,~libs/shared/"]));
		await WorkspaceAsync(repo, "member-1", null, api.Id);
		await WorkspaceAsync(repo, "member-2", "api/server.cs", api.Id);
		await WorkspaceAsync(repo, "outsider", "api/client.cs,libs/");
		await WorkspaceAsync(repo, "docs", "*");
		await WorkspaceAsync(repo, "everything", null);

		var overview = await new ContextOverview(repo.Repo).ComputeAsync();
		Assert.Equal(5, overview.Files);
		Assert.Equal(7, overview.Entries.Count);
		Assert.Equal(1, overview.Unnarrowed);
		var apiEntry = overview.Entries.Single(entry => entry.State.Name == "api");
		Assert.Equal(("line", 2, 2), (apiEntry.Kind, apiEntry.WritableFiles, apiEntry.ReadOnlyFiles));
		Assert.Equal("api", overview.Entries.Single(entry => entry.State.Name == "member-2").Line?.Name);

		ContextOverlap Between(string a, string b) => overview.Overlaps.Single(o =>
			(o.A.State.Name, o.B.State.Name) == (a, b) || (o.A.State.Name, o.B.State.Name) == (b, a));
		bool Paired(string a, string b) => overview.Overlaps.Any(o =>
			(o.A.State.Name, o.B.State.Name) == (a, b) || (o.A.State.Name, o.B.State.Name) == (b, a));

		// A workspace and the line it is on are not an overlap; two workspaces on one line are.
		Assert.False(Paired("api", "member-1"));
		Assert.False(Paired("api", "member-2"));
		var members = Between("member-1", "member-2");
		Assert.Equal((OverlapKind.Write, 1), (members.Kind, members.BothWrite));
		Assert.Equal(["api/server.cs"], members.BothWriteExamples);

		// Off the line, writing what the line owns is blocked on mainline.
		var blocked = Between("api", "outsider");
		Assert.Equal((OverlapKind.Blocked, 1), (blocked.Kind, blocked.BothWrite));
		Assert.Equal(["api/client.cs"], blocked.BothWriteExamples);
		Assert.Equal(OverlapKind.Rank(OverlapKind.Blocked), OverlapKind.Rank(overview.Overlaps[0].Kind));

		// Writing what the other only reads.
		var reads = Between("web", "outsider");
		Assert.Equal(OverlapKind.Read, reads.Kind);
		Assert.Equal(0, reads.BothWrite);
		var outsiderWritesWebReads = reads.A.State.Name == "outsider" ? reads.AWritesBReadsExamples : reads.BWritesAReadsExamples;
		Assert.Equal(["libs/shared/util.cs"], outsiderWritesWebReads);
		Assert.Equal(OverlapKind.Read, Between("api", "docs").Kind);

		// The whole-monorepo workspace is listed, not paired.
		Assert.DoesNotContain(overview.Overlaps, o => o.A.State.Name == "everything" || o.B.State.Name == "everything");
	}

	[Fact]
	public async Task ALookup_SaysWhoMayWriteAndWhoMayReadAPath()
	{
		var repo = await SetupAsync();
		await repo.Landing.Lines.CreateAsync("api", "lead", ContextSpec.Parse(["api/,~*,~libs/"]));
		await WorkspaceAsync(repo, "web-fix", "web/");
		await WorkspaceAsync(repo, "everything", null);

		var overview = await new ContextOverview(repo.Repo).ComputeAsync();
		var access = overview.Lookup("/libs/shared/util.cs");
		Assert.Equal([("everything", "write"), ("api", "read")], access.Select(a => (a.Entry.State.Name, a.Access)));
		Assert.Equal([("api", "write"), ("everything", "write")], overview.Lookup("api/server.cs").Select(a => (a.Entry.State.Name, a.Access)));
		Assert.Empty(overview.Overlaps);
	}
}
