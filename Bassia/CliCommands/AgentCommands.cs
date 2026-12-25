namespace Bassia.CliCommands;

using System.Diagnostics;
using Bassia.Agents;
using Bassia.Cli;
using Bassia.Core.Model;
using Bassia.Core.Version;
using static Bassia.CliCommands.Results;

/// <summary><c>bassia agent ...</c>: agentic runs, each in a workspace of its own.</summary>
internal static class AgentCommands
{
	private static AgentRunOptions Options(Invocation invocation, Monorepo monorepo)
	{
		var prompt = invocation.Get("prompt");
		var command = invocation.Get("run");
		if ((prompt is null) == (command is null))
		{
			throw invocation.Usage("Give exactly one of -prompt <text> and -run <command...>.");
		}

		return new AgentRunOptions(prompt, command, invocation.Get("workspace"), invocation.Get("name"), invocation.Get("on"), invocation.Get("model"),
			invocation.Has("land"), invocation.Has("keep"), invocation.List("lease"), TimeSpan.FromSeconds(invocation.Int("lease-wait", 0, 0)), invocation.Get("run-id"),
			Context: invocation.Has("context") ? invocation.List("context") : null, Materialize: invocation.Get("materialize"));
	}

	public static async Task<int> StartAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var options = Options(invocation, monorepo);
		if (invocation.Has("detach"))
		{
			var arguments = ForwardedArguments(invocation);
			var (runId, workspace) = await runner.StartDetachedAsync(options, arguments);
			var data = await WorkspaceAsync(monorepo.Repo, workspace);
			data["run_id"] = runId;
			data["log"] = runner.LogFile(runId);
			return Ok(invocation, $"Started run {runId} in workspace '{workspace.Name}' in the background. Follow it with 'bassia agent logs {runId}', wait with 'bassia agent wait {runId}'.", data);
		}

		var background = invocation.Has("background");
		var result = await runner.RunAsync(options, background ? null : Console.WriteLine);
		var outcome = await WorkspaceAsync(monorepo.Repo, result.Workspace);
		outcome["run_id"] = result.RunId;
		outcome["changed"] = result.Changes.Select(change => change.Path).ToList();
		outcome["log"] = result.LogFile;
		if (result.Land is { } land)
		{
			outcome["land"] = Land(land);
		}

		var message = $"Run {result.RunId} {result.Run.Status}{(result.Run.ExitCode is { } exit ? $" (exit code {exit})" : "")} in workspace '{result.Workspace.Name}': " +
			$"{result.Changes.Count} path(s) changed." + (result.Land is { } landed ? $" Landing: {landed.Message}" : options.Land ? "" : $" 'bassia workspace check {result.Workspace.Name}' tells whether it can land.");
		return result.Run.Status == RunStatus.Succeeded && (result.Land is null || LandOutcome.IsSuccess(result.Land.Outcome))
			? Ok(invocation, message, outcome)
			: Fail(invocation, message, outcome);
	}

	/// <summary>The switches a detached run passes to its background process.</summary>
	private static List<string> ForwardedArguments(Invocation invocation)
	{
		var args = new List<string> { "-background" };
		foreach (var name in new[] { "name", "on", "model", "lease-wait" })
		{
			if (invocation.Get(name) is { } value)
			{
				args.AddRange(["-" + name, value]);
			}
		}

		foreach (var flag in new[] { "land", "keep" })
		{
			if (invocation.Has(flag))
			{
				args.Add("-" + flag);
			}
		}

		if (invocation.List("lease") is { Count: > 0 } leases)
		{
			args.AddRange(["-lease", string.Join(',', leases)]);
		}

		if (invocation.List("context") is { Count: > 0 } context)
		{
			args.AddRange(["-context", string.Join(',', context)]);
		}

		if (invocation.Get("materialize") is { } materialize)
		{
			args.AddRange(["-materialize", materialize]);
		}

		if (invocation.Get("prompt") is { } prompt)
		{
			args.AddRange(["-prompt", prompt]);
		}
		else
		{
			args.AddRange(["-run", invocation.Require("run")]);
		}

		return args;
	}

	public static async Task<int> ListAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var status = invocation.Get("status")?.ToLowerInvariant();
		if (status is not (null or RunStatus.Running or RunStatus.Succeeded or RunStatus.Failed or RunStatus.Stopped or "lost"))
		{
			throw invocation.Usage($"-status is running, succeeded, failed, stopped or lost, not '{status}'.");
		}

		var runs = (await runner.ListAsync()).Where(state => status is null || RunState(state.Record.Run!) == status).ToList();
		return Ok(invocation, $"{runs.Count} run(s){(status is null ? "" : $" {status}")}, newest first.", new Dictionary<string, object?>
		{
			["table"] = Table(["RUN", "STATUS", "WORKSPACE", "STARTED", "ELAPSED", "LANDED", "TASK"], runs.Select(state =>
			{
				var run = state.Record.Run!;
				return (IReadOnlyList<string>)
				[
					run.RunId, RunState(run), state.Name, Time(run.Started), AsciiTable.Elapsed((run.Finished ?? DateTimeOffset.UtcNow) - run.Started),
					state.Record.LastLand?.Outcome ?? "-", Short(run.Prompt ?? run.Command, 50)
				];
			})),
			["run"] = Tables(runs, state =>
			{
				var data = Run(state.Record.Run!);
				data["workspace"] = state.Name;
				data["workspace_status"] = state.Record.Status;
				return data;
			})
		});
	}

	private static string RunState(RunRecord run) => run.Status == RunStatus.Running && !AgentRunner.IsAlive(run) ? "lost" : run.Status;

	public static async Task<int> ShowAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var state = await new AgentRunner(monorepo).FindAsync(invocation.Require("id"));
		var data = await WorkspaceAsync(monorepo.Repo, state);
		var run = state.Record.Run!;
		return Ok(invocation, $"Run {run.RunId} is {RunState(run)} in workspace '{state.Name}' ({state.Record.Status}).{(run.LastLine is { Length: > 0 } line ? $" Last output: {line}" : "")}", data);
	}

	public static async Task<int> LogsAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var state = await runner.FindAsync(invocation.Require("id"));
		var text = await runner.ReadLogAsync(state.Record.Run!);
		var lines = text.Split('\n');
		if (invocation.Get("tail") is not null)
		{
			lines = lines.TakeLast(invocation.Int("tail", 20, 1)).ToArray();
		}

		return Ok(invocation, $"Output of run {state.Record.Run!.RunId} ({RunState(state.Record.Run!)}).", new Dictionary<string, object?>
		{
			["run_id"] = state.Record.Run!.RunId,
			["status"] = RunState(state.Record.Run!),
			["output"] = new TomlText(string.Join('\n', lines).TrimEnd('\n') is { Length: > 0 } output ? output : "(no output yet)")
		});
	}

	public static async Task<int> WaitAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var timeout = TimeSpan.FromSeconds(invocation.Int("timeout", 3600, 1));
		var clock = Stopwatch.StartNew();
		var state = await runner.FindAsync(invocation.Require("id"));
		// Until the run's process exits: it records the run as done before it lands (-land).
		while ((AgentRunner.IsAlive(state.Record.Run!) || AgentRunner.IsFinishing(state.Record.Run!)) && clock.Elapsed < timeout)
		{
			await Task.Delay(500);
			state = (await monorepo.Repo.FindWorkspaceAsync(state.Id))!;
		}

		var run = state.Record.Run!;
		var data = await WorkspaceAsync(monorepo.Repo, state);
		if (run.Status == RunStatus.Running)
		{
			return AgentRunner.IsAlive(run)
				? Fail(invocation, $"Run {run.RunId} is still running after {timeout.TotalSeconds:0} s.", data)
				: Fail(invocation, $"Run {run.RunId} was lost: its process ended without recording a result.", data);
		}

		return run.Status == RunStatus.Succeeded
			? Ok(invocation, $"Run {run.RunId} succeeded in workspace '{state.Name}'{(state.Record.LastLand is { } land ? $"; landing: {land.Outcome}" : "")}.", data)
			: Fail(invocation, $"Run {run.RunId} {run.Status}{(run.ExitCode is { } exit ? $" (exit code {exit})" : "")}.", data);
	}

	public static async Task<int> StopAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var state = await runner.FindAsync(invocation.Require("id"));
		var run = state.Record.Run!;
		if (!AgentRunner.IsAlive(run))
		{
			return Ok(invocation, $"Run {run.RunId} is not running ({RunState(run)}).");
		}

		if (run.Host != Environment.MachineName)
		{
			return Fail(invocation, $"Run {run.RunId} runs on '{run.Host}'; stop it there.");
		}

		Directory.CreateDirectory(monorepo.RunsDir);
		await File.WriteAllTextAsync(runner.StopFile(run.RunId), "stop");
		return Ok(invocation, $"Asked run {run.RunId} to stop; its agent is ended and what it changed is snapshotted.");
	}

	/// <summary>Rebase-by-replay: the same task, on mainline's head, in a new workspace that keeps the change's ChangeId.</summary>
	public static async Task<int> ReplayAsync(Invocation invocation)
	{
		using var monorepo = Monorepo.Current();
		var runner = new AgentRunner(monorepo);
		var reference = invocation.Require("id");
		WorkspaceState original;
		try
		{
			original = await runner.FindAsync(reference);
		}
		catch (MonorepoException)
		{
			original = await monorepo.Repo.ResolveWorkspaceAsync(reference);
		}

		var working = await monorepo.Repo.Objects.ReadCommitAsync(original.Record.Working);
		if (working.Recipe is not { } recipe || (recipe.Prompt is null && recipe.Command is null))
		{
			return Fail(invocation, $"Workspace '{original.Name}' has no replay recipe (it was not made by 'bassia agent start'); sync it and resolve by hand.");
		}

		var name = await monorepo.Repo.FreeWorkspaceNameAsync($"{original.Name.Split("-replay")[0]}-replay{DateTimeOffset.UtcNow:HHmmss}");
		var options = new AgentRunOptions(recipe.Prompt, recipe.Command, null, name, null, recipe.Model, invocation.Has("land"), false, invocation.List("lease"),
			TimeSpan.FromSeconds(invocation.Int("lease-wait", 0, 0)), invocation.Get("run-id"), ReplayOf: original.Id, ChangeId: working.ChangeId,
			// A replay contains what the original contained, unless told otherwise.
			Context: invocation.Has("context") ? invocation.List("context") : null, Materialize: invocation.Get("materialize"));
		runner.CheckAgent(options);
		await monorepo.Workspaces.Service.SetStatusAsync(original.Id, WorkspaceStatus.Replaced, "replaced by a replay", monorepo.User);
		var result = await runner.RunAsync(options, Console.WriteLine);
		var data = await WorkspaceAsync(monorepo.Repo, result.Workspace);
		data["run_id"] = result.RunId;
		data["replay_of"] = original.Name;
		if (result.Land is { } land)
		{
			data["land"] = Land(land);
		}

		var message = $"Replayed '{original.Name}' as '{result.Workspace.Name}' on seq {result.Workspace.Record.BaseSeq} (same change {working.ChangeId.Short}): run {result.Run.Status}." +
			(result.Land is { } landed ? $" Landing: {landed.Message}" : "");
		return result.Run.Status == RunStatus.Succeeded && (result.Land is null || LandOutcome.IsSuccess(result.Land.Outcome)) ? Ok(invocation, message, data) : Fail(invocation, message, data);
	}

	public const string JobServerVariable = "BASSIA_JOB_SERVER";
	public const string JobTokenVariable = "BASSIA_JOB_TOKEN";
	public const string JobArgsVariable = "BASSIA_JOB_ARGS";
	public const string JobDirVariable = "BASSIA_JOB_DIR";

	/// <summary>
	/// A run in a container (a cloud job started by Bassia Studio): clones the server named in the environment into a
	/// fresh folder, then runs the <c>agent start</c> or <c>agent replay</c> command given as a JSON array. A failure
	/// before the run starts is reported to the starter, so it never waits for a run that will not come.
	/// </summary>
	public static async Task<int> JobAsync(Invocation invocation)
	{
		var server = invocation.Get("from") ?? Environment.GetEnvironmentVariable(JobServerVariable);
		var token = invocation.Get("token") ?? Environment.GetEnvironmentVariable(JobTokenVariable);
		var json = Environment.GetEnvironmentVariable(JobArgsVariable);
		if (server is null || json is null)
		{
			return Fail(invocation, $"A job needs {JobServerVariable} (or -from) and {JobArgsVariable} (a JSON array: agent start|replay and its switches).");
		}

		var args = System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [];
		if (args.Length < 2 || args[0] != "agent" || args[1] is not ("start" or "replay"))
		{
			return Fail(invocation, $"{JobArgsVariable} must start with \"agent\", \"start\" or \"replay\".");
		}

		var runId = args.SkipWhile(arg => arg != "-run-id").Skip(1).FirstOrDefault() ?? AgentRunner.NewRunId();
		var root = invocation.Get("path") ?? Environment.GetEnvironmentVariable(JobDirVariable) ?? Path.Combine(Path.GetTempPath(), "bassia-job-" + runId);
		var clone = Path.Combine(root, "clone");
		string? failure = null;
		var error = ProgramCli.ErrorSink.Value = new System.Runtime.CompilerServices.StrongBox<string?>();
		var exit = 1;
		try
		{
			Directory.CreateDirectory(root);
			using (await Monorepo.CloneAsync(server, clone, token))
			{
			}

			exit = await ProgramCli.RunAsync(["-C", clone, .. args, .. args.Contains("-run-id") ? Array.Empty<string>() : ["-run-id", runId]]);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			failure = ex.Message;
		}

		if (failure is not null || exit != 0)
		{
			// The run may have reported its own end; a second, final report only adds why the job failed.
			await using var reporter = Agents.RunReporter.FromEnvironment(runId);
			if (reporter is not null)
			{
				await reporter.FinishAsync(null, exit == 0 ? RunStatus.Failed : "job-failed", failure ?? error.Value ?? $"The job's bassia command exited with {exit}.");
			}
		}

		return failure is null ? exit : Fail(invocation, failure);
	}
}
