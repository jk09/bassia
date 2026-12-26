namespace Bassia.Tests;

using System.Net;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Server;
using Bassia.Studio;
using Bassia.Studio.Components.Shared;
using static Bassia.Tests.TestEnvironment;

/// <summary>What Studio says and offers when there is nothing yet, nothing there, or something is in the way.</summary>
public sealed class StudioGuidanceTests : IAsyncLifetime
{
	private const string Token = "guidance-token";
	private readonly TempDirectory temp = new();
	private ServerApp server = null!;
	private StudioApp studio = null!;
	private MonorepoClient client = null!;
	private HttpClient http = null!;

	private StudioActions Actions => new(client, new StudioUser("ann", StudioRole.Contributor));

	public async Task InitializeAsync()
	{
		server = new ServerApp(new ServerOptions { Data = temp.Combine("server"), Postgres = Backends.RequiredPostgres(), Url = "http://127.0.0.1:0", Token = Token });
		await server.StartAsync();
		studio = new StudioApp(new StudioOptions { Server = server.Address!, Token = Token, Url = "http://127.0.0.1:0", Cache = temp.Combine("cache") });
		await studio.StartAsync();
		client = new MonorepoClient(new StudioOptions { Server = server.Address!, Token = Token, Cache = temp.Combine("cache-ann") });
		http = new HttpClient { BaseAddress = new Uri(studio.Address!) };
		http.DefaultRequestHeaders.Accept.ParseAdd("text/html");
	}

	public async Task DisposeAsync()
	{
		http.Dispose();
		client.Dispose();
		await studio.DisposeAsync();
		await server.DisposeAsync();
		temp.Dispose();
	}

	private async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await http.GetStringAsync(path));

	private async Task<long> LandAsync(string name, string path, string text)
	{
		var workspace = await Actions.CreateAsync(name);
		var tree = (await client.Repo.Objects.ReadCommitAsync(workspace.Record.Working)).Tree;
		await Actions.SaveTextAsync(workspace.Id, path, text, (await client.Repo.Trees.GetAsync(tree, path))?.Id);
		Assert.Equal(LandOutcome.Landed, (await Actions.LandAsync(workspace.Id)).Outcome);
		return (await client.Repo.GetMainAsync()).Seq;
	}

	[Theory]
	[InlineData("http://0.0.0.0:5280", "http://127.0.0.1:5280")]
	[InlineData("http://[::]:5280/", "http://127.0.0.1:5280/")]
	[InlineData("http://*:80", "http://127.0.0.1:80")]
	[InlineData("https://studio.example.com", "https://studio.example.com")]
	[InlineData("http://0.0.0.0.example.com", "http://0.0.0.0.example.com")]
	public void AStudioOnEveryInterface_IsReportedToOverLoopback(string address, string expected) => Assert.Equal(expected, StudioApp.Reachable(address));

	[PostgresFact]
	public async Task NamesBassiaNeverRecords_AreRefused_ButOthersLikeThemAreNot()
	{
		var workspace = await Actions.CreateAsync("names");
		foreach (var path in (string[])[".bassia-workspace", ".git/config", ".Git/config", ".BASSIA-WORKSPACE", "web/.git/config", "bin/tool"])
		{
			Assert.Contains("never records", (await Assert.ThrowsAsync<VersionException>(() => Actions.SaveTextAsync(workspace.Id, path, "x", null))).Message);
		}

		await Actions.SaveTextAsync(workspace.Id, ".gitignore", "x", null);
	}

	[PostgresFact]
	public async Task NamesNotEveryMachineHolds_AreRefused_AtSaveAndRename()
	{
		await LandAsync("base", "web/a.txt", "a\n");
		var workspace = await Actions.CreateAsync("twins");
		foreach (var path in (string[])["WEB/x.txt", "web/A.txt", new string('n', 304)])
		{
			await Assert.ThrowsAsync<VersionException>(() => Actions.SaveTextAsync(workspace.Id, path, "x", null));
		}

		Assert.Contains("only by case", (await Assert.ThrowsAsync<VersionException>(async () =>
		{
			await Actions.SaveTextAsync(workspace.Id, "b.txt", "b", null);
			await Actions.RenameAsync(workspace.Id, "b.txt", "web/A.txt");
		})).Message);
	}

	[PostgresFact]
	public async Task TwoWorkspacesWhoseNewNamesClash_TheSecondDoesNotLand_UntilRenamed()
	{
		var one = await Actions.CreateAsync("one");
		var two = await Actions.CreateAsync("two");
		await Actions.SaveTextAsync(one.Id, "docs/a.txt", "1", null);
		await Actions.SaveTextAsync(two.Id, "Docs/b.txt", "2", null);
		Assert.Equal(LandOutcome.Landed, (await Actions.LandAsync(one.Id)).Outcome);
		var refused = await Actions.LandAsync(two.Id);
		Assert.Equal(LandOutcome.Rejected, refused.Outcome);
		Assert.Contains("only by case", refused.Message);
		await Actions.RenameAsync(two.Id, "Docs/b.txt", "docs/b.txt");
		Assert.Equal(LandOutcome.Landed, (await Actions.LandAsync(two.Id)).Outcome);
	}

	[PostgresFact]
	public async Task TheLog_NamesWorkspaces()
	{
		await LandAsync("named-work", "a.txt", "one\n");
		Assert.Contains(">named-work</a>", await PageAsync("/log"));
	}

	[PostgresFact]
	public async Task AnEmptyMonorepo_OffersFirstSteps_UntilSomethingLands()
	{
		Assert.Contains("This monorepo is empty", await PageAsync("/"));
		await LandAsync("first", "a.txt", "one\n");
		Assert.DoesNotContain("This monorepo is empty", await PageAsync("/"));
	}

	[PostgresFact]
	public async Task UnknownAddresses_GetAPageThatSaysSo_WithTheStatusKept()
	{
		foreach (var address in (string[])["/nowhere", "/log/abc"])
		{
			using var response = await http.GetAsync(address);
			Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
			var page = await response.Content.ReadAsStringAsync();
			Assert.Contains("Nothing lives at this address", page);
			Assert.Contains("href=\"/workspaces\"", page);
		}
	}

	[PostgresFact]
	public async Task WithoutARunHost_NothingOffersARun_AndTheRunsPageExplains()
	{
		var workspace = await Actions.CreateAsync("w");
		var runs = await PageAsync("/runs");
		Assert.DoesNotContain("href=\"/runs/new\"", runs);
		Assert.Contains("-run-host local", runs);
		Assert.DoesNotContain("Run an agent", await PageAsync($"/workspaces/{workspace.Id}"));
		Assert.DoesNotContain("Discard", await PageAsync("/runs/nope"));
	}

	[PostgresFact]
	public async Task ALandingPage_ShowsARewrittenFileWhole_InBothViews_AndNoNextAfterTheNewest()
	{
		var first = await LandAsync("one", "a.txt", "one\ntwo\nthree\n");
		var second = await LandAsync("two", "a.txt", "alpha\nbeta\ngamma\n");
		foreach (var view in (string[])["", "?view=split"])
		{
			var page = await PageAsync($"/log/{second}{view}");
			Assert.Contains("rewritten", page);
			Assert.Contains("three", page);
			Assert.Contains("gamma", page);
		}

		Assert.DoesNotContain($"href=\"/log/{second + 1}\"", await PageAsync($"/log/{second}"));
		Assert.Contains($"href=\"/log/{second}\"", await PageAsync($"/log/{first}"));
	}

	[PostgresFact]
	public async Task TheSameLeaseAgain_IsRenewed_NotPiledUp()
	{
		var workspace = await Actions.CreateAsync("holder");
		var first = (await Actions.AcquireLeaseAsync("src", LeaseMode.Exclusive, workspace.Id, TimeSpan.FromMinutes(1))).Lease!;
		var again = (await Actions.AcquireLeaseAsync("src/", LeaseMode.Exclusive, workspace.Id, TimeSpan.FromMinutes(30))).Lease!;
		Assert.Equal((first.Id, first.Token), (again.Id, again.Token));
		Assert.True(again.Expires > first.Expires);
		Assert.Single(await client.Repo.Leases.ListAsync(null));
	}

	[Fact]
	public void APathThatCannotBeOne_ShowsTheRoot_AndIsNotAnError()
	{
		Assert.Equal("", Format.Path("../evil"));
		Assert.Equal("a/b", Format.Path("a//b"));
	}

	[Fact]
	public void TheStudiosAgent_IsAnOption() =>
		Assert.Equal("my-agent -p", StudioOptions.Parse(["-server", "http://s", "-agent", "my-agent -p"]).Agent);
}
