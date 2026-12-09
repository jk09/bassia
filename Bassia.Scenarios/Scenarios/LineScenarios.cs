namespace Bassia.Scenarios.Scenarios;

using Bassia.Scenarios.Harness;
using Xunit.Abstractions;

/// <summary>
/// Scenario: a team works on one subtree of the monorepo on a line - read-only access to the rest, landings into the
/// line instead of mainline, delivered to mainline in batches; mainline refuses the subtree from anyone else.
/// </summary>
[Trait("Scenario", "Lines")]
public sealed class LineScenarios(ITestOutputHelper output) : ScenarioTest(output)
{
	private static async Task SeedAsync(ScenarioClient client) => await client.LandFilesAsync("seed", "seed", new Dictionary<string, string?>
	{
		["README.md"] = "readme\n",
		["api/server.cs"] = "server\n",
		["api/routes.cs"] = "routes\n",
		["web/app.js"] = "app\n",
		["libs/shared/util.cs"] = "util\n"
	});

	[ScenarioFact]
	public async Task ReadOnlyRules_AreInTheFolder_ButMayNotChange()
	{
		var alice = await CloneAsync();
		await SeedAsync(alice);
		var created = await alice.OkAsync("workspace", "create", "api-fix", "-context", "api/,~*,~libs/shared/");
		Assert.Equal(["api/"], created.Strings("writable"));
		Assert.Equal(["~*", "~libs/shared/"], created.Strings("read_only"));
		Assert.True(alice.Exists("api-fix", "README.md"));
		Assert.True(alice.Exists("api-fix", "libs/shared/util.cs"));
		Assert.False(alice.Exists("api-fix", "web/app.js"));

		alice.Write("api-fix", "libs/shared/util.cs", "mine\n");
		var refused = await alice.FailAsync("workspace", "status", "api-fix");
		Assert.Contains("libs/shared/util.cs", refused.Str("error"));
		Assert.Contains("read-only", refused.Str("error"));

		alice.Write("api-fix", "libs/shared/util.cs", "util\n");
		alice.Write("api-fix", "api/server.cs", "server v2\n");
		Assert.Equal("landed", (await alice.OkAsync("workspace", "land", "api-fix")).Str("outcome"));
		Assert.Equal("server v2\n", await alice.CatAsync("api/server.cs"));
	}

	[ScenarioFact]
	public async Task ATeam_LandsIntoItsLine_AndTheLeadDeliversToMainlineInOneSeq()
	{
		var lead = await CloneAsync("lead");
		var dev = await CloneAsync("dev");
		await SeedAsync(lead);
		var line = await lead.OkAsync("line", "create", "api", "-context", "api/,~*", "-intent", "API team");
		Assert.Equal("line", line.Str("kind"));
		Assert.Equal(["api/"], line.Strings("owns"));
		var mainSeq = await dev.MainSeqAsync();

		foreach (var (name, file) in new[] { ("paging", "server.cs"), ("routes", "routes.cs") })
		{
			await dev.OkAsync("workspace", "create", name, "-on", "api", "-intent", $"{name} for the api");
			dev.Write(name, $"api/{file}", $"{name} v2\n");
			var landed = await dev.OkAsync("workspace", "land", name);
			Assert.Equal("line:api", landed.Str("target"));
		}

		// Mainline has not moved; the line holds both landings.
		Assert.Equal(mainSeq, await dev.MainSeqAsync());
		var shown = await dev.OkAsync("line", "show", "api");
		Assert.Equal(2L, shown.Table("line").Long("pending"));
		Assert.Equal(2, (await dev.OkAsync("line", "log", "api")).Tables("landing").Count(l => !l.Bool("delivered")));

		Assert.Equal("would-land", (await lead.OkAsync("line", "deliver", "api", "-check")).Str("outcome"));
		var delivered = await lead.OkAsync("line", "deliver", "api");
		Assert.Equal("mainline", delivered.Str("target"));
		Assert.Equal(mainSeq + 1, delivered.Long("seq"));
		Assert.Equal("paging v2\n", await dev.CatAsync("api/server.cs"));
		Assert.Equal("routes v2\n", await dev.CatAsync("api/routes.cs"));
		Assert.All((await dev.OkAsync("line", "log", "api")).Tables("landing"), l => Assert.True(l.Bool("delivered")));
		Assert.Equal(0L, (await dev.OkAsync("line", "show", "api")).Table("line").Long("pending"));
	}

	[ScenarioFact]
	public async Task MainlineRefusesTheLinesSubtree_FromAnyoneElse_UntilTheLineCloses()
	{
		var lead = await CloneAsync("lead");
		var other = await CloneAsync("other");
		await SeedAsync(lead);
		await lead.OkAsync("line", "create", "api", "-context", "api/,~*");
		await lead.FailAsync("line", "create", "api-too", "-context", "api/server.cs");

		await other.OkAsync("workspace", "create", "outsider");
		other.Write("outsider", "api/server.cs", "not yours\n");
		var refused = await other.FailAsync("workspace", "land", "outsider");
		Assert.Equal("rejected", refused.Str("outcome"));

		// Outside the subtree mainline is open as before.
		await other.OkAsync("workspace", "create", "web-fix");
		other.Write("web-fix", "web/app.js", "app v2\n");
		Assert.Equal("landed", (await other.OkAsync("workspace", "land", "web-fix")).Str("outcome"));

		await lead.OkAsync("line", "close", "api");
		Assert.Empty((await other.OkAsync("line", "list")).Tables("line"));
		Assert.Equal("landed", (await other.OkAsync("workspace", "land", "outsider")).Str("outcome"));
		Assert.Equal("not yours\n", await other.CatAsync("api/server.cs"));
	}

	[ScenarioFact]
	public async Task TheOverlapsReport_ListsEverySpec_AndWhereTheyCollide()
	{
		var lead = await CloneAsync("lead");
		await SeedAsync(lead);
		await lead.OkAsync("line", "create", "api", "-context", "api/,~*,~libs/shared/");
		await lead.OkAsync("workspace", "create", "outsider", "-context", "api/server.cs,web/");
		await lead.OkAsync("workspace", "create", "libs-fix", "-context", "libs/");

		var report = await lead.OkAsync("workspace", "overlaps", "-path", "libs/shared/util.cs");
		var api = Assert.Single(report.Tables("context"), c => c.Str("name") == "api");
		Assert.Equal("line", api.Str("kind"));
		Assert.Equal(["api/"], api.Strings("writable"));
		Assert.Equal(["~*", "~libs/shared/"], api.Strings("read_only"));
		Assert.Equal(2L, api.Long("writable_files"));

		var overlaps = report.Tables("overlap");
		var blocked = Assert.Single(overlaps, o => o.Str("kind") == "blocked");
		Assert.Equal(["api/server.cs"], blocked.Strings("both_write_examples"));
		Assert.Contains(overlaps, o => o.Str("kind") == "read" && new[] { o.Str("a"), o.Str("b") }.Order().SequenceEqual(["api", "libs-fix"]));

		var access = report.Tables("access");
		Assert.Equal([("libs-fix", "write"), ("api", "read")], access.Select(a => (a.Str("name"), a.Str("access"))));
	}
}
