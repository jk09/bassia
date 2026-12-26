namespace Bassia.Interop;

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Core.Workspaces;

/// <summary>A git command that failed, or git that is not installed.</summary>
internal sealed class GitException(string message) : Exception(message);

/// <summary>Runs the installed <c>git</c>: Git is an import and export format at the edge, never part of the core.</summary>
internal static class GitProcess
{
	public static async Task<byte[]> RunAsync(string? directory, IReadOnlyList<string> args, byte[]? input = null, CancellationToken ct = default)
	{
		var start = new ProcessStartInfo("git")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			RedirectStandardInput = input is not null,
			UseShellExecute = false
		};
		if (directory is not null)
		{
			start.ArgumentList.Add("-C");
			start.ArgumentList.Add(directory);
		}

		foreach (var arg in args)
		{
			start.ArgumentList.Add(arg);
		}

		start.Environment["GIT_TERMINAL_PROMPT"] = "0";
		Process process;
		try
		{
			process = Process.Start(start) ?? throw new GitException("git did not start.");
		}
		catch (Win32Exception)
		{
			throw new GitException("git was not found. Install git and make sure it is on PATH: import and export use it.");
		}

		using (process)
		{
			var output = new MemoryStream();
			var copy = process.StandardOutput.BaseStream.CopyToAsync(output, ct);
			var error = process.StandardError.ReadToEndAsync(ct);
			if (input is not null)
			{
				await process.StandardInput.BaseStream.WriteAsync(input, ct);
				process.StandardInput.Close();
			}

			await copy;
			await process.WaitForExitAsync(ct);
			if (process.ExitCode != 0)
			{
				throw new GitException($"git {string.Join(' ', args.Take(3))} failed: {(await error).Trim()}");
			}

			return output.ToArray();
		}
	}

	public static async Task<string> TextAsync(string? directory, params string[] args) =>
		Encoding.UTF8.GetString(await RunAsync(directory, args)).TrimEnd('\n');
}

/// <summary>Reads git objects through one long-lived <c>git cat-file --batch</c>.</summary>
internal sealed class GitObjectReader : IAsyncDisposable
{
	private readonly Process process;

	public GitObjectReader(string gitDir)
	{
		var start = new ProcessStartInfo("git") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
		foreach (var arg in new[] { "-C", gitDir, "cat-file", "--batch" })
		{
			start.ArgumentList.Add(arg);
		}

		process = Process.Start(start)!;
	}

	public async Task<byte[]> ReadAsync(string sha, CancellationToken ct = default)
	{
		await process.StandardInput.WriteAsync(sha + "\n");
		await process.StandardInput.FlushAsync(ct);
		var stream = process.StandardOutput.BaseStream;
		var header = new StringBuilder();
		while (true)
		{
			var b = stream.ReadByte();
			if (b < 0)
			{
				throw new GitException("git cat-file ended early.");
			}

			if (b == '\n')
			{
				break;
			}

			header.Append((char)b);
		}

		var parts = header.ToString().Split(' ');
		if (parts.Length < 3)
		{
			throw new GitException($"git cannot read object {sha}: {header}");
		}

		var size = int.Parse(parts[2], CultureInfo.InvariantCulture);
		var buffer = new byte[size];
		await stream.ReadExactlyAsync(buffer, ct);
		stream.ReadByte();
		return buffer;
	}

	public async ValueTask DisposeAsync()
	{
		process.StandardInput.Close();
		await process.WaitForExitAsync();
		process.Dispose();
	}
}

/// <summary>One repository to import: where it is, and the top-level folder it goes into.</summary>
internal sealed record GitSource(string Url, string Prefix);

/// <summary>What an import did, per repository.</summary>
internal sealed record ImportReport(string Url, string Prefix, int Commits, int Files, long Bytes, IReadOnlyList<string> Skipped);

/// <summary>
/// Imports git repositories into the monorepo, each under its own top-level folder: as one baseline commit each, or
/// with their first-parent history interleaved by commit time. Every imported commit lands through the normal landing
/// path from an import workspace, so it gets the same checks as any agent's work.
/// </summary>
internal sealed class GitImporter(Monorepo monorepo)
{
	private readonly Dictionary<string, Leaf> blobs = new(StringComparer.Ordinal);

	public Action<string>? Progress { get; init; }

	private sealed record GitCommit(GitSource Source, string GitDir, string Sha, long Time, string Author, string Message);

	private sealed record GitEntry(string Mode, string Sha, string Path);

	public async Task<IReadOnlyList<ImportReport>> ImportAsync(IReadOnlyList<GitSource> sources, bool history, int limit, CancellationToken ct = default)
	{
		var main = await monorepo.Repo.GetMainAsync(ct);
		foreach (var source in sources)
		{
			if (await monorepo.Repo.Trees.GetAsync(main.Tree, source.Prefix, ct) is not null)
			{
				throw new MonorepoException($"'{source.Prefix}' already exists on mainline; import into another folder with -prefix.");
			}
		}

		var empty = await monorepo.Repo.Objects.WriteContentAsync(ReadOnlyMemory<byte>.Empty.ToArray(), false, ct);
		var planned = await monorepo.Repo.Trees.EditAsync(main.Tree, sources.Select(source => new PathChange(PathNames.Join(source.Prefix, "x"), empty)), ct);
		if (await TreeNames.ProblemsAsync(monorepo.Repo.Objects, planned, main.Tree, ct) is { Count: > 0 } clashes)
		{
			throw new MonorepoException($"Not every machine can hold the folders to import into: {TreeNames.Describe(clashes)}. Nothing was imported; give other folders with -prefix.");
		}

		var scratch = Directory.CreateTempSubdirectory("bassia-import-").FullName;
		try
		{
			var commits = new List<GitCommit>();
			var reports = new Dictionary<GitSource, (int Commits, HashSet<string> Files, long Bytes, List<string> Skipped)>();
			foreach (var source in sources)
			{
				var gitDir = Path.Combine(scratch, Guid.NewGuid().ToString("N")[..8] + ".git");
				Progress?.Invoke($"fetching {source.Url}");
				await GitProcess.RunAsync(null, ["clone", "--bare", "--quiet", "--single-branch", "--no-tags", source.Url, gitDir], null, ct);
				if (await GitExporter.TryTextAsync(gitDir, "rev-parse", "--verify", "--quiet", "HEAD^{commit}") is null)
				{
					throw new MonorepoException($"'{source.Url}' has no commits to import.");
				}

				var revList = history
					? await GitProcess.TextAsync(gitDir, "rev-list", "--first-parent", $"--max-count={limit}", "--format=%H %ct %an%x00%B%x01", "HEAD")
					: await GitProcess.TextAsync(gitDir, "log", "-1", "--format=commit %H\n%H %ct %an%x00%B%x01", "HEAD");
				var found = ParseRevList(source, gitDir, revList);
				if (found.Count == 0)
				{
					throw new MonorepoException($"'{source.Url}' has no commits to import.");
				}

				commits.AddRange(found);
				reports[source] = (0, new HashSet<string>(StringComparer.Ordinal), 0, []);
			}

			// One timeline across repositories: oldest first, a repository's own order kept on equal times.
			commits = commits.Select((commit, index) => (commit, index)).OrderBy(item => item.commit.Time).ThenBy(item => item.index).Select(item => item.commit).ToList();
			var name = await monorepo.Repo.FreeWorkspaceNameAsync("import-" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture), ct);
			// Before anything lands: an import that stopped half-way could not be continued.
			var incoming = sources.ToDictionary(source => source, _ => new HashSet<string>(StringComparer.Ordinal));
			foreach (var commit in commits)
			{
				var files = (await ListTreeAsync(commit.GitDir, commit.Sha, [], ct)).Keys;
				incoming[commit.Source].UnionWith(files);
				var names = TreeNames.ProblemsOf(files);
				if (names.Count > 0)
				{
					throw new MonorepoException($"Commit {commit.Sha[..10]} of {commit.Source.Url} has {names.Count} path(s) that not every machine can hold: {TreeNames.Describe(names)}. Nothing was imported. " +
						(history ? "Import only its newest commit (without -history) or fewer commits (-limit <n>), or rename them in git first." : "Rename them in git first."));
				}
			}

			var paths = incoming.SelectMany(item => item.Value.Select(path => PathNames.Join(item.Key.Prefix, path))).Order(StringComparer.Ordinal).ToList();
			if (await new LineService(monorepo.Repo).OwnedAsync(paths, ct: ct) is { Count: > 0 } owned)
			{
				var lines = owned.Select(path => $"'{path.Line.Name}'").Distinct().ToList();
				throw new MonorepoException($"Open line{(lines.Count == 1 ? "" : "s")} {string.Join(", ", lines)} own{(lines.Count == 1 ? "s" : "")} {owned.Count} path(s) to import " +
					$"({ContextBoundaryException.List(owned.Select(path => path.Path).ToList())}), and only a line lands its subtree on mainline. Nothing was imported. " +
					"Import into other folders with -prefix, or close the line first ('bassia line close <line>').");
			}

			var workspace = await monorepo.Workspaces.Service.CreateAsync(name, monorepo.User, intent: "import", ct: ct);
			var previous = new Dictionary<GitSource, Dictionary<string, GitEntry>>();
			var readers = new Dictionary<string, GitObjectReader>();
			try
			{
				foreach (var commit in commits)
				{
					ct.ThrowIfCancellationRequested();
					if (!readers.TryGetValue(commit.GitDir, out var reader))
					{
						readers[commit.GitDir] = reader = new GitObjectReader(commit.GitDir);
					}

					var report = reports[commit.Source];
					var entries = await ListTreeAsync(commit.GitDir, commit.Sha, report.Skipped, ct);
					var before = previous.GetValueOrDefault(commit.Source) ?? new Dictionary<string, GitEntry>(StringComparer.Ordinal);
					var changes = new List<PathChange>();
					foreach (var (path, entry) in entries)
					{
						if (before.TryGetValue(path, out var old) && old.Sha == entry.Sha && old.Mode == entry.Mode)
						{
							continue;
						}

						var leaf = await LeafAsync(reader, entry, ct);
						report.Bytes += leaf.Size;
						changes.Add(new PathChange(PathNames.Join(commit.Source.Prefix, path), leaf));
					}

					changes.AddRange(before.Keys.Where(path => !entries.ContainsKey(path)).Select(path => new PathChange(PathNames.Join(commit.Source.Prefix, path), null)));
					previous[commit.Source] = entries;
					report.Files.UnionWith(entries.Keys);
					report.Commits++;
					reports[commit.Source] = report;
					if (changes.Count == 0)
					{
						continue;
					}

					var state = await monorepo.Repo.FindWorkspaceAsync(workspace.Id, ct) ?? throw new MonorepoException("The import workspace disappeared.");
					var working = await monorepo.Repo.Objects.ReadCommitAsync(state.Record.Working, ct);
					var tree = await monorepo.Repo.Trees.EditAsync(working.Tree, changes, ct);
					var intent = $"{commit.Message.Trim()}\n\nImported from {commit.Source.Url} {commit.Sha}";
					await monorepo.Workspaces.Service.AmendWorkingAsync(workspace.Id, current => current with
					{
						Tree = tree,
						Intent = intent,
						Author = new Author(commit.Author),
						Time = DateTimeOffset.FromUnixTimeSeconds(commit.Time)
					}, $"import {commit.Sha[..10]}", monorepo.User, ct);
					var result = await monorepo.Landing.LandAsync(new LandRequest(workspace.Id, Keep: true, Agent: monorepo.User), ct);
					if (result.Outcome != LandOutcome.Landed)
					{
						throw new MonorepoException($"Importing {commit.Sha[..10]} of {commit.Source.Url} did not land: {result.Message}");
					}

					Progress?.Invoke($"landed {commit.Source.Prefix} {commit.Sha[..10]} at seq {result.Seq}");
				}
			}
			finally
			{
				foreach (var reader in readers.Values)
				{
					await reader.DisposeAsync();
				}

				await monorepo.Workspaces.Service.CloseAsync(workspace.Id, false, monorepo.User, ct);
			}

			return sources.Select(source => new ImportReport(source.Url, source.Prefix, reports[source].Commits, reports[source].Files.Count,
				reports[source].Bytes, reports[source].Skipped)).ToList();
		}
		finally
		{
			try
			{
				Directory.Delete(scratch, true);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
	}

	private static List<GitCommit> ParseRevList(GitSource source, string gitDir, string text)
	{
		var commits = new List<GitCommit>();
		foreach (var record in text.Split('\u0001', StringSplitOptions.RemoveEmptyEntries))
		{
			var lines = record.TrimStart('\n').Split('\n', 2);
			if (lines.Length < 2 || !lines[0].StartsWith("commit ", StringComparison.Ordinal))
			{
				continue;
			}

			var header = lines[1];
			var nul = header.IndexOf('\0');
			var first = header[..nul].Split(' ', 3);
			commits.Add(new GitCommit(source, gitDir, first[0], long.Parse(first[1], CultureInfo.InvariantCulture), first.Length > 2 ? first[2] : "git", header[(nul + 1)..]));
		}

		commits.Reverse();
		return commits;
	}

	private static async Task<Dictionary<string, GitEntry>> ListTreeAsync(string gitDir, string commit, List<string> skipped, CancellationToken ct)
	{
		var bytes = await GitProcess.RunAsync(gitDir, ["ls-tree", "-r", "-z", commit], null, ct);
		var entries = new Dictionary<string, GitEntry>(StringComparer.Ordinal);
		foreach (var item in Encoding.UTF8.GetString(bytes).Split('\0', StringSplitOptions.RemoveEmptyEntries))
		{
			var tab = item.IndexOf('\t');
			var meta = item[..tab].Split(' ');
			var path = item[(tab + 1)..];
			if (meta[1] != "blob")
			{
				if (!skipped.Contains(path))
				{
					skipped.Add(path);
				}

				continue;
			}

			entries[path] = new GitEntry(meta[0], meta[2], path);
		}

		return entries;
	}

	private async Task<Leaf> LeafAsync(GitObjectReader reader, GitEntry entry, CancellationToken ct)
	{
		var key = entry.Mode + entry.Sha;
		if (blobs.TryGetValue(key, out var cached))
		{
			return cached;
		}

		var content = await reader.ReadAsync(entry.Sha, ct);
		var leaf = entry.Mode == "120000"
			? await monorepo.Repo.Objects.WriteSymlinkAsync(Encoding.UTF8.GetString(content), ct)
			: await monorepo.Repo.Objects.WriteContentAsync(content, entry.Mode == "100755", ct);
		blobs[key] = leaf;
		return leaf;
	}
}

/// <summary>
/// Exports mainline into a git repository with <c>git fast-import</c>, one git commit per landing in seq order. Each
/// carries the intent as its message, the agent as author and a <c>Change-Id:</c> trailer; the last exported seq is
/// told by the branch itself (its last commit's <c>Bassia-Seq</c>), so the next export continues from there.
/// </summary>
internal sealed class GitExporter(Monorepo monorepo)
{
	/// <summary>
	/// Writes the landings the repository lacks. <c>Checkout</c> says what happened to its files when the branch is the
	/// one checked out there: they follow the export, so <c>git status</c> stays clean.
	/// </summary>
	public async Task<(long From, long To, int Commits, string? Checkout)> ExportAsync(string gitDir, string branch, CancellationToken ct = default)
	{
		Directory.CreateDirectory(gitDir);
		if (await TryTextAsync(gitDir, "check-ref-format", $"refs/heads/{branch}") is null || branch.StartsWith('-'))
		{
			throw new GitException($"'{branch}' cannot be the name of a git branch.");
		}

		if (!Directory.Exists(Path.Combine(gitDir, ".git")) && !File.Exists(Path.Combine(gitDir, "HEAD")))
		{
			await GitProcess.RunAsync(gitDir, ["init", "--quiet", "--initial-branch", branch], null, ct);
		}

		// The branch itself says how far it goes: every landing's commit carries its seq.
		var main = await monorepo.Repo.GetMainAsync(ct);
		var tip = await TryTextAsync(gitDir, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}^{{commit}}");
		var exported = tip is null ? 0 : await SeqOfAsync(gitDir, tip) ?? -1;
		if (exported < 0 && main.Seq > 0)
		{
			var last = await TryTextAsync(gitDir, "log", "-1", "--format=%H", "--grep=^Bassia-Seq: ", $"--committer={Committer}", $"refs/heads/{branch}");
			throw new GitException(last is not { Length: > 0 }
				? $"'{gitDir}' already has a branch '{branch}' that Bassia did not write, so mainline cannot be exported onto it. " +
					"Export into a new folder, or to a new branch with -branch <name>."
				: $"'{branch}' in '{gitDir}' has commits that Bassia did not write after {last[..10]} (added on top, amended or rebased), so it would no longer be mainline. Nothing was exported. " +
					$"Keep them on a branch of their own ('git branch my-changes', then 'git reset --hard {last[..10]}' on '{branch}'), or export to another branch with -branch <name>.");
		}

		exported = Math.Max(0, exported);
		if (exported > 0 && (exported > main.Seq || !await IsLandingAsync(gitDir, tip!, exported, ct)))
		{
			throw new GitException($"'{branch}' in '{gitDir}' was exported from another monorepo, so this mainline cannot continue it. Nothing was exported. " +
				"Export into a new folder, or to a new branch with -branch <name>.");
		}

		if (await LinkedWorktreeAsync(gitDir, branch) is { } worktree)
		{
			throw new GitException($"'{branch}' is checked out in '{worktree}', another worktree of this repository, whose files would not follow. Export into that folder, or to another branch with -branch <name>.");
		}

		var folder = await CheckedOutAsync(gitDir, branch, ct);
		if (exported >= main.Seq)
		{
			return (exported, exported, 0, folder == Folder.Empty && tip is not null ? await FillAsync(gitDir, null, tip, ct) : null);
		}

		if (folder == Folder.Files && (await GitProcess.TextAsync(gitDir, "status", "--porcelain", "--untracked-files=no")).Length > 0)
		{
			throw new GitException($"'{gitDir}' has uncommitted changes on '{branch}', the branch this exports to. Stash them, or export to another branch with -branch <name>. Nothing was exported.");
		}

		var states = new Stack<MainState>();
		var state = main;
		while (state.Seq > exported)
		{
			states.Push(state);
			state = await monorepo.Repo.MainAtAsync(state.Operation.Parents[0], ct);
		}

		var stream = new MemoryStream();
		void Write(string text) => stream.Write(Encoding.UTF8.GetBytes(text));
		void Data(byte[] bytes)
		{
			Write($"data {bytes.Length}\n");
			stream.Write(bytes);
			Write("\n");
		}

		async Task WriteCommitAsync(Commit commit, string trailers, IEnumerable<(string Path, Leaf? Leaf)> changes, bool from, string fallback = "(no intent)")
		{
			var time = commit.Time.ToUnixTimeSeconds();
			var agent = commit.Author.Agent;
			Write($"commit refs/heads/{branch}\n");
			Write($"author {Sanitize(agent)} <{Sanitize(agent).Replace(' ', '.')}@agents.bassia.invalid> {time} +0000\n");
			Write($"committer bassia <{Committer}> {time} +0000\n");
			var message = $"{(commit.Intent.Trim().Length == 0 ? fallback : commit.Intent.Trim())}\n\n{trailers}";
			Data(Encoding.UTF8.GetBytes(message));
			if (from)
			{
				Write($"from refs/heads/{branch}^0\n");
			}

			foreach (var (path, leaf) in changes)
			{
				if (leaf is null)
				{
					Write($"D {QuotePath(path)}\n");
					continue;
				}

				var mode = leaf.Kind == EntryKind.Symlink ? "120000" : leaf.Executable ? "100755" : "100644";
				Write($"M {mode} inline {QuotePath(path)}\n");
				Data(await monorepo.Repo.Objects.ReadContentAsync(leaf, ct));
			}

			Write("\n");
		}

		var previous = state.Tree;
		var first = true;
		var count = 0;
		while (states.TryPop(out var next))
		{
			var commit = next.Commit;
			var landed = previous;
			if (commit.Parents.Count > 1)
			{
				// A line delivery: one git commit per landing into the line, then the delivery commit, which brings the
				// tree to mainline's (base drift, merges) and carries the seq.
				var line = LineName.Match(commit.Intent) is { Success: true } m ? m.Groups[1].Value : null;
				var overlay = new Dictionary<string, Leaf?>(StringComparer.Ordinal);
				foreach (var id in commit.Parents.Skip(1))
				{
					var landing = await monorepo.Repo.Objects.ReadCommitAsync(id, ct);
					var before = landing.Parents.Count > 0 ? (await monorepo.Repo.Objects.ReadCommitAsync(landing.Parents[0], ct)).Tree : (ObjectId?)null;
					var changes = await monorepo.Repo.Trees.DiffAsync(before, landing.Tree, "", ct);
					var trailers = $"Change-Id: {landing.ChangeId.Hex}\n" + (line is null ? "" : $"Bassia-Line: {line}\n");
					await WriteCommitAsync(landing, trailers, changes.Select(c => (c.Path, c.New)), first && exported > 0);
					first = false;
					foreach (var change in changes)
					{
						overlay[change.Path] = change.New;
					}

					count++;
				}

				var fixes = new List<(string Path, Leaf? Leaf)>();
				var direct = await monorepo.Repo.Trees.DiffAsync(previous, next.Tree, "", ct);
				foreach (var change in direct)
				{
					var have = overlay.TryGetValue(change.Path, out var o) ? o : change.Old;
					if (!SameLeaf(have, change.New))
					{
						fixes.Add((change.Path, change.New));
					}
				}

				var inDirect = direct.Select(c => c.Path).ToHashSet(StringComparer.Ordinal);
				foreach (var (path, leaf) in overlay.Where(e => !inDirect.Contains(e.Key)))
				{
					var want = await monorepo.Repo.Trees.GetAsync(next.Tree, path, ct);
					if (!SameLeaf(leaf, want))
					{
						fixes.Add((path, want));
					}
				}

				await WriteCommitAsync(commit, $"Change-Id: {commit.ChangeId.Hex}\nBassia-Seq: {next.Seq}\n", fixes, false, next.Title);
				previous = next.Tree;
				count++;
				continue;
			}

			var plain = await monorepo.Repo.Trees.DiffAsync(previous, next.Tree, "", ct);
			await WriteCommitAsync(commit, $"Change-Id: {commit.ChangeId.Hex}\nBassia-Seq: {next.Seq}\n", plain.Select(c => (c.Path, c.New)), first && exported > 0, next.Title);
			first = false;
			previous = next.Tree;
			count++;
		}

		await GitProcess.RunAsync(gitDir, ["fast-import", "--quiet"], stream.ToArray(), ct);
		var written = await GitProcess.TextAsync(gitDir, "rev-parse", "--verify", $"refs/heads/{branch}^{{commit}}");
		return (exported, main.Seq, count, folder == Folder.None ? null : await FillAsync(gitDir, folder == Folder.Empty ? null : tip, written, ct));
	}

	/// <summary>Whether the repository's folder shows the exported branch: not at all, with no files yet, or with files.</summary>
	private enum Folder
	{
		None,
		Empty,
		Files
	}

	private static async Task<Folder> CheckedOutAsync(string gitDir, string branch, CancellationToken ct)
	{
		if (await GitProcess.TextAsync(gitDir, "rev-parse", "--is-bare-repository") == "true"
			|| await TryTextAsync(gitDir, "symbolic-ref", "--quiet", "HEAD") != $"refs/heads/{branch}")
		{
			return Folder.None;
		}

		// A folder an older bassia exported into has the commits but neither files nor an index.
		var tracked = await GitProcess.RunAsync(gitDir, ["ls-files", "--cached"], null, ct);
		return tracked.Length == 0 ? Folder.Empty : Folder.Files;
	}

	/// <summary>Moves the folder's files from <paramref name="from"/> (null: none) to <paramref name="to"/>; a file in the way is never overwritten.</summary>
	private static async Task<string?> FillAsync(string gitDir, string? from, string to, CancellationToken ct)
	{
		from ??= Encoding.UTF8.GetString(await GitProcess.RunAsync(gitDir, ["hash-object", "-t", "tree", "-w", "--stdin"], [], ct)).Trim();
		try
		{
			await GitProcess.RunAsync(gitDir, ["read-tree", "-m", "-u", from, to], null, ct);
			return "Its files are checked out.";
		}
		catch (GitException ex)
		{
			return $"The commits are there, but its files were not updated, as others are in the way ({ex.Message}).";
		}
	}

	private const string Committer = "bassia@bassia.invalid";

	/// <summary>Whether an exported commit is this monorepo's landing <paramref name="seq"/>: they share the change id.</summary>
	private async Task<bool> IsLandingAsync(string gitDir, string commit, long seq, CancellationToken ct)
	{
		var landing = await monorepo.Repo.MainAtSeqAsync(seq, ct);
		var changeId = (await monorepo.Repo.Objects.ReadCommitAsync(landing.CommitId, ct)).ChangeId.Hex;
		return (await GitProcess.TextAsync(gitDir, "log", "-1", "--format=%B", commit)).Split('\n').Contains("Change-Id: " + changeId);
	}

	/// <summary>The folder of a linked worktree (<c>git worktree add</c>) that has the branch checked out, other than <paramref name="gitDir"/>, or null.</summary>
	private static async Task<string?> LinkedWorktreeAsync(string gitDir, string branch)
	{
		string? folder = null;
		foreach (var line in (await GitProcess.TextAsync(gitDir, "worktree", "list", "--porcelain")).Split('\n').Select(line => line.TrimEnd('\r')))
		{
			if (line.StartsWith("worktree ", StringComparison.Ordinal))
			{
				folder = line["worktree ".Length..];
			}
			else if (line == $"branch refs/heads/{branch}" && folder is not null && !Core.Workspaces.WorkspaceClient.SameFolder(folder, gitDir))
			{
				return folder;
			}
		}

		return null;
	}

	/// <summary>The seq of the landing a commit was exported from, or null for a commit Bassia did not write: git names whoever amends or rebases one as its committer.</summary>
	private static async Task<long?> SeqOfAsync(string gitDir, string commit)
	{
		if (await GitProcess.TextAsync(gitDir, "log", "-1", "--format=%ce", commit) != Committer)
		{
			return null;
		}

		var trailer = (await GitProcess.TextAsync(gitDir, "log", "-1", "--format=%B", commit)).Split('\n').LastOrDefault(line => line.StartsWith("Bassia-Seq: ", StringComparison.Ordinal));
		return long.TryParse(trailer?["Bassia-Seq: ".Length..].Trim(), CultureInfo.InvariantCulture, out var seq) ? seq : null;
	}

	internal static async Task<string?> TryTextAsync(string gitDir, params string[] args)
	{
		try
		{
			return await GitProcess.TextAsync(gitDir, args);
		}
		catch (GitException)
		{
			return null;
		}
	}

	private static readonly System.Text.RegularExpressions.Regex LineName = new(@"^Deliver line '([^']+)'");

	private static bool SameLeaf(Leaf? a, Leaf? b) =>
		Equals(a, b);

	private static string Sanitize(string text) => new(text.Where(c => c is not ('<' or '>' or '\n')).ToArray());

	private static string QuotePath(string path) =>
		path.Any(c => c is '"' or '\n' or '\\') || path.StartsWith('"') ? "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"" : path;
}
