namespace Bassia.Tests;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Server;
using Bassia.Stores;
using Bassia.Studio;
using Bassia.Studio.Runs;

/// <summary>
/// Studio on a service token (bassia-43d1ca96): the server records each change as the person acting in Studio, and a
/// run started from Studio gets a token of its own user's, revoked when the run ends - never Studio's token.
/// </summary>
public sealed class StudioServiceTokenTests : IAsyncLifetime
{
	private const string Shared = "shared-token";
	private static readonly TimeSpan Patience = TimeSpan.FromSeconds(120);
	private readonly TempDirectory temp = new();
	private ServerApp server = null!;
	private StudioApp studio = null!;
	private MonorepoClient client = null!;

	public async Task InitializeAsync()
	{
		server = new ServerApp(new ServerOptions { Data = temp.Combine("server"), Postgres = Backends.RequiredPostgres(), Url = "http://127.0.0.1:0", Token = Shared, Chunks = new ChunkParameters(1024, 4096, 16384) });
		await server.StartAsync();
		var service = await server.State.IssueAsync("studio", TokenRole.Service, "studio", null, "test");
		var options = new StudioOptions
		{
			Server = server.Address!,
			Token = service.Token,
			Url = "http://127.0.0.1:0",
			Cache = temp.Combine("cache"),
			RunHost = "local",
			Bassia = $"\"{Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet"}\" \"{typeof(ProgramCli).Assembly.Location}\"",
			Runs = temp.Combine("runs")
		};
		studio = new StudioApp(options);
		await studio.StartAsync();
		client = new MonorepoClient(options with { Cache = temp.Combine("cache-test") });
	}

	public async Task DisposeAsync()
	{
		client.Dispose();
		await studio.DisposeAsync();
		await server.DisposeAsync();
		temp.Dispose();
	}

	[PostgresFact]
	public async Task StudioActs_AsThePersonSignedIn()
	{
		await client.OpenAsync();
		Assert.True(client.ActsForPeople);
		Assert.Equal("studio", client.Identity!.User);

		var ann = new StudioActions(client, new StudioUser("ann", StudioRole.Contributor));
		var ws = await ann.CreateAsync("anns", "Ann's change");
		await ann.SaveTextAsync(ws.Id, "ann.txt", "by ann\n", null);
		Assert.Equal(LandOutcome.Landed, (await ann.LandAsync(ws.Id)).Outcome);

		var main = await server.Repo.GetMainAsync();
		Assert.Equal("ann", main.Operation.Agent);
		Assert.Equal("ann", (await server.Repo.ResolveWorkspaceAsync(ws.Id)).Record.Owner);

		// A reader in Studio is a reader on the server too, whatever Studio's own checks.
		var (asRita, _) = await client.ForAsync(new StudioUser("rita", StudioRole.Reader));
		var refused = await Assert.ThrowsAsync<VersionException>(() => new WorkspaceService(asRita).CreateAsync("ritas", "rita"));
		Assert.Contains("reader", refused.Message);
	}

	[PostgresFact]
	public async Task ARun_GetsATokenOfItsUsersOwn_RevokedWhenItEnds()
	{
		var ann = new StudioUser("ann", StudioRole.Contributor);
		var run = await studio.Runs.StartAsync(new RunSpec(Command: "echo from the run> run.txt", Name: "anns-run", Land: true), ann);
		var clock = System.Diagnostics.Stopwatch.StartNew();
		while (run.Finished is null)
		{
			Assert.True(clock.Elapsed < Patience, $"Run {run.RunId} is {run.Status}: {run.Message}\n{string.Join('\n', run.Output)}");
			await Task.Delay(100);
		}

		string Log(string name) => File.Exists(temp.Combine("runs", run.RunId, name)) ? File.ReadAllText(temp.Combine("runs", run.RunId, name)) : "";
		Assert.True(run.Status == RunStatus.Succeeded, $"{run.Status}: {run.Message}\n{string.Join('\n', run.Output)}\n{Log("job.log")}\n{Log("job.err")}");
		var workspace = await server.Repo.ResolveWorkspaceAsync(run.WorkspaceId!);
		Assert.Equal("ann", workspace.Record.Owner);
		Assert.Equal(workspace.Record.Run!.Agent, (await server.Repo.GetMainAsync()).Operation.Agent); // a run lands under its coding agent

		var token = Assert.Single(await server.State.ListTokensAsync(), info => info.Label == $"studio run {run.RunId}");
		Assert.Equal(("ann", TokenRole.Contributor, "studio"), (token.User, token.Role, token.IssuedBy));
		Assert.InRange(token.Expires!.Value - token.Created, TimeSpan.FromHours(23), TimeSpan.FromHours(25));
		Assert.NotNull(token.LastUsed);
		clock.Restart();
		while ((await server.State.FindTokenAsync(token.Id))!.Value.Info.Revoked is null)
		{
			Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "The run's token was not revoked.");
			await Task.Delay(100);
		}
	}
}
