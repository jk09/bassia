namespace Bassia.CliCommands;

using Bassia.Cli;
using Bassia.Core.Model;
using Bassia.Core.Version;
using Bassia.Core.Workspaces;
using static Bassia.CliCommands.Results;

/// <summary>
/// <c>bassia line ...</c> (bassia-f4e993e8): subtree lines. A line owns the writable part of its context-spec; workspaces
/// stacked on it (<c>-on &lt;line&gt;</c>) land into it instead of mainline, and the line delivers them to mainline in batches.
/// </summary>
internal static class LineCommands
{
	public static async Task<int> CreateAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var name = invocation.Require("name");
		if (!invocation.Has("context"))
		{
			return Fail(invocation, "Give the line's subtree with -context, e.g. -context \"api/,~*\" (api/ writable, the top-level files read-only) or -context @profile.");
		}

		var context = await monorepo.ExpandContextAsync(invocation.List("context"));
		var line = await monorepo.Lines.CreateAsync(name, monorepo.User, context, invocation.Get("intent") ?? "");
		var data = await LineAsync(monorepo, line);
		return Ok(invocation, $"Created line '{name}' on mainline seq {line.Record.BaseSeq}, owning {string.Join(",", context.WritablePatterns)}. " +
			$"Work on it with 'bassia workspace create <name> -on {name}' or 'bassia agent start -on {name} ...'; 'bassia line deliver {name}' lands its work on mainline.", data);
	}

	public static async Task<int> ListAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var lines = await monorepo.Lines.ListAsync();
		var rows = new List<Dictionary<string, object?>>();
		foreach (var line in lines)
		{
			rows.Add(await LineAsync(monorepo, line));
		}

		return Ok(invocation, lines.Count == 0 ? "No open lines." : $"{lines.Count} open line(s).", new Dictionary<string, object?>
		{
			["table"] = Table(["LINE", "OWNS", "READ-ONLY", "BASE", "LINE SEQ", "PENDING", "WORKSPACES", "LAST DELIVERY"], rows.Select(row => (IReadOnlyList<string>)
			[
				(string)row["name"]!, string.Join(",", (List<string>)row["owns"]!), string.Join(",", (List<string>)row["read_only"]!),
				row["base_seq"]!.ToString()!, ((Dictionary<string, object?>)row["line"]!)["line_seq"]!.ToString()!,
				((Dictionary<string, object?>)row["line"]!)["pending"]!.ToString()!, row["workspaces"]!.ToString()!,
				((Dictionary<string, object?>)row["line"]!)["last_delivery_seq"]?.ToString() ?? "-"
			])),
			["line"] = rows.Cast<IReadOnlyDictionary<string, object?>>().ToList()
		});
	}

	public static async Task<int> ShowAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var line = await monorepo.Lines.ResolveAsync(invocation.Require("line"));
		var data = await LineAsync(monorepo, line);
		var members = await monorepo.Lines.MembersAsync(line);
		data["workspace"] = members.Select(member => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
		{
			["id"] = member.Id,
			["name"] = member.Name,
			["status"] = member.Status,
			["owner"] = member.Owner
		}).ToList();
		var state = line.Record.Line!;
		return Ok(invocation, $"Line '{line.Name}' owns {string.Join(",", (List<string>)data["owns"]!)}: {state.Seq} landing(s), {state.Pending.Count} waiting for delivery, " +
			$"{members.Count} open workspace(s) on it.{(state.LastError is null ? "" : $" Last delivery failed: {state.LastError}")}", data);
	}

	public static async Task<int> LogAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var line = await monorepo.Lines.ResolveAsync(invocation.Require("line"));
		var log = await monorepo.Lines.LogAsync(line, invocation.Int("limit", 50, 1));
		return Ok(invocation, $"{log.Count} landing(s) into line '{line.Name}', newest first.", new Dictionary<string, object?>
		{
			["table"] = Table(["LINE SEQ", "COMMIT", "CHANGE", "TIME", "AUTHOR", "PATHS", "DELIVERED", "INTENT"], log.Select(entry => (IReadOnlyList<string>)
			[
				entry.LineSeq.ToString(), entry.Commit.Short, entry.Landed.ChangeId.Short, Time(entry.Landed.Time), entry.Landed.Author.ToString(),
				entry.Paths.Count.ToString(), entry.Delivered ? "yes" : "no", Short(string.IsNullOrWhiteSpace(entry.Landed.Intent) ? "(no intent)" : entry.Landed.Intent, 50)
			])),
			["landing"] = log.Select(entry => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
			{
				["line_seq"] = entry.LineSeq,
				["commit"] = entry.Commit.Hex,
				["change_id"] = entry.Landed.ChangeId.Hex,
				["time"] = Time(entry.Landed.Time),
				["author"] = entry.Landed.Author.ToString(),
				["intent"] = entry.Landed.Intent,
				["delivered"] = entry.Delivered,
				["paths"] = entry.Paths.ToList()
			}).ToList()
		});
	}

	public static async Task<int> DeliverAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var line = await monorepo.Lines.ResolveAsync(invocation.Require("line"));
		var result = await monorepo.Delivery.DeliverAsync(line.Id, monorepo.User, invocation.Has("check"), WorkspaceCommands.LeaseTokens(invocation));
		var data = Land(result);
		data["line"] = line.Name;
		return LandOutcome.IsSuccess(result.Outcome) ? Ok(invocation, result.Message, data) : Fail(invocation, result.Message, data);
	}

	public static async Task<int> SyncAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var line = await monorepo.Lines.ResolveAsync(invocation.Require("line"));
		var result = await new WorkspaceService(monorepo.Repo).SyncAsync(line.Id, null, monorepo.User);
		var data = await LineAsync(monorepo, result.Workspace);
		data["moved"] = result.Moved;
		data["from_seq"] = result.FromSeq;
		data["to_seq"] = result.ToSeq;
		data["conflicts"] = result.Conflicts.ToList();
		return result.Conflicts.Count == 0
			? Ok(invocation, result.Moved
				? $"Line '{line.Name}' now reads mainline seq {result.ToSeq} (was seq {result.FromSeq}); workspaces on it see that on their next sync."
				: $"Line '{line.Name}' already reads mainline's head (seq {result.ToSeq}).", data)
			: Fail(invocation, $"Line '{line.Name}' synced onto seq {result.ToSeq} with {result.Conflicts.Count} conflict(s): {string.Join(", ", result.Conflicts)}.", data);
	}

	public static async Task<int> CloseAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var closed = await monorepo.Lines.CloseAsync(invocation.Require("line"), invocation.Has("abandon"), monorepo.User);
		return Ok(invocation, $"Line '{closed.Name}' is {closed.Record.Status}; its subtree is open to every workspace again.", await LineAsync(monorepo, closed));
	}

	/// <summary>A line as results report it: its workspace record, what it owns and reads, and how many open workspaces are on it.</summary>
	private static async Task<Dictionary<string, object?>> LineAsync(Monorepo monorepo, WorkspaceState line)
	{
		var data = await WorkspaceAsync(monorepo.Repo, line);
		var spec = ContextSpec.Of(line.Record.Context);
		data["owns"] = spec.WritablePatterns.ToList();
		data["read_only"] = spec.ReadOnlyPatterns.ToList();
		data["workspaces"] = (await monorepo.Lines.MembersAsync(line)).Count;
		return data;
	}
}
