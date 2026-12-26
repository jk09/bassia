namespace Bassia.Scenarios.Scenarios;

using Bassia.Scenarios.Harness;
using Xunit.Abstractions;

/// <summary>
/// Scenario: an admin gives each person a token of their own, with a role. The server records each holder as who they
/// are and refuses changes made in another's name; a revoked token is refused at once (docs/reference.md, "Bassia server").
/// </summary>
[Trait("Scenario", "Tokens")]
public sealed class TokenScenarios(ITestOutputHelper output) : ScenarioTest(output)
{
	[ScenarioFact]
	public async Task EachPerson_HasATokenOfTheirOwn_AndActsOnlyAsThemselves()
	{
		// The server's shared token is a built-in admin: it issues the first per-user tokens.
		var admin = await CloneAsync("admin", "ops");
		Assert.True((await admin.OkAsync("whoami")).Bool("shared_token"));
		var issued = await admin.OkAsync("token", "issue", "-user", "alice", "-role", "contributor", "-label", "laptop");
		Assert.StartsWith("bst_", issued.Str("token"));

		var alice = await CloneAsync("alice", "alice", issued.Str("token"));
		var who = await alice.OkAsync("whoami");
		Assert.Equal("alice", who.Str("server_user"));
		Assert.Equal("contributor", who.Str("role"));
		Assert.False(who.Bool("shared_token"));
		var created = await alice.OkAsync("workspace", "create", "feature");
		Assert.Equal("alice", created.Str("owner"));

		// Alice's token in a clone that claims to be bob: whoami says so, and the server refuses its changes.
		var forger = await CloneAsync("forger", "bob", issued.Str("token"));
		Assert.Contains("user.id", (await forger.FailAsync("whoami")).Str("error"));
		Assert.Contains("user.id", (await forger.FailAsync("workspace", "create", "forged")).Str("error"));

		// Alice checks the workspace out in a second clone; bob, a contributor too, may not move it, and no folder is left.
		var laptop = await CloneAsync("laptop", "alice", issued.Str("token"));
		await laptop.OkAsync("workspace", "checkout", "feature");
		var bobs = await admin.OkAsync("token", "issue", "-user", "bob", "-role", "contributor");
		var bob = await CloneAsync("bob", "bob", bobs.Str("token"));
		Assert.Contains("alice", (await bob.FailAsync("workspace", "checkout", "feature")).Str("error"));
		Assert.False(Directory.Exists(bob.WorkspacePath("feature")));
		await admin.OkAsync("token", "revoke", bobs.Str("id"));

		// A contributor manages no tokens; the admin lists them (never their secrets) and revokes one.
		await alice.FailAsync("token", "list");
		var listed = await admin.OkAsync("token", "list");
		var entry = Assert.Single(listed.Tables("token"), token => token.Str("user") == "alice");
		Assert.Equal(("alice", "contributor", "live"), (entry.Str("user"), entry.Str("role"), entry.Str("status")));
		Assert.DoesNotContain(issued.Str("token"), listed.Dump());

		await admin.OkAsync("token", "revoke", issued.Str("id"));
		Assert.Contains("server.token", (await alice.FailAsync("workspace", "list")).Str("error"));
		Assert.Equal("revoked", Assert.Single((await admin.OkAsync("token", "list")).Tables("token"), token => token.Str("user") == "alice").Str("status"));
	}
}
