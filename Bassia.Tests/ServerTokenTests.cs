namespace Bassia.Tests;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Server;
using Bassia.Stores;
using Npgsql;

/// <summary>Per-user tokens (bassia-43d1ca96): each caller has a token of their own, with a role, and the server records who they are.</summary>
public sealed class ServerTokenTests : IAsyncLifetime
{
	private readonly TempDirectory temp = new();
	private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
	private ServerApp server = null!;
	private string postgres = null!;
	private const string Shared = "s3cret";

	private string Url => server.Address!;

	public async Task InitializeAsync()
	{
		postgres = Backends.RequiredPostgres();
		server = new ServerApp(new ServerOptions
		{
			Data = temp.Combine("server"), Postgres = postgres, Url = "http://127.0.0.1:0", Token = Shared, Chunks = new ChunkParameters(1024, 4096, 16384)
		});
		await server.StartAsync();
	}

	public async Task DisposeAsync()
	{
		await server.DisposeAsync();
		http.Dispose();
		temp.Dispose();
	}

	private ServerConnection Connection(string token, IReadOnlyDictionary<string, string>? headers = null) => new(Url, token, headers: headers);

	private static (Repository Repo, ILanding Landing) Client(ServerConnection connection) =>
		(new Repository(new RemoteObjectStore(connection), new RemoteViewStore(connection), new RemotePathIndex(connection), new RemoteLeaseStore(connection),
			new ChunkParameters(1024, 4096, 16384), workspaces: new RemoteWorkspaceIndex(connection)), new RemoteLanding(connection));

	/// <summary>Issues a token through the API with the shared token (the built-in admin).</summary>
	private async Task<Api.TokenIssuedReply> IssueAsync(string user, string role, double? days = null)
	{
		using var admin = Connection(Shared);
		return await admin.PostAsync<Api.TokenIssuedReply>("tokens/issue", new Api.TokenIssueRequest(user, role, "test", days));
	}

	private async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path, string? token, object? body = null, IReadOnlyDictionary<string, string>? headers = null)
	{
		using var request = new HttpRequestMessage(method, Url + Api.Prefix + "/" + path);
		if (token is not null)
		{
			request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
		}

		foreach (var (name, value) in headers ?? new Dictionary<string, string>())
		{
			request.Headers.TryAddWithoutValidation(name, value);
		}

		if (body is not null)
		{
			request.Content = JsonContent.Create(body, options: Api.Json);
		}

		using var response = await http.SendAsync(request);
		return response.StatusCode;
	}

	private static async Task<WorkspaceState> EditAsync(Repository repo, WorkspaceState workspace, string path, string text, string? agent)
	{
		var service = new WorkspaceService(repo);
		var tree = await repo.Trees.EditAsync((await repo.Objects.ReadCommitAsync(workspace.Record.Working)).Tree,
			[new PathChange(path, await repo.Objects.WriteContentAsync(Encoding.UTF8.GetBytes(text)))]);
		return await service.SetTreeAsync(workspace.Id, tree, "edit", agent, null);
	}

	[PostgresFact]
	public async Task IssuedTokens_AreListedWithoutSecrets_AndStoredOnlyAsHashes()
	{
		var issued = await IssueAsync("alice", "contributor");
		Assert.StartsWith(ServerTokens.Prefix + issued.Info.Id + "_", issued.Token);
		Assert.Equal("alice", issued.Info.User);
		Assert.Equal("contributor", issued.Info.Role);
		Assert.NotNull(issued.Info.Expires); // 90 days by default
		Assert.InRange(issued.Info.Expires!.Value - DateTimeOffset.UtcNow, TimeSpan.FromDays(89), TimeSpan.FromDays(91));

		using var admin = Connection(Shared);
		var listed = Assert.Single(await admin.GetAsync<List<Api.TokenReply>>("tokens"));
		Assert.Equal(issued.Info.Id, listed.Id);
		using (var raw = await http.SendAsync(new HttpRequestMessage(HttpMethod.Get, Url + Api.Prefix + "/tokens") { Headers = { { "Authorization", "Bearer " + Shared } } }))
		{
			Assert.DoesNotContain(issued.Token[(ServerTokens.Prefix.Length + issued.Info.Id.Length + 1)..], await raw.Content.ReadAsStringAsync());
		}

		await using var connection = new NpgsqlConnection(postgres);
		await connection.OpenAsync();
		await using var command = new NpgsqlCommand("SELECT hash, \"user\", role, coalesce(label, '') FROM bassia_tokens", connection);
		await using var reader = await command.ExecuteReaderAsync();
		Assert.True(await reader.ReadAsync());
		Assert.Equal(ServerTokens.Hash(issued.Token), (byte[])reader[0]);
		for (var column = 1; column < 4; column++)
		{
			Assert.DoesNotContain(issued.Token, reader.GetString(column));
		}
	}

	[PostgresFact]
	public async Task APerUserToken_IsItsUser_UntilRevoked_OrExpired()
	{
		var issued = await IssueAsync("alice", "contributor");
		using (var alice = Connection(issued.Token))
		{
			var who = await alice.GetAsync<Api.WhoAmIReply>("whoami");
			Assert.Equal(("alice", "contributor", false, issued.Info.Id), (who.User, who.Role, who.Shared, who.TokenId));
		}

		using (var admin = Connection(Shared))
		{
			var who = await admin.GetAsync<Api.WhoAmIReply>("whoami");
			Assert.True(who.Shared);
			Assert.True((await admin.PostAsync<Api.TokenRevokeReply>("tokens/revoke", new Api.TokenRevokeRequest(issued.Info.Id))).Revoked);
			Assert.False((await admin.PostAsync<Api.TokenRevokeReply>("tokens/revoke", new Api.TokenRevokeRequest(issued.Info.Id))).Revoked);
		}

		// The very next call is refused, with the 401 an unknown token gets; so is a forged secret for a live id.
		Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Get, "main", issued.Token));
		var live = await IssueAsync("bob", "reader");
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, "main", live.Token));
		Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Get, "main", live.Token[..^4] + "0000"));

		var expiring = await IssueAsync("carol", "reader", days: 1);
		await using (var connection = new NpgsqlConnection(postgres))
		{
			await connection.OpenAsync();
			await using var command = new NpgsqlCommand("UPDATE bassia_tokens SET expires = now() - interval '1 minute' WHERE id = @id", connection);
			command.Parameters.AddWithValue("id", expiring.Info.Id);
			await command.ExecuteNonQueryAsync();
		}

		var cached = TokenAuthenticator.CacheFor;
		TokenAuthenticator.CacheFor = TimeSpan.Zero;
		try
		{
			Assert.Equal(HttpStatusCode.Unauthorized, await StatusAsync(HttpMethod.Get, "main", expiring.Token));
		}
		finally
		{
			TokenAuthenticator.CacheFor = cached;
		}
	}

	[PostgresFact]
	public async Task ARevocationOnTheDatabase_ReachesARunningServer()
	{
		var issued = await IssueAsync("alice", "reader");
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, "main", issued.Token)); // now cached

		// What 'bassia-server token revoke' does, from another process: the server hears it and drops its cached entry.
		await using (var state = new PostgresState(postgres))
		{
			Assert.True(await state.RevokeAsync(issued.Info.Id));
		}

		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(4); // within the cache's five seconds: only the notification can do it
		HttpStatusCode status;
		while ((status = await StatusAsync(HttpMethod.Get, "main", issued.Token)) == HttpStatusCode.OK && DateTime.UtcNow < deadline)
		{
			await Task.Delay(50);
		}

		Assert.Equal(HttpStatusCode.Unauthorized, status);
	}

	[PostgresFact]
	public async Task AReader_OnlyReads()
	{
		var reader = (await IssueAsync("rita", "reader")).Token;
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, "main", reader));
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "objects/have", reader, new Api.IdsRequest([])));
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "workspaces/get", reader, new Api.WorkspacesRequest([])));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "objects/put", reader, new { }));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "land", reader, new { workspace = "w" }));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "leases/acquire", reader, new { prefix = "src" }));

		using var connection = Connection(reader);
		var error = await Assert.ThrowsAsync<VersionException>(() => new WorkspaceService(Client(connection).Repo).CreateAsync("mine", "rita"));
		Assert.Contains("reader", error.Message);
		Assert.Contains("403", error.Message);
	}

	[PostgresFact]
	public async Task OnlyAdmins_ManageTokens_AndOnlyServices_ActForOthers()
	{
		var contributor = (await IssueAsync("alice", "contributor")).Token;
		var admin = (await IssueAsync("ann", "admin")).Token;
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Get, "tokens", contributor));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "tokens/issue", contributor, new Api.TokenIssueRequest("alice", "admin")));
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, "tokens", admin));
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Post, "tokens/issue", admin, new Api.TokenIssueRequest("bob", "reader")));

		// Only a service token may act for someone; an admin's cannot.
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Get, "main", admin, headers: new Dictionary<string, string> { [Api.ActAsHeader] = "bob" }));
	}

	[PostgresFact]
	public async Task ChangesAreRecordedUnderTheToken_AndForgedNamesAreRefused()
	{
		using var aliceConnection = Connection((await IssueAsync("alice", "contributor")).Token);
		using var bobConnection = Connection((await IssueAsync("bob", "contributor")).Token);
		var (alice, aliceLanding) = Client(aliceConnection);
		var (bob, _) = Client(bobConnection);

		// A workspace is owned by whoever creates it: alice cannot create one in bob's name.
		var forged = await Assert.ThrowsAsync<VersionException>(() => new WorkspaceService(alice).CreateAsync("forged", "bob"));
		Assert.Contains("403", forged.Message);
		Assert.Contains("alice", forged.Message);

		var mine = await new WorkspaceService(alice).CreateAsync("mine", "alice");
		mine = await EditAsync(alice, mine, "a.txt", "alice's", "alice");

		// An operation names its author: one under another name is refused, even on one's own workspace.
		var named = await Assert.ThrowsAsync<VersionException>(() => EditAsync(alice, mine, "a.txt", "as bob", "bob"));
		Assert.Contains("user.id", named.Message);

		// Bob, a contributor, may not change alice's workspace, nor take a lease for it, nor land it.
		var other = await Assert.ThrowsAsync<VersionException>(() => EditAsync(bob, mine, "a.txt", "bob's", "bob"));
		Assert.Contains("belongs to 'alice'", other.Message);
		var lease = await Assert.ThrowsAsync<VersionException>(() => bob.Leases.AcquireAsync(new LeaseRequest("src", LeaseMode.Exclusive, mine.Id, TimeSpan.FromMinutes(1))).AsTask());
		Assert.Contains("403", lease.Message);
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "land", bobConnection.Http.DefaultRequestHeaders.Authorization!.Parameter,
			Api.LandRequestDto.From(new LandRequest(mine.Id))));

		// Alice leases for her own workspace and lands it; the landing is hers, whatever the request said.
		var held = await alice.Leases.AcquireAsync(new LeaseRequest("a.txt", LeaseMode.Exclusive, mine.Id, TimeSpan.FromMinutes(1)));
		Assert.NotNull(held.Lease);
		var bobReleases = await Assert.ThrowsAsync<VersionException>(() => bob.Leases.ReleaseAsync(held.Lease!.Id, held.Lease.Token).AsTask());
		Assert.Contains("403", bobReleases.Message);
		var landed = await aliceLanding.LandAsync(new LandRequest(mine.Id, Leases: [new LeaseToken(held.Lease.Id, held.Lease.Token)], Agent: "mallory"));
		Assert.Equal(LandOutcome.Landed, landed.Outcome);
		var main = await alice.GetMainAsync();
		Assert.Equal("alice", main.Operation.Agent);
	}

	[PostgresFact]
	public async Task ARunsOperations_NameItsCodingAgent_InTheOwnersWorkspace()
	{
		using var aliceConnection = Connection((await IssueAsync("alice", "contributor")).Token);
		using var bobConnection = Connection((await IssueAsync("bob", "contributor")).Token);
		var (alice, aliceLanding) = Client(aliceConnection);
		var (bob, _) = Client(bobConnection);
		var service = new WorkspaceService(alice);
		var ws = await service.CreateAsync("run-ws", "alice");

		// As 'bassia agent start' records a run: its operations and its landing name the coding agent, not alice.
		ws = await service.SetRecipeAsync(ws.Id, new ReplayRecipe(null, "make", "claude", null), new Author("claude", "run-1"));
		Assert.Equal("claude", ws.Operation.Agent);
		ws = await service.DescribeAsync(ws.Id, "made by claude", "claude");
		ws = await EditAsync(alice, ws, "made.txt", "by the run", "claude");
		Assert.Equal("alice", ws.Record.Owner);

		// The run's agent is no pass into someone else's workspace.
		var other = await Assert.ThrowsAsync<VersionException>(() => EditAsync(bob, ws, "made.txt", "bob", "claude"));
		Assert.Contains("belongs to 'alice'", other.Message);

		Assert.Equal(LandOutcome.Landed, (await aliceLanding.LandAsync(new LandRequest(ws.Id, Agent: "claude"))).Outcome);
		Assert.Equal("claude", (await alice.GetMainAsync()).Operation.Agent);
	}

	[PostgresFact]
	public async Task TheNameOfAnOpenWorkspace_IsItsOwnersToRelease()
	{
		using var aliceConnection = Connection((await IssueAsync("alice", "contributor")).Token);
		var bob = (await IssueAsync("bob", "contributor")).Token;
		var (alice, _) = Client(aliceConnection);
		await new WorkspaceService(alice).CreateAsync("taken", "alice");
		var name = HeadName.WorkspaceName("taken");
		var reserved = (await alice.Views.GetHeadAsync(name))!.Value;

		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "heads/delete", bob, new Api.DeleteHeadRequest(name.Value, reserved)));
		Assert.Equal(reserved, await alice.Views.GetHeadAsync(name));
	}

	[PostgresFact]
	public async Task AnAdmin_ChangesAnyonesWorkspace_AsThemselves()
	{
		using var aliceConnection = Connection((await IssueAsync("alice", "contributor")).Token);
		using var annConnection = Connection((await IssueAsync("ann", "admin")).Token);
		var (alice, _) = Client(aliceConnection);
		var (ann, _) = Client(annConnection);
		var mine = await new WorkspaceService(alice).CreateAsync("mine", "alice");

		var edited = await EditAsync(ann, mine, "fix.txt", "ann's fix", "ann");
		Assert.Equal("alice", edited.Record.Owner);
		Assert.Equal("ann", edited.Operation.Agent);
		var forged = await Assert.ThrowsAsync<VersionException>(() => EditAsync(ann, edited, "fix.txt", "as alice", "alice"));
		Assert.Contains("403", forged.Message);
	}

	[PostgresFact]
	public async Task AServiceToken_ActsForItsPeople_WithTheirRole()
	{
		var service = (await IssueAsync("studio", "service", days: 0)).Token;
		using var asAlice = Connection(service, new Dictionary<string, string> { [Api.ActAsHeader] = "alice" });
		var who = await asAlice.GetAsync<Api.WhoAmIReply>("whoami");
		Assert.Equal(("alice", "contributor", "studio"), (who.User, who.Role, who.Via));

		var (repo, _) = Client(asAlice);
		var mine = await new WorkspaceService(repo).CreateAsync("via-studio", "alice");
		Assert.Equal("alice", mine.Record.Owner);
		await Assert.ThrowsAsync<VersionException>(() => new WorkspaceService(repo).CreateAsync("not-alice", "studio"));

		using var asReader = Connection(service, new Dictionary<string, string> { [Api.ActAsHeader] = "rita", [Api.ActAsRoleHeader] = "reader" });
		Assert.Contains("403", (await Assert.ThrowsAsync<VersionException>(() => new WorkspaceService(Client(asReader).Repo).CreateAsync("r", "rita"))).Message);
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Get, "main", service,
			headers: new Dictionary<string, string> { [Api.ActAsHeader] = "x", [Api.ActAsRoleHeader] = "service" }));

		// A service issues only short-lived tokens for people, and revokes only those; acting for someone, it manages none.
		using var plain = Connection(service);
		var run = await plain.PostAsync<Api.TokenIssuedReply>("tokens/issue", new Api.TokenIssueRequest("alice", "contributor", "run", 1));
		Assert.Equal("studio", run.Info.IssuedBy);
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "tokens/issue", service, new Api.TokenIssueRequest("alice", "contributor", null, 30)));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "tokens/issue", service, new Api.TokenIssueRequest("x", "service", null, 1)));
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Get, "tokens", service));
		var others = await IssueAsync("bob", "reader");
		Assert.Equal(HttpStatusCode.Forbidden, await StatusAsync(HttpMethod.Post, "tokens/revoke", service, new Api.TokenRevokeRequest(others.Info.Id)));
		Assert.True((await plain.PostAsync<Api.TokenRevokeReply>("tokens/revoke", new Api.TokenRevokeRequest(run.Info.Id))).Revoked);
	}

	[PostgresFact]
	public async Task TheSharedToken_IsServedAsBefore()
	{
		await IssueAsync("alice", "contributor");
		using var connection = Connection(Shared);
		var (repo, landing) = Client(connection);

		// Any owner and agent, and act-as is ignored: exactly as before per-user tokens.
		var ws = await new WorkspaceService(repo).CreateAsync("anyone", "whoever");
		ws = await EditAsync(repo, ws, "x.txt", "x", null);
		Assert.Equal(LandOutcome.Landed, (await landing.LandAsync(new LandRequest(ws.Id, Agent: "someone"))).Outcome);
		Assert.Equal("someone", (await repo.GetMainAsync()).Operation.Agent);
		Assert.Equal(HttpStatusCode.OK, await StatusAsync(HttpMethod.Get, "main", Shared, headers: new Dictionary<string, string> { [Api.ActAsHeader] = "bob" }));
	}
}
