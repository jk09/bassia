namespace Bassia.Core.Workspaces;

using System.Text;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Tomlyn;
using Tomlyn.Model;

/// <summary>
/// A workspace's directory on this machine and its tree state. A lazy one keeps its files in a backing directory
/// (<see cref="TreeState.Backing"/>) that a virtual file system projects at <see cref="Root"/>.
/// </summary>
public sealed class LocalWorkspace(string id, string root, string stateFile, IWorkspaceProvider provider, TreeState? state = null)
{
	public string Id { get; } = id;

	/// <summary>The workspace's folder: where agents and tools work.</summary>
	public string Root { get; } = root;

	public string StateFile { get; } = stateFile;

	public IWorkspaceProvider Provider { get; } = provider;

	public TreeState State { get; set; } = state ?? TreeState.Load(stateFile);

	/// <summary>Whether the folder is lazy: placeholders in a backing directory, projected at the folder.</summary>
	public bool IsLazy => State.Backing is not null;

	/// <summary>Where the files really are: the backing directory of a lazy folder, else the folder.</summary>
	public string Files => State.Backing ?? Root;

	/// <summary>The provider that reads the folder for snapshots, when it is not <see cref="Provider"/> (a ProjFS folder keeps changes itself).</summary>
	public IWorkspaceProvider? Scanner { get; init; }

	public void Save() => State.Save(StateFile);
}

/// <summary>What a snapshot did.</summary>
public sealed record SnapshotResult(WorkspaceState Workspace, IReadOnlyList<PathChange> Changes, int Hashed, bool Local)
{
	public bool Changed => Changes.Count > 0;
}

/// <summary>
/// Workspaces on this machine: creates their directories, snapshots them implicitly before anything reads them, and
/// keeps the directory in step when sync, undo or restore change the working commit. Commits are never made by hand:
/// every command that reads a workspace snapshots it first.
/// </summary>
public sealed class WorkspaceClient(Repository repo, ILanding landing, string stateDir, string agent, Func<string, string, bool, IWorkspaceProvider>? providers = null,
	string? monorepoRoot = null, ILazyFolders? lazyFolders = null)
{
	/// <summary>The provider for a directory of files (a workspace's id; whether it holds placeholders).</summary>
	private readonly Func<string, string, bool, IWorkspaceProvider> providers = providers ?? ((root, _, lazy) => new CheckoutProvider(root, repo) { Lazy = lazy });

	/// <summary>The virtual file system of lazy folders here, if any.</summary>
	public ILazyFolders? LazyFolders => lazyFolders;

	public Repository Repository => repo;

	public WorkspaceService Service { get; } = new(repo);

	public ILanding Landing => landing;

	public string Agent => agent;

	/// <summary>Told what a person or agent should know although nothing failed, such as a file changed here and elsewhere at once.</summary>
	public Action<string>? Warn { get; set; }

	public static string Host => Environment.MachineName;

	/// <summary>Whether two paths are one folder, links on the way followed.</summary>
	public static bool SameFolder(string a, string b) =>
		string.Equals(Resolve(a), Resolve(b), OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	private static string Resolve(string path)
	{
		path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		if (Path.GetDirectoryName(path) is not { } parent)
		{
			return path;
		}

		try
		{
			if (new DirectoryInfo(path) is { LinkTarget: not null } link && link.ResolveLinkTarget(true) is { } target)
			{
				return Resolve(target.FullName);
			}
		}
		catch (IOException)
		{
		}

		return Path.Combine(Resolve(parent), Path.GetFileName(path));
	}

	private string StateFile(string id) => Path.Combine(stateDir, id + ".json");

	/// <summary>Creates a workspace (on mainline, or stacked on <paramref name="on"/>) and checks it out into <paramref name="directory"/>.</summary>
	public async Task<(WorkspaceState State, LocalWorkspace Local)> CreateAsync(string name, string directory, string? on = null, string intent = "",
		ReplayRecipe? recipe = null, ChangeId? changeId = null, string? replayOf = null, ContextSpec? context = null, bool lazy = false, CancellationToken ct = default)
	{
		directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		await Service.CheckNameAsync(name, ct);
		await CheckDirectoryAsync(directory, ct);
		CheckLazy(lazy);
		var state = await Service.CreateAsync(name, agent, on, intent, recipe, changeId, directory, Host, replayOf, context, ct);
		var local = await CheckOutAsync(state, directory, lazy, ct);
		return (state, local);
	}

	public async Task<(WorkspaceState State, LocalWorkspace Local)> CloneAsync(string source, string name, string directory, ContextSpec? context = null,
		bool lazy = false, CancellationToken ct = default)
	{
		directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		await Service.CheckNameAsync(name, ct);
		await CheckDirectoryAsync(directory, ct);
		CheckLazy(lazy);
		var state = await Service.CloneAsync(source, name, agent, directory, Host, context, ct);
		return (state, await CheckOutAsync(state, directory, lazy, ct));
	}

	/// <summary>
	/// Writes a workspace's working tree into <paramref name="directory"/> and makes it the workspace's local directory:
	/// the paths its context-spec contains, with only their content fetched and cached; directories outside the context
	/// appear empty at its edge. A <paramref name="lazy"/> folder holds placeholders, hydrated on first use by this
	/// machine's virtual file system (<see cref="ILazyFolders"/>): nothing is fetched until a file is read.
	/// </summary>
	public async Task<LocalWorkspace> CheckOutAsync(WorkspaceState state, string directory, bool lazy = false, CancellationToken ct = default)
	{
		directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
		CheckLazy(lazy);
		if (Local(state) is { IsLazy: true } previous && lazyFolders is not null)
		{
			await lazyFolders.UnmountAsync(previous, ct);
		}

		var fresh = !Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory).Any();
		if (fresh && Path.GetDirectoryName(directory) is { } above && FindEnclosing(above) is { } around)
		{
			throw new VersionException($"'{directory}' is inside '{around.Directory}', the folder of another workspace, which would take its files for its own. Give a folder outside it with -path.");
		}

		if (!fresh && Local(state) is { IsLazy: false } same && SameFolder(same.Root, directory))
		{
			// The folder it is in already: its edits are recorded as by any other command.
			state = (await SnapshotAsync(state, null, ct)).Workspace;
		}

		var earlier = fresh ? null : await EarlierAsync(state, directory, lazy, ct);
		var moved = Local(state) is { } here && !SameFolder(here.Root, directory) ? here : null;
		if (moved is not null)
		{
			// A workspace has one folder: what the one it leaves holds is recorded first.
			state = (await SnapshotAsync(state, null, ct)).Workspace;
		}

		Directory.CreateDirectory(directory);
		if (File.Exists(StateFile(state.Id)))
		{
			File.Delete(StateFile(state.Id));
		}

		var backing = lazy ? BackingDirectory(state.Id) : null;
		if (backing is not null && Directory.Exists(backing))
		{
			Directory.Delete(backing, true);
		}

		var files = backing ?? directory;
		Directory.CreateDirectory(files);
		var tree = earlier ?? new TreeState { Context = ContextSpec.Of(state.Record.Context), Backing = backing };
		var local = new LocalWorkspace(state.Id, directory, StateFile(state.Id), providers(files, state.Id, lazy), tree);
		var working = await repo.Objects.ReadCommitAsync(state.Record.Working, ct);
		await local.Provider.UpdateAsync(local.State, working.Tree, ct);
		if (earlier is not null)
		{
			await local.Provider.ApplyContextAsync(local.State, ContextSpec.Of(state.Record.Context), ct);
		}

		local.Save();
		WriteMarker(files, state.Id, monorepoRoot);
		if (lazy)
		{
			await lazyFolders!.MountAsync(local, ct);
		}

		if (state.Record.Path != directory || state.Record.Host != Host)
		{
			try
			{
				await Service.SetPathAsync(state.Id, directory, Host, agent, ct);
			}
			catch (VersionException) when (fresh)
			{
				// Not this user's to move: leave no folder behind that looks like the workspace's.
				await RemoveAsync(local, ct);
				throw;
			}
		}

		if (moved is { IsLazy: false } left)
		{
			// Without its marker the folder is no workspace any more: a command run in it says so instead of acting on the new one.
			File.Delete(Path.Combine(left.Files, CheckoutProvider.MarkerName));
			Warn?.Invoke($"'{left.Root}' is no longer the folder of workspace '{state.Name}', which is now '{directory}'. Its edits are recorded; delete it when you do not need it.");
		}

		return local;
	}

	/// <summary>
	/// What this client last wrote into <paramref name="directory"/>, when it is the workspace's folder from before another
	/// client checked it out: the checkout then continues from there. Fails when the folder is something else, or holds
	/// edits that are recorded nowhere.
	/// </summary>
	private async Task<TreeState?> EarlierAsync(WorkspaceState state, string directory, bool lazy, CancellationToken ct)
	{
		var file = StateFile(state.Id);
		if (lazy || !File.Exists(file) || ReadMarker(directory) is not { } marker || marker.Workspace != state.Id || !IsMine(marker)
			|| TreeState.Load(file) is not { Backing: null } tree)
		{
			throw new VersionException($"'{directory}' is not empty; give an empty folder with -path.");
		}

		var local = new LocalWorkspace(state.Id, directory, file, providers(directory, state.Id, false), tree);
		var scan = await local.Provider.ScanAsync(tree, await PolicyAsync(local, ct), false, ct, ContextSpec.All);
		if (scan.Changes.Count > 0)
		{
			var lost = scan.Changes.Select(change => change.Path).Order(StringComparer.Ordinal).ToList();
			throw new VersionException($"'{directory}' holds {lost.Count} edit(s) of workspace '{state.Name}' that are recorded nowhere, made before or after another client checked it out: " +
				$"{ContextBoundaryException.List(lost)}. Check it out into another folder ('bassia workspace checkout {state.Name} -path <new folder>') and copy them there, or delete this folder first.");
		}

		return TreeState.Load(file);
	}

	/// <summary>The workspace's directory on this machine, if it has one here (a lazy one whether projected now or not).</summary>
	public LocalWorkspace? Local(WorkspaceState state)
	{
		var path = state.Record.Path;
		if (path is null || state.Record.Host != Host || !File.Exists(StateFile(state.Id)))
		{
			return null;
		}

		var tree = TreeState.Load(StateFile(state.Id));
		var files = tree.Backing ?? path;
		if (ReadMarker(files) is not { } marker || marker.Workspace != state.Id || !IsMine(marker))
		{
			return null;
		}

		return new LocalWorkspace(state.Id, path, StateFile(state.Id), providers(files, state.Id, tree.Backing is not null), tree)
		{
			Scanner = tree.Backing is not null && lazyFolders is { ScansFolder: true } ? providers(path, state.Id, false) : null
		};
	}

	/// <summary>Whether a folder belongs to this client: another one on this machine may have checked the workspace out.</summary>
	private bool IsMine(Marker marker) => marker.Monorepo is null || monorepoRoot is null
		|| string.Equals(Path.GetFullPath(marker.Monorepo), Path.GetFullPath(monorepoRoot), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	/// <summary>
	/// Warns when this client has a folder of the workspace, but another client has checked it out since: a workspace has
	/// one folder, so what is edited in this one is not recorded, and nothing else would say so.
	/// </summary>
	private void WarnMoved(WorkspaceState state)
	{
		if (Warn is null || !state.IsOpen || state.Record.Path is not { } path || !File.Exists(StateFile(state.Id)))
		{
			return;
		}

		if (state.Record.Host != Host || (ReadMarker(path) is { } marker && marker.Workspace == state.Id && !IsMine(marker)))
		{
			Warn($"Another client checked workspace '{state.Name}' out: its folder is now '{path}' on {state.Record.Host}, and edits in the folder of this client are not recorded. " +
				$"'bassia workspace checkout {state.Name} -path <new folder>' brings it back here.");
		}
	}

	/// <summary>Where a lazy folder of workspace <paramref name="id"/> keeps its files and placeholders.</summary>
	public string BackingDirectory(string id) => Path.Combine(stateDir, id + ".files");

	private void CheckLazy(bool lazy)
	{
		if (lazy && (lazyFolders is null ? "this client has no virtual file system for lazy folders" : lazyFolders.Unavailable) is { } why)
		{
			throw new VersionException($"A lazy workspace folder cannot be made here: {why}. Use full materialization instead.");
		}
	}

	/// <summary>
	/// Snapshots the workspace's directory, if it has one here: hashes only the paths whose size or time changed, uploads
	/// missing chunks, rebuilds the trees along changed paths and amends the working commit on the workspace's own head.
	/// </summary>
	public Task<SnapshotResult> SnapshotAsync(WorkspaceState state, string? run = null, CancellationToken ct = default) =>
		// Changed files' chunks, the rebuilt trees, the commit, the view and the operation go up together.
		repo.Objects.BatchAsync(() => SnapshotOnceAsync(state, run, null, ct));

	/// <param name="boundary">The context-spec changes must stay inside; by default the record's.</param>
	private async Task<SnapshotResult> SnapshotOnceAsync(WorkspaceState state, string? run, ContextSpec? boundary, CancellationToken ct)
	{
		if (Local(state) is not { } local || !state.IsOpen)
		{
			WarnMoved(state);
			return new SnapshotResult(state, [], 0, false);
		}

		var policy = await PolicyAsync(local, ct);
		// The record's context-spec is the boundary, even when another client changed it and this folder is not in step yet.
		if (local.Scanner is not null)
		{
			// The folder holds the changes, and only a served folder lists its placeholders.
			await lazyFolders!.MountAsync(local, ct);
		}

		var scan = await (local.Scanner ?? local.Provider).ScanAsync(local.State, policy, true, ct, boundary ?? ContextSpec.Of(state.Record.Context));
		if (scan.Skipped.Count > 0)
		{
			Warn?.Invoke($"{ContextBoundaryException.List(scan.Skipped)}: a name with a backslash is a path on Windows, so it is not recorded. Rename it.");
		}

		var diskTree = scan.Changes.Count == 0 ? local.State.Tree : await repo.Trees.EditAsync(local.State.Tree, scan.Changes, ct);
		var current = state;
		var working = await repo.Objects.ReadCommitAsync(current.Record.Working, ct);
		if (diskTree == working.Tree)
		{
			local.State.Tree = diskTree;
			await ApplyContextAsync(local, current, ct);
			local.Save();
			await RefreshAsync(local, ct);
			return new SnapshotResult(current, scan.Changes, scan.Hashed, true);
		}

		// Apply what changed on disk onto the working commit as it is now (another process may have amended it).
		var target = working.Tree == local.State.Tree ? diskTree : await repo.Trees.EditAsync(working.Tree, scan.Changes, ct);
		if (working.Tree != local.State.Tree)
		{
			await WarnOverwrittenAsync(current, local.State.Tree, working.Tree, scan.Changes, ct);
		}

		var updated = await Service.SetTreeAsync(state.Id, target, $"snapshot: {Summary(scan.Changes)}", agent, run, ct);
		local.State.Tree = diskTree;
		var final = (await repo.Objects.ReadCommitAsync(updated.Record.Working, ct)).Tree;
		if (final != diskTree)
		{
			await local.Provider.UpdateAsync(local.State, final, ct);
		}

		await ApplyContextAsync(local, updated, ct);
		local.Save();
		await RefreshAsync(local, ct);
		return new SnapshotResult(updated, scan.Changes, scan.Hashed, true);
	}

	/// <summary>
	/// Warns when a file changed in the folder also changed in the workspace meanwhile (in Studio, or on another client):
	/// the folder's version is kept, and the operation that holds the other one is named.
	/// </summary>
	private async Task WarnOverwrittenAsync(WorkspaceState state, ObjectId before, ObjectId now, IReadOnlyList<PathChange> changes, CancellationToken ct)
	{
		if (Warn is null || changes.Count == 0)
		{
			return;
		}

		var elsewhere = (await repo.Trees.DiffAsync(before, now, "", ct)).ToDictionary(change => change.Path, change => change.New, StringComparer.Ordinal);
		var both = changes.Where(change => elsewhere.TryGetValue(change.Path, out var other) && !Trees.SameContent(other, change.Leaf)).Select(change => change.Path).ToList();
		if (both.Count > 0)
		{
			Warn($"{both.Count} path(s) changed both in this folder and elsewhere (in Studio, or on another client) since they were last in step: " +
				$"{ContextBoundaryException.List(both)}. This folder's version was kept. The other version is in operation {state.Head.Short} of workspace '{state.Name}': " +
				$"'bassia workspace restore {state.Name} -op {state.Head.Short}' returns the whole workspace to it.");
		}
	}

	/// <summary>The files of the workspace's folder here that were conflicts, were edited, and still hold conflict markers.</summary>
	public IReadOnlyList<string> Unresolved(WorkspaceState state) =>
		Local(state)?.State.Entries.Where(entry => entry.Value.Unresolved).Select(entry => entry.Key).Order(StringComparer.Ordinal).ToList() ?? [];

	/// <summary>
	/// Changes the workspace's context-spec: snapshots its folder here first (a change outside the current context is
	/// refused as always), records the new spec as an operation (refused if it leaves out a path the workspace changed),
	/// then writes what the new spec adds to the folder and removes what it drops. Paths outside the context stay in the
	/// workspace's tree, unchanged.
	/// </summary>
	public async Task<(WorkspaceState State, ContextResult? Result)> SetContextAsync(WorkspaceState state, ContextSpec context, CancellationToken ct = default)
	{
		try
		{
			state = (await SnapshotAsync(state, null, ct)).Workspace;
		}
		catch (ContextBoundaryException outside) when (outside.Paths.All(context.Contains))
		{
			// The folder holds changes outside the current spec that the new one takes in: widening the context is how
			// such changes are accepted, so they are snapshotted within the new spec.
			var widened = state;
			state = (await repo.Objects.BatchAsync(() => SnapshotOnceAsync(widened, null, context, ct))).Workspace;
		}

		state = await Service.SetContextAsync(state.Id, context, agent, ct);
		return (state, await UpdateDirectoryAsync(state, ct));
	}

	/// <summary>Brings the folder's context in step with the record's, if it differs (after a change here or elsewhere, or an undo).</summary>
	private static async Task<ContextResult?> ApplyContextAsync(LocalWorkspace local, WorkspaceState state, CancellationToken ct)
	{
		var context = ContextSpec.Of(state.Record.Context);
		return local.State.Context.Equals(context) ? null : await local.Provider.ApplyContextAsync(local.State, context, ct);
	}

	/// <summary>Snapshots, then rebases onto the newest base and updates the directory.</summary>
	public async Task<SyncResult> SyncAsync(WorkspaceState state, IMergeDriver? semantic = null, CancellationToken ct = default)
	{
		state = (await SnapshotAsync(state, null, ct)).Workspace;
		ConflictResolver? resolver = null;
		if (semantic is not null)
		{
			var main = await repo.GetMainAsync(ct);
			resolver = new ConflictResolver(repo.Objects, await RepoPolicy.LoadAsync(repo.Trees, main.Tree, ct), semantic);
		}

		var result = await Service.SyncAsync(state.Id, resolver, agent, ct);
		await UpdateDirectoryAsync(result.Workspace, ct);
		return result;
	}

	public async Task<(WorkspaceState State, ObjectId OldTree, ObjectId NewTree)> UndoAsync(WorkspaceState state, CancellationToken ct = default)
	{
		state = (await SnapshotAsync(state, null, ct)).Workspace;
		var result = await Service.UndoAsync(state.Id, agent, ct);
		await UpdateDirectoryAsync(result.State, ct);
		return result;
	}

	public async Task<(WorkspaceState State, ObjectId OldTree, ObjectId NewTree)> RestoreAsync(WorkspaceState state, ObjectId op, CancellationToken ct = default)
	{
		state = (await SnapshotAsync(state, null, ct)).Workspace;
		var result = await Service.RestoreAsync(state.Id, op, agent, null, ct);
		await UpdateDirectoryAsync(result.State, ct);
		return result;
	}

	/// <summary>
	/// Snapshots, then lands (or with <see cref="LandRequest.DryRun"/> checks whether it can land). Files that were
	/// conflicts and still hold their markers keep it from landing, unless <paramref name="allowMarkers"/>.
	/// </summary>
	public async Task<LandResult> LandAsync(WorkspaceState state, LandRequest request, bool allowMarkers = false, CancellationToken ct = default)
	{
		var snapshot = (await SnapshotAsync(state, null, ct)).Workspace;
		if (!allowMarkers && snapshot.IsOpen && Unresolved(snapshot) is { Count: > 0 } unresolved)
		{
			var main = await repo.GetMainAsync(ct);
			return new LandResult(LandOutcome.Conflict,
				$"Workspace '{state.Name}' has conflict markers left in {unresolved.Count} file(s): {ContextBoundaryException.List(unresolved)}. Edit each file to what it should be " +
				"and remove the lines starting with <<<<<<<, |||||||, ======= and >>>>>>>, then land. (-allow-markers lands them as they are.)",
				null, null, main.Seq, main.CommitId,
				unresolved.Select(path => new PathConflict(path, "unresolved", ConflictPolicy.Conflict, "conflict markers are left in the file")).ToList(), unresolved.Count, [], [], 0);
		}

		var result = await landing.LandAsync(request with { Workspace = state.Id, Agent = request.Agent ?? agent }, ct);
		if (!request.DryRun && result.Outcome == LandOutcome.Landed && await repo.FindWorkspaceAsync(state.Id, ct) is { } after)
		{
			await UpdateDirectoryAsync(after, ct);
			if (!after.IsOpen)
			{
				// A landed workspace's lazy folder is no longer served; 'workspace mount' serves it again.
				await UnmountAsync(after, ct);
			}
		}

		return result;
	}

	/// <summary>
	/// Makes the directory show the workspace's working tree and context-spec (after an operation changed either); what
	/// bringing the context in step did, if it had to.
	/// </summary>
	public async Task<ContextResult?> UpdateDirectoryAsync(WorkspaceState state, CancellationToken ct = default)
	{
		if (Local(state) is not { } local)
		{
			return null;
		}

		var tree = (await repo.Objects.ReadCommitAsync(state.Record.Working, ct)).Tree;
		if (tree != local.State.Tree)
		{
			await local.Provider.UpdateAsync(local.State, tree, ct);
		}

		var result = await ApplyContextAsync(local, state, ct);
		local.Save();
		await RefreshAsync(local, ct);
		return result;
	}

	/// <summary>Has a lazy folder's server show again what the provider just changed in the backing directory.</summary>
	private async Task RefreshAsync(LocalWorkspace local, CancellationToken ct)
	{
		if (local.IsLazy && local.Provider is CheckoutProvider provider && provider.TakeChanged() is { Count: > 0 } paths && lazyFolders is not null)
		{
			await lazyFolders.RefreshAsync(local, paths, ct);
		}
	}

	/// <summary>Removes the workspace's directory (and a lazy one's backing directory) and its tree state from this machine.</summary>
	public async Task RemoveDirectoryAsync(WorkspaceState state, CancellationToken ct = default)
	{
		if (Local(state) is { } local)
		{
			await RemoveAsync(local, ct);
		}
	}

	private async Task RemoveAsync(LocalWorkspace local, CancellationToken ct)
	{
		if (local.IsLazy)
		{
			if (lazyFolders is not null)
			{
				await lazyFolders.RemoveFolderAsync(local, ct);
			}

			if (Directory.Exists(local.Files))
			{
				Directory.Delete(local.Files, true);
			}
		}

		if (Directory.Exists(local.Root))
		{
			Directory.Delete(local.Root, true);
		}

		File.Delete(local.StateFile);
	}

	/// <summary>
	/// The paths of the workspace's folder here that differ from what was last recorded, inside its context-spec or not:
	/// what deleting the folder would lose. Nothing is stored.
	/// </summary>
	public async Task<IReadOnlyList<string>> UnrecordedAsync(WorkspaceState state, CancellationToken ct = default)
	{
		if (Local(state) is not { } local)
		{
			return [];
		}

		if (local.Scanner is not null)
		{
			await lazyFolders!.MountAsync(local, ct);
		}

		// The state just loaded is the scan's own: it is not saved.
		var scan = await (local.Scanner ?? local.Provider).ScanAsync(local.State, await PolicyAsync(local, ct), false, ct, ContextSpec.All);
		return scan.Changes.Select(change => change.Path).Concat(scan.Skipped).Order(StringComparer.Ordinal).ToList();
	}

	/// <summary>What <see cref="RevertAsync"/> did: recorded files put back, and new ones removed.</summary>
	public sealed record RevertResult(IReadOnlyList<string> Restored, IReadOnlyList<string> Removed);

	/// <summary>
	/// Puts files of the folder back as they were last recorded, dropping the edits no snapshot holds: the way back from
	/// a change the workspace's context-spec refuses. <paramref name="paths"/> are files or folders; null: every one.
	/// </summary>
	public async Task<RevertResult> RevertAsync(WorkspaceState state, IReadOnlyList<string>? paths, CancellationToken ct = default)
	{
		var wanted = paths?.Select(PathNames.Normalize).ToList();
		var reverted = (await UnrecordedAsync(state, ct)).Where(path => !path.Contains('\\')).Where(path => wanted is null || wanted.Any(prefix => PathNames.IsUnder(path, prefix))).ToList();
		if (Local(state) is not { } local)
		{
			throw new VersionException($"Workspace '{state.Name}' has no folder on this machine.");
		}

		if (local.Scanner is not null)
		{
			throw new VersionException("Files of this lazy folder cannot be put back by bassia; delete the edited files to see the recorded ones again.");
		}

		if (wanted?.FirstOrDefault(prefix => !local.State.Entries.Keys.Concat(reverted).Any(path => PathNames.IsUnder(path, prefix))) is { } unknown)
		{
			throw new VersionException($"Workspace '{state.Name}' has no '{unknown}'. Paths start at the workspace's root, wherever the command runs. Nothing was put back.");
		}

		if (reverted.Count == 0)
		{
			return new RevertResult([], []);
		}

		var tracked = reverted.Where(local.State.Entries.ContainsKey).ToList();
		var added = reverted.Except(tracked).ToList();
		foreach (var path in reverted)
		{
			// A file may stand where a folder of the recorded path was: it goes too.
			foreach (var folder in tracked.Contains(path) ? DirectoriesAbove(path) : [])
			{
				if (File.Exists(Full(folder)))
				{
					File.Delete(Full(folder));
					added = added.Contains(folder) ? added : [.. added, folder];
				}
			}

			if (File.Exists(Full(path)) || new FileInfo(Full(path)).LinkTarget is not null)
			{
				File.Delete(Full(path));
			}

			local.State.Entries.Remove(path);
		}

		foreach (var folder in added.SelectMany(DirectoriesAbove).Distinct().OrderByDescending(folder => folder.Length))
		{
			if (Directory.Exists(Full(folder)) && !Directory.EnumerateFileSystemEntries(Full(folder)).Any())
			{
				Directory.Delete(Full(folder));
			}
		}

		await local.Provider.ApplyContextAsync(local.State, local.State.Context, ct);
		local.Save();
		await RefreshAsync(local, ct);
		return new RevertResult(tracked, added);

		string Full(string path) => Path.Combine(local.Files, path.Replace('/', Path.DirectorySeparatorChar));

		static IEnumerable<string> DirectoriesAbove(string path)
		{
			for (var folder = PathNames.Parent(path); folder.Length > 0; folder = PathNames.Parent(folder))
			{
				yield return folder;
			}
		}
	}

	/// <summary>Stops projecting a lazy folder (after its workspace closed); its files stay in the backing directory.</summary>
	public async Task UnmountAsync(WorkspaceState state, CancellationToken ct = default)
	{
		if (Local(state) is { IsLazy: true } local && lazyFolders is not null)
		{
			await lazyFolders.UnmountAsync(local, ct);
		}
	}

	/// <summary>Projects a lazy folder again (after a restart), if it is lazy and not projected now.</summary>
	public async Task MountAsync(WorkspaceState state, CancellationToken ct = default)
	{
		if (Local(state) is { IsLazy: true } local)
		{
			CheckLazy(true);
			await lazyFolders!.MountAsync(local, ct);
		}
	}

	private async Task<RepoPolicy> PolicyAsync(LocalWorkspace local, CancellationToken ct)
	{
		var file = Path.Combine(local.Files, RepoPolicy.FileName);
		if (File.Exists(file))
		{
			try
			{
				return RepoPolicy.Parse(await File.ReadAllTextAsync(file, ct));
			}
			catch (VersionException)
			{
				// A policy being edited may not parse yet; the defaults still keep build output out.
				return RepoPolicy.Default;
			}
		}

		return RepoPolicy.Default;
	}

	private static string Summary(IReadOnlyList<PathChange> changes)
	{
		var text = string.Join(", ", changes.Take(3).Select(change => (change.Leaf is null ? "-" : "") + change.Path));
		return changes.Count > 3 ? $"{text} and {changes.Count - 3} more" : text;
	}

	private async Task CheckDirectoryAsync(string directory, CancellationToken ct)
	{
		if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
		{
			if (ReadMarker(directory) is { } marker && await repo.FindWorkspaceAsync(marker.Workspace, ct) is { } owner)
			{
				throw new VersionException(owner.IsOpen
					? $"'{directory}' is the folder of the open workspace '{owner.Name}'; give the new workspace another one with -path."
					: $"'{directory}' still holds the files of workspace '{owner.Name}', which is {owner.Record.Status}. " +
						$"Remove them with 'bassia workspace close {owner.Name} -remove', or give the new workspace another folder with -path.");
			}

			throw new VersionException($"'{directory}' is not empty; a workspace needs a new or empty directory.");
		}
	}

	// ----- the marker in a workspace's root -----

	/// <summary>What the marker file in a workspace's root records.</summary>
	public sealed record Marker(string Workspace, string? Monorepo);

	public static void WriteMarker(string directory, string workspace, string? monorepo = null)
	{
		var table = new TomlTable { ["workspace"] = workspace };
		var existing = ReadMarker(directory);
		if ((monorepo ?? existing?.Monorepo) is { } root)
		{
			table["monorepo"] = root;
		}

		File.WriteAllText(Path.Combine(directory, CheckoutProvider.MarkerName),
			"# A Bassia workspace: its id and the monorepo it belongs to. Never snapshotted.\n" + TomlSerializer.Serialize(table), Encoding.UTF8);
	}

	public static Marker? ReadMarker(string directory)
	{
		var file = Path.Combine(directory, CheckoutProvider.MarkerName);
		if (!File.Exists(file))
		{
			return null;
		}

		try
		{
			var table = TomlSerializer.Deserialize<TomlTable>(File.ReadAllText(file));
			return table is not null && table.TryGetValue("workspace", out var id) && id is string workspace
				? new Marker(workspace, table.TryGetValue("monorepo", out var root) ? root as string : null)
				: null;
		}
		catch (TomlException)
		{
			return null;
		}
	}

	/// <summary>The workspace directory containing <paramref name="path"/>, found by its marker, or null.</summary>
	public static (string Directory, Marker Marker)? FindEnclosing(string path)
	{
		for (var dir = new DirectoryInfo(Path.GetFullPath(path)); dir is not null; dir = dir.Parent)
		{
			if (ReadMarker(dir.FullName) is { } marker)
			{
				return (dir.FullName, marker);
			}
		}

		return null;
	}
}
