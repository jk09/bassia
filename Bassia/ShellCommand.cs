namespace Bassia;

using System.Diagnostics;

/// <summary>
/// Runs a user-supplied command line through the platform shell (<c>cmd.exe</c> / <c>sh</c>): the agent command of a
/// run and the resolver command of a semantic merge. Both are one shell line, so they may use pipes, <c>&amp;&amp;</c>
/// and quoting exactly as the user typed them.
/// </summary>
internal static class ShellCommand
{
	private const string ShellSyntax = "$`\"'|&;()<>=*?{}[]~#!%^";

	/// <summary>
	/// The program <paramref name="command"/> starts, when the shell would not find it; null when it would, or when that
	/// cannot be told from the first word (a path, a variable, quotes or other shell syntax).
	/// </summary>
	public static string? MissingProgram(string command)
	{
		var line = command.Trim();
		var quoted = line.Length > 1 && line[0] == '"' && line.IndexOf('"', 1) > 0;
		var program = quoted ? line[1..line.IndexOf('"', 1)] : line.Split(' ', '\t')[0];
		if (Path.IsPathFullyQualified(program) && program.IndexOfAny(quoted ? ['$', '`', '%'] : ShellSyntax.ToCharArray()) < 0 && (quoted || OperatingSystem.IsWindows() || !program.Contains('\\')))
		{
			var endings = OperatingSystem.IsWindows() ? new[] { "", ".exe", ".cmd", ".bat", ".com" } : [""];
			return endings.Any(ending => File.Exists(program + ending) && IsExecutable(program + ending)) ? null : program;
		}

		if (program.Length == 0 || program.IndexOfAny(ShellSyntax.ToCharArray()) >= 0 || program.Contains('/') || program.Contains('\\'))
		{
			return null;
		}

		// The shell itself knows: programs on the PATH, and its builtins.
		var windows = OperatingSystem.IsWindows();
		var probe = new ProcessStartInfo
		{
			FileName = windows ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe" : "/bin/sh",
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};
		if (windows)
		{
			// 'help' knows cmd's builtins, 'where' the PATH with its extensions.
			probe.Arguments = $"/d /s /c \"where {program} >nul 2>nul || help {program} | findstr /b /i /c:\"{program}\" >nul 2>nul\"";
		}
		else
		{
			probe.ArgumentList.Add("-c");
			probe.ArgumentList.Add("command -v -- \"$0\" >/dev/null 2>&1");
			probe.ArgumentList.Add(program);
		}

		using var process = Process.Start(probe);
		if (process is null)
		{
			return null;
		}

		process.WaitForExit();
		return process.ExitCode == 0 ? null : program;
	}

	/// <summary>
	/// Runs <paramref name="command"/> in <paramref name="workingDirectory"/> and returns its exit code, or <c>null</c>
	/// when <paramref name="cancellation"/> fired and the process tree was killed. Without <paramref name="onOutput"/>
	/// the process inherits this console; with one, stdout and stderr are redirected and delivered line by line.
	/// <paramref name="standardInput"/>, when given, is written to the process's stdin, which is then closed.
	/// <paramref name="onError"/>, when given, receives stderr apart from stdout.
	/// </summary>
	public static async Task<int?> RunAsync(
		string command,
		string workingDirectory,
		IReadOnlyDictionary<string, string> environment,
		string? standardInput,
		Action<string>? onOutput,
		CancellationToken cancellation,
		Action<string>? onError = null)
	{
		var startInfo = new ProcessStartInfo
		{
			WorkingDirectory = workingDirectory,
			UseShellExecute = false
		};

		if (OperatingSystem.IsWindows())
		{
			startInfo.FileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
			// /s keeps the quoted command intact; cmd strips only the outer quotes.
			startInfo.Arguments = $"/d /s /c \"{command}\"";
		}
		else
		{
			startInfo.FileName = "/bin/sh";
			startInfo.ArgumentList.Add("-c");
			startInfo.ArgumentList.Add(command);
		}

		foreach (var (name, value) in environment)
		{
			startInfo.Environment[name] = value;
		}

		if (onOutput is not null)
		{
			startInfo.RedirectStandardOutput = true;
			startInfo.RedirectStandardError = true;
		}

		startInfo.RedirectStandardInput = standardInput is not null;

		using var process = Process.Start(startInfo)
			?? throw new IOException($"Could not start the command '{command}'.");

		if (onOutput is not null)
		{
			process.OutputDataReceived += (_, args) => Deliver(args.Data);
			process.ErrorDataReceived += (_, args) =>
			{
				if (onError is null)
				{
					Deliver(args.Data);
				}
				else if (args.Data is not null)
				{
					onError(args.Data);
				}
			};
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
		}

		// Written alongside the wait rather than before it: a command that never reads its stdin would otherwise
		// block the writer on a full pipe forever.
		var writing = standardInput is null ? Task.CompletedTask : WriteInputAsync(process, standardInput);

		try
		{
			await process.WaitForExitAsync(cancellation);
			await writing;
		}
		catch (OperationCanceledException)
		{
			// The command runs under a shell, so the real worker is a grandchild: only killing the whole tree
			// actually stops it. Then wait unconditionally, so the working directory is quiescent before the caller
			// inspects or discards it.
			try
			{
				process.Kill(entireProcessTree: true);
			}
			catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
			{
				// It exited between the cancellation and the kill; nothing left to stop.
			}

			await process.WaitForExitAsync(CancellationToken.None);
			await writing;
			return null;
		}

		return process.ExitCode;

		void Deliver(string? line)
		{
			if (line is not null)
			{
				onOutput(line);
			}
		}
	}

	private static bool IsExecutable(string file) => OperatingSystem.IsWindows()
		|| (File.GetUnixFileMode(file) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;

	private static async Task WriteInputAsync(Process process, string input)
	{
		try
		{
			await process.StandardInput.WriteAsync(input);
			process.StandardInput.Close();
		}
		catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// The command exited (or closed its stdin) without reading all of it; its exit code tells the rest.
		}
	}
}
