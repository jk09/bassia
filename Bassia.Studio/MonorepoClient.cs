namespace Bassia.Studio;

using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;
using Bassia.Stores;

/// <summary>One landing on mainline, as the log lists it.</summary>
public sealed record LogEntry(long Seq, ObjectId CommitId, Commit Commit, Operation Operation, string Title, string? WorkspaceName = null);

/// <summary>One version of a path in mainline's history: the landing that set it, and its content (null: deleted).</summary>
public sealed record PathHistoryEntry(long Seq, Leaf? Leaf, LogEntry Landing);

/// <summary>A diff to show: the records between two trees, with the trees' labels.</summary>
public sealed record DiffSet(ObjectId? OldTree, ObjectId NewTree, IReadOnlyList<DiffRecord> Records);

/// <summary>
/// Studio's view of the monorepo: the version core over the server's remote stores (as a clone has it), with a local
/// object cache. Opened on first use, so Studio starts before its server is reachable.
/// </summary>
public sealed class MonorepoClient(StudioOptions options) : IDisposable
{
	private readonly SemaphoreSlim gate = new(1, 1);
	private ServerConnection? connection;
	private Repository? repo;
	private ILanding? landing;
	private IConflictOverviewSource? overview;
	private ChunkParameters chunks;
	private readonly System.Collections.Concurrent.ConcurrentDictionary<StudioUser, (ServerConnection Server, Repository Repo, ILanding Landing)> people = new();

	public string Server => options.Server;

	public string Label => options.Label ?? options.Server;

	public Repository Repo => repo ?? throw new InvalidOperationException("Open the monorepo first.");

	public ILanding Landing => landing ?? throw new InvalidOperationException("Open the monorepo first.");

	/// <summary>
	/// Who the server takes Studio for (bassia-43d1ca96): with a service token, Studio acts for each signed-in person and
	/// mints a token for each run; with the shared token (or a server older than per-user tokens: null), as before.
	/// </summary>
	public Api.WhoAmIReply? Identity { get; private set; }

	/// <summary>Whether Studio holds a service token, so that its changes are made as the person acting.</summary>
	public bool ActsForPeople => Identity is { Shared: false, Role: "service", Via: null };

	/// <summary>The server's live conflict overview (bassia-f162a7fd).</summary>
	public IConflictOverviewSource Overview => overview ?? throw new InvalidOperationException("Open the monorepo first.");

	/// <summary>Connects to the server (once): its chunk parameters, the remote stores and the landing service.</summary>
	public async Task<Repository> OpenAsync(CancellationToken ct = default)
	{
		if (repo is not null)
		{
			return repo;
		}

		await gate.WaitAsync(ct);
		try
		{
			if (repo is null)
			{
				var server = new ServerConnection(options.Server, options.Token);
				try
				{
					var info = await server.GetAsync<Api.Info>("info", ct);
					chunks = new ChunkParameters(info.ChunkMin, info.ChunkAverage, info.ChunkMax);
					Identity = await WhoAmIAsync(server, ct);
					Directory.CreateDirectory(options.Cache);
					var objects = new CachingObjectStore(new DiskObjectStore(options.Cache), new RemoteObjectStore(server));
					landing = new RemoteLanding(server);
					overview = new RemoteConflictOverview(server);
					connection = server;
					repo = new Repository(objects, new RemoteViewStore(server), new RemotePathIndex(server), new RemoteLeaseStore(server), chunks,
						workspaces: new RemoteWorkspaceIndex(server));
				}
				catch
				{
					server.Dispose();
					throw;
				}
			}

			return repo;
		}
		finally
		{
			gate.Release();
		}
	}

	private static async Task<Api.WhoAmIReply?> WhoAmIAsync(ServerConnection server, CancellationToken ct)
	{
		try
		{
			return await server.GetAsync<Api.WhoAmIReply>("whoami", ct);
		}
		catch (VersionException)
		{
			return null; // a server from before per-user tokens
		}
	}

	/// <summary>
	/// The monorepo as <paramref name="user"/> changes it: with a service token, over a connection that acts for them (their
	/// name and role, which the server enforces too); otherwise Studio's own. Objects are cached in the one cache folder.
	/// </summary>
	public async Task<(Repository Repo, ILanding Landing)> ForAsync(StudioUser user, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		if (!ActsForPeople)
		{
			return (repository, Landing);
		}

		var person = people.GetOrAdd(user, _ =>
		{
			var server = new ServerConnection(options.Server, options.Token, headers: new Dictionary<string, string>
			{
				[Api.ActAsHeader] = user.Name,
				[Api.ActAsRoleHeader] = user.Role.ToString().ToLowerInvariant()
			});
			var objects = new CachingObjectStore(new DiskObjectStore(options.Cache), new RemoteObjectStore(server));
			var repo = new Repository(objects, new RemoteViewStore(server), new RemotePathIndex(server), new RemoteLeaseStore(server), chunks,
				workspaces: new RemoteWorkspaceIndex(server));
			return (server, repo, new RemoteLanding(server));
		});
		return (person.Repo, person.Landing);
	}

	/// <summary>A token for a run of <paramref name="user"/>'s, valid for a day (Studio revokes it when the run ends); null without a service token.</summary>
	public async Task<Api.TokenIssuedReply?> IssueRunTokenAsync(StudioUser user, string runId, CancellationToken ct = default)
	{
		await OpenAsync(ct);
		return ActsForPeople
			? await connection!.PostAsync<Api.TokenIssuedReply>("tokens/issue",
				new Api.TokenIssueRequest(user.Name, user.Role.ToString().ToLowerInvariant(), $"studio run {runId}", 1), ct)
			: null;
	}

	/// <summary>Revokes a token Studio issued for a run.</summary>
	public async Task RevokeTokenAsync(string id, CancellationToken ct = default)
	{
		await OpenAsync(ct);
		await connection!.PostAsync<Api.TokenRevokeReply>("tokens/revoke", new Api.TokenRevokeRequest(id), ct);
	}

	/// <summary>The tree of a workspace's working commit, of mainline at a seq, or of mainline now.</summary>
	public async Task<ObjectId> TreeAsync(long? seq, string? workspace, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		if (!string.IsNullOrEmpty(workspace))
		{
			var state = await repository.ResolveWorkspaceAsync(workspace, ct);
			return (await repository.Objects.ReadCommitAsync(state.Record.Working, ct)).Tree;
		}

		return (seq is { } at ? await repository.MainAtSeqAsync(at, ct) : await repository.GetMainAsync(ct)).Tree;
	}

	/// <summary>Mainline's landings, newest first, from a seq (default: now).</summary>
	public async Task<IReadOnlyList<LogEntry>> LogAsync(long? from, int limit, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		var state = from is { } seq ? await repository.MainAtSeqAsync(seq, ct) : await repository.GetMainAsync(ct);
		var entries = new List<LogEntry>();
		while (entries.Count < limit)
		{
			entries.Add(Entry(state));
			if (state.Operation.Parents.Count == 0)
			{
				break;
			}

			state = await repository.MainAtAsync(state.Operation.Parents[0], ct);
		}

		var names = (await repository.Workspaces.ListAsync(false, ct: ct)).ToDictionary(summary => summary.Id, summary => summary.Name);
		return entries.Select(entry => entry with { WorkspaceName = entry.Operation.Workspace is { } id ? names.GetValueOrDefault(id) : null }).ToList();
	}

	/// <summary>One landing, and what it changed against the landing before it.</summary>
	public async Task<(LogEntry Entry, DiffSet Diff)> LandingAsync(long seq, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		var state = await repository.MainAtSeqAsync(seq, ct);
		var parent = state.Operation.Parents.Count > 0 ? await repository.MainAtAsync(state.Operation.Parents[0], ct) : null;
		var name = state.Operation.Workspace is { } workspace ? (await repository.FindWorkspaceAsync(workspace, ct))?.Name : null;
		return (Entry(state) with { WorkspaceName = name }, new DiffSet(parent?.Tree, state.Tree, await repository.Diffs.DiffAsync(parent?.Tree, state.Tree, ct: ct)));
	}

	/// <summary>The landings that changed a file, newest first, as of a seq (from mainline's path index).</summary>
	public async Task<IReadOnlyList<PathHistoryEntry>> PathHistoryAsync(string path, long? seq, int limit, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		var at = seq ?? (await repository.GetMainAsync(ct)).Seq;
		var history = new List<PathHistoryEntry>();
		while (history.Count < limit && at >= 0 && await repository.Paths.GetAsync(path, at, ct) is { } version)
		{
			history.Add(new PathHistoryEntry(version.Seq, version.Leaf, Entry(await repository.MainAtSeqAsync(version.Seq, ct))));
			at = version.Seq - 1;
		}

		return history;
	}

	/// <summary>A workspace's changes: its working tree against its base on mainline.</summary>
	public async Task<(WorkspaceState State, DiffSet Diff)> WorkspaceAsync(string reference, CancellationToken ct = default)
	{
		var repository = await OpenAsync(ct);
		var state = await repository.ResolveWorkspaceAsync(reference, ct);
		var working = (await repository.Objects.ReadCommitAsync(state.Record.Working, ct)).Tree;
		var baseTree = (await repository.Objects.ReadCommitAsync(state.Record.Base, ct)).Tree;
		return (state, new DiffSet(baseTree, working, await repository.Diffs.DiffAsync(baseTree, working, ct: ct)));
	}

	/// <summary>The text of a leaf (null for binary or larger than <paramref name="max"/> bytes).</summary>
	public async Task<string?> TextAsync(Leaf? leaf, long max = 2 * 1024 * 1024, CancellationToken ct = default)
	{
		if (leaf is null || !leaf.IsFile && leaf.Kind != EntryKind.Symlink || leaf.Size > max)
		{
			return leaf is null ? "" : null;
		}

		var bytes = await Repo.Objects.ReadContentAsync(leaf, ct);
		return Core.Text.LineDiff.IsText(bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : null;
	}

	private static LogEntry Entry(MainState state) => new(state.Seq, state.CommitId, state.Commit, state.Operation, state.Title);

	public void Dispose()
	{
		connection?.Dispose();
		foreach (var person in people.Values)
		{
			person.Server.Dispose();
		}

		gate.Dispose();
	}
}
