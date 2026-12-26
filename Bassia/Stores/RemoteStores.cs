namespace Bassia.Stores;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;

/// <summary>Says which server could not be reached, and where, instead of the socket's bare "Connection refused".</summary>
internal sealed class ReachHandler(string url, HttpMessageHandler inner) : DelegatingHandler(inner)
{
	protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
	{
		try
		{
			return await base.SendAsync(request, ct);
		}
		catch (HttpRequestException ex)
		{
			throw new HttpRequestException(ex.HttpRequestError, $"Cannot reach the bassia-server at {url}: {ex.Message.TrimEnd('.')}. Is it running, and is the address right?", ex, ex.StatusCode);
		}
	}
}

/// <summary>A connection to a <c>bassia-server</c>: its base URL and the optional token (the server's shared one or a per-user one).</summary>
public sealed class ServerConnection : IDisposable
{
	/// <summary>Chunks at least this large go to blob storage directly on a signed URL.</summary>
	public const int DirectTransferThreshold = 256 * 1024;

	/// <param name="headers">Sent with every API call (not with signed blob URLs): a service's <see cref="Api.ActAsHeader"/> for the person it acts for.</param>
	public ServerConnection(string url, string? token = null, HttpMessageHandler? handler = null, IReadOnlyDictionary<string, string>? headers = null)
	{
		BaseUrl = url.TrimEnd('/');
		// Replies are compressed by the server when asked (structural objects and JSON compress well).
		Http = handler is null
			? new HttpClient(new ReachHandler(BaseUrl, new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }))
			: new HttpClient(new ReachHandler(BaseUrl, handler), false);
		Http.BaseAddress = new Uri(BaseUrl + "/");
		Http.Timeout = TimeSpan.FromMinutes(10);
		if (token is not null)
		{
			Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
		}

		foreach (var (name, value) in headers ?? new Dictionary<string, string>())
		{
			Http.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
		}

		// Signed blob URLs carry their own authorization and may point at another host (S3).
		Blobs = handler is null ? new HttpClient() : new HttpClient(handler, false);
		Blobs.Timeout = TimeSpan.FromMinutes(10);
	}

	public string BaseUrl { get; }

	public HttpClient Http { get; }

	public HttpClient Blobs { get; }

	private const string StatusKey = "http-status";

	/// <summary>The HTTP status behind a failure this connection reported; null for one the server did not answer.</summary>
	public static HttpStatusCode? StatusOf(Exception exception) => exception.Data[StatusKey] as HttpStatusCode?;

	/// <summary>Whether <paramref name="url"/> can be a server's address: absolute, http or https.</summary>
	public static bool IsUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

	public static string Path(string relative) => Api.Prefix.TrimStart('/') + "/" + relative;

	public async Task<T> GetAsync<T>(string relative, CancellationToken ct = default)
	{
		using var response = await Http.GetAsync(Path(relative), ct);
		await EnsureAsync(response, ct);
		return (await response.Content.ReadFromJsonAsync<T>(Api.Json, ct))!;
	}

	public async Task<T> PostAsync<T>(string relative, object body, CancellationToken ct = default)
	{
		using var response = await Http.PostAsJsonAsync(Path(relative), body, Api.Json, ct);
		await EnsureAsync(response, ct);
		return (await response.Content.ReadFromJsonAsync<T>(Api.Json, ct))!;
	}

	public async Task PostAsync(string relative, object body, CancellationToken ct = default)
	{
		using var response = await Http.PostAsJsonAsync(Path(relative), body, Api.Json, ct);
		await EnsureAsync(response, ct);
	}

	public static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
	{
		if (response.IsSuccessStatusCode)
		{
			return;
		}

		string message;
		try
		{
			message = (await response.Content.ReadFromJsonAsync<Api.ErrorReply>(Api.Json, ct))?.Error ?? response.ReasonPhrase ?? "";
		}
		catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException or InvalidOperationException)
		{
			message = response.ReasonPhrase ?? "";
		}

		throw new VersionException(response.StatusCode == HttpStatusCode.Unauthorized
			? "The server refused the request: " + (response.RequestMessage?.Headers.Authorization is null
				? "it needs a token. "
				: "this clone's token is wrong, expired or revoked. ") + "Set server.token ('bassia config set server.token <token>') or BASSIA_SERVER_TOKEN."
			: $"The server answered {(int)response.StatusCode}: {message}") { Data = { [StatusKey] = response.StatusCode } };
	}

	public void Dispose()
	{
		Http.Dispose();
		Blobs.Dispose();
	}
}

/// <summary>
/// Objects on the server. Structural objects go through the server, which validates them; large chunks are uploaded
/// directly to blob storage on signed URLs, and large reads are redirected there, so the server never proxies file
/// bytes. Reads of whole objects are verified against their ids.
/// </summary>
public sealed class RemoteObjectStore(ServerConnection server) : IObjectStore, IObjectBatchReader, IObjectBatchWriter
{
	/// <summary>
	/// Many small objects in one request (<c>/objects/fetch</c>); the server leaves out what it lacks and what is too
	/// large to batch, which is then read on its direct URL.
	/// </summary>
	public async Task<IReadOnlyDictionary<ObjectId, ReadOnlyMemory<byte>>> ReadManyAsync(IReadOnlyList<ObjectId> ids, CancellationToken ct = default)
	{
		var result = new Dictionary<ObjectId, ReadOnlyMemory<byte>>();
		foreach (var part in ids.Distinct().Chunk(1000))
		{
			// A reply holds what fits its size budget and says how many ids at the end it did not look at: those are asked for again.
			for (IReadOnlyList<ObjectId> asking = part; asking.Count > 0;)
			{
				using var response = await server.Http.PostAsJsonAsync(ServerConnection.Path("objects/fetch"), new Api.IdsRequest(asking), Api.Json, ct);
				await ServerConnection.EnsureAsync(response, ct);
				foreach (var (id, bytes) in Api.Frames.Read(await response.Content.ReadAsByteArrayAsync(ct)))
				{
					result[id] = bytes;
				}

				var left = response.Headers.TryGetValues(Api.TruncatedHeader, out var values) && int.TryParse(values.FirstOrDefault(), out var count) ? count : 0;
				asking = left > 0 && left < asking.Count ? asking.Skip(asking.Count - left).ToList() : [];
			}
		}

		return result;
	}

	/// <summary>Many small objects in one request (<c>/objects/put</c>); large ones still go on their direct URLs.</summary>
	public async Task PutManyAsync(IReadOnlyList<(ObjectId Id, ReadOnlyMemory<byte> Bytes)> objects, CancellationToken ct = default)
	{
		var small = objects.Where(item => item.Bytes.Length < ServerConnection.DirectTransferThreshold).ToList();
		const int BatchBytes = 8 * 1024 * 1024;
		var batch = new List<(ObjectId, ReadOnlyMemory<byte>)>();
		var size = 0;
		async Task FlushAsync()
		{
			if (batch.Count == 0)
			{
				return;
			}

			using var content = new ByteArrayContent(Api.Frames.Write(batch));
			content.Headers.ContentType = new MediaTypeHeaderValue(Api.Frames.MediaType);
			using var response = await server.Http.PostAsync(ServerConnection.Path("objects/put"), content, ct);
			await ServerConnection.EnsureAsync(response, ct);
			batch.Clear();
			size = 0;
		}

		foreach (var item in small)
		{
			if (size + item.Bytes.Length > BatchBytes)
			{
				await FlushAsync();
			}

			batch.Add(item);
			size += item.Bytes.Length;
		}

		await FlushAsync();
		foreach (var (id, bytes) in objects.Where(item => item.Bytes.Length >= ServerConnection.DirectTransferThreshold))
		{
			await PutAsync(id, bytes, ct);
		}
	}

	public async ValueTask<IReadOnlyList<bool>> HasAsync(IReadOnlyList<ObjectId> ids, CancellationToken ct = default)
	{
		var result = new List<bool>(ids.Count);
		foreach (var batch in ids.Chunk(1000))
		{
			result.AddRange((await server.PostAsync<Api.HaveReply>("objects/have", new Api.IdsRequest(batch), ct)).Have);
		}

		return result;
	}

	public async ValueTask<ObjectStat?> StatAsync(ObjectId id, CancellationToken ct = default)
	{
		using var response = await server.Http.GetAsync(ServerConnection.Path($"objects/{id.Hex}/stat"), ct);
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		await ServerConnection.EnsureAsync(response, ct);
		return new ObjectStat(id, (await response.Content.ReadFromJsonAsync<Api.StatReply>(Api.Json, ct))!.Length);
	}

	public async ValueTask<ReadOnlyMemory<byte>?> ReadAsync(ObjectId id, ByteRange? range = null, CancellationToken ct = default)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, ServerConnection.Path($"objects/{id.Hex}"));
		if (range is { Length: > 0 } r)
		{
			request.Headers.Range = new RangeHeaderValue(r.Offset, r.Offset + r.Length - 1);
		}

		using var response = await server.Http.SendAsync(request, ct);
		if (response.StatusCode == HttpStatusCode.NotFound)
		{
			return null;
		}

		await ServerConnection.EnsureAsync(response, ct);
		return await response.Content.ReadAsByteArrayAsync(ct);
	}

	public async ValueTask PutAsync(ObjectId id, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
	{
		if (bytes.Length >= ServerConnection.DirectTransferThreshold)
		{
			var ticket = await BeginUploadAsync(id, bytes.Length, ct);
			if (ticket.Url is { } url)
			{
				using var direct = new ByteArrayContent(bytes.ToArray());
				using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = direct };
				// Azure Blob Storage needs the blob type on a SAS upload; S3 and the server's own blob URLs ignore it.
				request.Headers.TryAddWithoutValidation("x-ms-blob-type", "BlockBlob");
				using var put = await server.Blobs.SendAsync(request, ct);
				await ServerConnection.EnsureAsync(put, ct);
				return;
			}
		}

		using var content = new ByteArrayContent(bytes.ToArray());
		content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
		using var response = await server.Http.PutAsync(ServerConnection.Path($"objects/{id.Hex}"), content, ct);
		await ServerConnection.EnsureAsync(response, ct);
	}

	public async ValueTask<UploadTicket> BeginUploadAsync(ObjectId id, long length, CancellationToken ct = default)
	{
		var reply = await server.PostAsync<Api.UrlsReply>("objects/upload-urls", new Api.UploadRequest([id], [length]), ct);
		var entry = reply.Urls.Single();
		return new UploadTicket(id, entry.Url is null ? null : new Uri(entry.Url), entry.Expires);
	}
}

/// <summary>
/// Trees on the server, over the <c>/trees</c> calls: a path, a subtree or a set of trees comes back in one round trip as
/// canonical encodings, each checked against its id here.
/// </summary>
public sealed class RemoteTreeStore(ServerConnection server) : ITreeStore
{
	public async ValueTask<IReadOnlyList<bool>> HasAsync(IReadOnlyList<ObjectId> ids, CancellationToken ct = default)
	{
		var result = new List<bool>(ids.Count);
		foreach (var batch in ids.Chunk(1000))
		{
			result.AddRange((await server.PostAsync<Api.HaveReply>("trees/have", new Api.IdsRequest(batch), ct)).Have);
		}

		return result;
	}

	public async Task<IReadOnlyDictionary<ObjectId, Tree>> GetManyAsync(IReadOnlyList<ObjectId> ids, CancellationToken ct = default)
	{
		var result = new Dictionary<ObjectId, Tree>();
		foreach (var part in ids.Distinct().Chunk(1000))
		{
			foreach (var (id, tree) in await ReadAsync("trees/fetch", new Api.IdsRequest(part), ct))
			{
				result[id] = tree;
			}
		}

		return result;
	}

	public async Task<IReadOnlyDictionary<ObjectId, Tree>> GetSubtreesAsync(ObjectId root, int depth, int limit, CancellationToken ct = default) =>
		await ReadAsync("trees/subtree", new Api.SubtreeRequest(root, depth, limit), ct);

	public async Task<IReadOnlyDictionary<ObjectId, Tree>> GetPathAsync(ObjectId root, IReadOnlyList<string> names, CancellationToken ct = default) =>
		await ReadAsync("trees/path", new Api.TreePathRequest(root, names), ct);

	public async Task PutManyAsync(IReadOnlyList<(ObjectId Id, Tree Tree)> trees, CancellationToken ct = default)
	{
		const int BatchBytes = 8 * 1024 * 1024;
		var batch = new List<(ObjectId, ReadOnlyMemory<byte>)>();
		var size = 0;
		async Task FlushAsync()
		{
			if (batch.Count == 0)
			{
				return;
			}

			using var content = new ByteArrayContent(Api.Frames.Write(batch));
			content.Headers.ContentType = new MediaTypeHeaderValue(Api.Frames.MediaType);
			using var response = await server.Http.PostAsync(ServerConnection.Path("trees/put"), content, ct);
			await ServerConnection.EnsureAsync(response, ct);
			batch.Clear();
			size = 0;
		}

		foreach (var (id, tree) in trees)
		{
			var bytes = ObjectCodec.Encode(tree);
			if (size + bytes.Length > BatchBytes)
			{
				await FlushAsync();
			}

			batch.Add((id, bytes));
			size += bytes.Length;
		}

		await FlushAsync();
	}

	private async Task<IReadOnlyDictionary<ObjectId, Tree>> ReadAsync(string call, object body, CancellationToken ct)
	{
		using var response = await server.Http.PostAsJsonAsync(ServerConnection.Path(call), body, Api.Json, ct);
		await ServerConnection.EnsureAsync(response, ct);
		var result = new Dictionary<ObjectId, Tree>();
		foreach (var (id, bytes) in Api.Frames.Read(await response.Content.ReadAsByteArrayAsync(ct)))
		{
			if (ObjectId.Of(bytes.Span) != id)
			{
				throw new VersionException($"Tree {id.Short} read from the server does not match its id.");
			}

			result[id] = ObjectCodec.Decode<Tree>(bytes);
		}

		return result;
	}
}

/// <summary>Heads on the server: every compare-and-swap is decided there.</summary>
public sealed class RemoteViewStore(ServerConnection server) : IViewStore
{
	public async ValueTask<ObjectId?> GetHeadAsync(HeadName name, CancellationToken ct = default) =>
		(await server.GetAsync<Api.HeadReply>($"heads/{Uri.EscapeDataString(name.Value)}", ct)).Head;

	public async ValueTask<HeadUpdate> AdvanceHeadAsync(HeadName name, ObjectId? expected, ObjectId next, CancellationToken ct = default)
	{
		var reply = await server.PostAsync<Api.AdvanceReply>("heads/advance", new Api.AdvanceRequest(name.Value, expected, next), ct);
		return new HeadUpdate(reply.Success, reply.Current);
	}

	public async IAsyncEnumerable<(HeadName Name, ObjectId Head)> ListHeadsAsync(string prefix = "", [EnumeratorCancellation] CancellationToken ct = default)
	{
		foreach (var entry in await server.GetAsync<List<Api.HeadEntry>>($"heads?prefix={Uri.EscapeDataString(prefix)}", ct))
		{
			yield return (new HeadName(entry.Name), entry.Head);
		}
	}

	public async ValueTask<bool> DeleteHeadAsync(HeadName name, ObjectId expected, CancellationToken ct = default) =>
		(await server.PostAsync<Api.AdvanceReply>("heads/delete", new Api.DeleteHeadRequest(name.Value, expected), ct)).Success;
}

/// <summary>
/// The server's workspace registry as a client sees it: workspaces are listed and found in one call each, and a
/// workspace head moves through the server, which records it. Candidates are the server's: a client reconciles nothing.
/// </summary>
public sealed class RemoteWorkspaceIndex(ServerConnection server) : IWorkspaceIndex
{
	public async ValueTask<HeadUpdate> AdvanceAsync(ObjectId? expected, WorkspaceSummary next, CancellationToken ct = default)
	{
		var reply = await server.PostAsync<Api.AdvanceReply>("heads/advance", new Api.AdvanceRequest(HeadName.Workspace(next.Id).Value, expected, next.Head), ct);
		return new HeadUpdate(reply.Success, reply.Current);
	}

	public async ValueTask<bool> RemoveAsync(string workspace, ObjectId expected, CancellationToken ct = default) =>
		(await server.PostAsync<Api.AdvanceReply>("heads/delete", new Api.DeleteHeadRequest(HeadName.Workspace(workspace).Value, expected), ct)).Success;

	public async Task<IReadOnlyList<WorkspaceSummary>> ListAsync(bool open, int limit = int.MaxValue, DateTimeOffset? before = null, CancellationToken ct = default) =>
		await server.GetAsync<List<WorkspaceSummary>>(
			$"workspaces?open={(open ? "true" : "false")}&limit={limit}{(before is { } time ? "&before=" + Uri.EscapeDataString(time.ToUniversalTime().ToString("O")) : "")}", ct);

	public async Task<IReadOnlyList<WorkspaceSummary>> GetAsync(IReadOnlyList<string> ids, CancellationToken ct = default) =>
		ids.Count == 0 ? [] : await server.PostAsync<List<WorkspaceSummary>>("workspaces/get", new Api.WorkspacesRequest(ids), ct);

	public async Task<IReadOnlyList<WorkspaceSummary>> FindAsync(string reference, CancellationToken ct = default) =>
		await server.GetAsync<List<WorkspaceSummary>>($"workspaces/find?reference={Uri.EscapeDataString(reference)}", ct);

	public async Task<IReadOnlyList<string>> StaleAsync(long seq, string policyPath, CancellationToken ct = default) =>
		await server.GetAsync<List<string>>($"workspaces/stale?seq={seq}", ct);

	public ValueTask<HeadUpdate> AdvanceCandidateAsync(string workspace, ObjectId? expected, CandidateSummary? next, CancellationToken ct = default) =>
		throw new VersionException("Reconciled candidates are kept by the server; a client does not store them.");

	public Task<IReadOnlyList<(HeadName Name, ObjectId Head)>> UnindexedAsync(CancellationToken ct = default) =>
		Task.FromResult<IReadOnlyList<(HeadName, ObjectId)>>([]);

	public ValueTask RecordAsync(WorkspaceSummary summary, CandidateSummary? candidate, CancellationToken ct = default) => ValueTask.CompletedTask;

	public ValueTask PruneAsync(CancellationToken ct = default) => ValueTask.CompletedTask;
}

/// <summary>Mainline's path index on the server (StatPaths, ChangedSince); only the server's landing service applies to it.</summary>
public sealed class RemotePathIndex(ServerConnection server) : IPathIndex
{
	/// <summary>Paths per <c>/paths/stat</c> request.</summary>
	public const int StatBatch = 5_000;

	public async ValueTask<PathVersion?> GetAsync(string path, long seq, CancellationToken ct = default) =>
		(await GetManyAsync([path], seq, ct))[0];

	/// <summary>Many paths in one request per batch of <see cref="StatBatch"/>.</summary>
	public async ValueTask<IReadOnlyList<PathVersion?>> GetManyAsync(IReadOnlyList<string> paths, long seq, CancellationToken ct = default)
	{
		var versions = new List<PathVersion?>(paths.Count);
		for (var start = 0; start < paths.Count; start += StatBatch)
		{
			var batch = paths.Skip(start).Take(StatBatch).ToList();
			var reply = await server.PostAsync<Api.StatPathsReply>("paths/stat", new Api.StatPathsRequest(batch, seq), ct);
			versions.AddRange(reply.Versions.Select(version => version?.ToVersion()));
		}

		return versions;
	}

	public async IAsyncEnumerable<PathListing> ListAsync(string dir, long seq, [EnumeratorCancellation] CancellationToken ct = default)
	{
		foreach (var item in await server.GetAsync<List<Api.ListingDto>>($"paths/list?dir={Uri.EscapeDataString(dir)}&seq={seq}", ct))
		{
			yield return new PathListing(item.Path, item.IsDirectory, item.Version?.ToVersion());
		}
	}

	public async IAsyncEnumerable<PathVersion> ChangedSinceAsync(string prefix, long afterSeq, [EnumeratorCancellation] CancellationToken ct = default)
	{
		foreach (var item in await server.GetAsync<List<Api.VersionDto>>($"paths/changed?prefix={Uri.EscapeDataString(prefix)}&after={afterSeq}", ct))
		{
			yield return item.ToVersion();
		}
	}

	/// <summary>The landing at a seq, in one call; null from a server that does not keep the mainline index (the caller then walks the log).</summary>
	public async ValueTask<MainlineEntry?> GetEntryAsync(long seq, CancellationToken ct = default) =>
		(await ListEntriesAsync(seq, 1, ct)).FirstOrDefault(entry => entry.Seq == seq);

	public async Task<IReadOnlyList<MainlineEntry>> ListEntriesAsync(long fromSeq, int count, CancellationToken ct = default)
	{
		using var response = await server.Http.GetAsync(ServerConnection.Path($"main/log?from={fromSeq}&count={count}"), ct);
		if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			return [];
		}

		await ServerConnection.EnsureAsync(response, ct);
		return (await response.Content.ReadFromJsonAsync<List<MainlineEntry>>(Api.Json, ct))!;
	}

	public ValueTask RecordEntriesAsync(IReadOnlyList<MainlineEntry> entries, CancellationToken ct = default) =>
		throw new VersionException("The mainline index is kept by the server.");

	public async ValueTask<long> EntryCountAsync(CancellationToken ct = default)
	{
		using var response = await server.Http.GetAsync(ServerConnection.Path("main/indexed"), ct);
		if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			return 0;
		}

		await ServerConnection.EnsureAsync(response, ct);
		return (await response.Content.ReadFromJsonAsync<Api.SeqReply>(Api.Json, ct))!.Seq;
	}

	public ValueTask ApplyAsync(long seq, IReadOnlyList<PathChange> changes, MainlineEntry? entry = null, CancellationToken ct = default) =>
		throw new VersionException("Only the server's landing service changes the path index.");

	public async ValueTask<long> IndexedSeqAsync(CancellationToken ct = default) => (await server.GetAsync<Api.SeqReply>("paths/indexed", ct)).Seq;
}

/// <summary>Leases on the server; waiting happens there.</summary>
public sealed class RemoteLeaseStore(ServerConnection server) : ILeaseStore
{
	public async ValueTask<LeaseResult> AcquireAsync(LeaseRequest request, CancellationToken ct = default)
	{
		var reply = await server.PostAsync<Api.LeaseReply>("leases/acquire",
			new Api.AcquireRequest(request.Prefix, request.Mode, request.Owner, request.Ttl.TotalSeconds, request.Wait.TotalSeconds, request.Run), ct);
		return new LeaseResult(reply.Lease, reply.Blocking);
	}

	public async ValueTask<Lease?> RenewAsync(string id, long token, TimeSpan ttl, CancellationToken ct = default) =>
		(await server.PostAsync<Api.LeaseReply>("leases/renew", new Api.RenewRequest(id, token, ttl.TotalSeconds), ct)).Lease;

	public async ValueTask ReleaseAsync(string id, long token, CancellationToken ct = default) =>
		await server.PostAsync("leases/release", new Api.ReleaseRequest(id, token), ct);

	public async ValueTask<IReadOnlyList<Lease>> ListAsync(string? prefix = null, CancellationToken ct = default) =>
		await server.GetAsync<List<Lease>>(prefix is null ? "leases" : $"leases?prefix={Uri.EscapeDataString(prefix)}", ct);

	public async ValueTask<Lease?> GetAsync(string id, CancellationToken ct = default) =>
		(await server.GetAsync<Api.LeaseReply>($"leases/{Uri.EscapeDataString(id)}", ct)).Lease;
}

/// <summary>Landing on the server: the only place mainline advances for a clone.</summary>
public sealed class RemoteLanding(ServerConnection server) : ILanding, ILineDelivery
{
	public Task<LandResult> LandAsync(LandRequest request, CancellationToken ct = default) =>
		server.PostAsync<LandResult>("land", Api.LandRequestDto.From(request), ct);

	public Task<LandResult> DeliverAsync(string line, string? agent, bool dryRun = false, IReadOnlyList<LeaseToken>? leases = null, CancellationToken ct = default) =>
		server.PostAsync<LandResult>("lines/deliver", new Api.DeliverRequest(line, agent, dryRun, leases), ct);
}

/// <summary>The server's live conflict overview, which its reconciler keeps current.</summary>
public sealed class RemoteConflictOverview(ServerConnection server) : IConflictOverviewSource
{
	public Task<ConflictOverview> OverviewAsync(CancellationToken ct = default) => server.GetAsync<ConflictOverview>("conflicts", ct);
}
