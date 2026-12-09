namespace Bassia.Stores;

using System.Text.Json;
using System.Text.Json.Serialization;
using Bassia.Core.Model;
using Bassia.Core.Storage;
using Bassia.Core.Version;

/// <summary>
/// The wire format of the client-server protocol: JSON with snake_case names for calls, raw bytes for objects. Ids are
/// hex strings. The same records are used by <c>bassia-server</c> and by the remote stores of a clone.
/// </summary>
public static class Api
{
	public const string Prefix = "/api/v1";

	public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
	{
		PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		Converters = { new ObjectIdConverter(), new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
	};

	public sealed class ObjectIdConverter : JsonConverter<ObjectId>
	{
		public override ObjectId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ObjectId.Parse(reader.GetString()!);

		public override void Write(Utf8JsonWriter writer, ObjectId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Hex);
	}

	public sealed record Info(string Server, string Version, int ChunkMin, int ChunkAverage, int ChunkMax, string Storage);

	/// <summary>What <c>GET /</c> tells anyone, token or not: which service this is and where its API lives.</summary>
	public sealed record ServiceReply(string Service, string Version, string Api, string Health);

	public sealed record HeadReply(ObjectId? Head);

	public sealed record HeadEntry(string Name, ObjectId Head);

	public sealed record AdvanceRequest(string Name, ObjectId? Expected, ObjectId Next);

	public sealed record AdvanceReply(bool Success, ObjectId? Current);

	public sealed record DeleteHeadRequest(string Name, ObjectId Expected);

	public sealed record IdsRequest(IReadOnlyList<ObjectId> Ids);

	public sealed record HaveReply(IReadOnlyList<bool> Have);

	public sealed record StatReply(long Length);

	public sealed record UploadRequest(IReadOnlyList<ObjectId> Ids, IReadOnlyList<long> Lengths);

	public sealed record UrlEntry(ObjectId Id, string? Url, DateTimeOffset Expires);

	public sealed record UrlsReply(IReadOnlyList<UrlEntry> Urls);

	/// <summary>A tree and the trees below it, down to <see cref="Depth"/> levels, at most <see cref="Limit"/> trees (<c>/trees/subtree</c>).</summary>
	public sealed record SubtreeRequest(ObjectId Root, int Depth, int Limit);

	/// <summary>The trees along a path: the root, then the directory named by each of <see cref="Names"/> (<c>/trees/path</c>).</summary>
	public sealed record TreePathRequest(ObjectId Root, IReadOnlyList<string> Names);

	/// <summary>The current mainline head, its seq and commit (GetHead).</summary>
	public sealed record MainReply(ObjectId Head, long Seq, ObjectId Commit, ObjectId Tree);

	public sealed record LeafDto(EntryKind Kind, ObjectId Id, long Size, bool Executable)
	{
		public Leaf ToLeaf() => new(Kind, Id, Size, Executable);

		public static LeafDto? From(Leaf? leaf) => leaf is null ? null : new LeafDto(leaf.Kind, leaf.Id, leaf.Size, leaf.Executable);
	}

	public sealed record VersionDto(string Path, long Seq, LeafDto? Leaf)
	{
		public PathVersion ToVersion() => new(Path, Seq, Leaf?.ToLeaf());

		public static VersionDto From(PathVersion version) => new(version.Path, version.Seq, LeafDto.From(version.Leaf));
	}

	public sealed record ListingDto(string Path, bool IsDirectory, VersionDto? Version);

	public sealed record StatPathsRequest(IReadOnlyList<string> Paths, long Seq);

	public sealed record StatPathsReply(IReadOnlyList<VersionDto?> Versions);

	public sealed record ApplyRequest(long Seq, IReadOnlyList<ChangeDto> Changes);

	public sealed record ChangeDto(string Path, LeafDto? Leaf);

	public sealed record SeqReply(long Seq);

	public sealed record AcquireRequest(string Prefix, LeaseMode Mode, string Owner, double TtlSeconds, double WaitSeconds, string? Run);

	public sealed record LeaseReply(Lease? Lease, IReadOnlyList<Lease> Blocking);

	public sealed record RenewRequest(string Id, long Token, double TtlSeconds);

	public sealed record ReleaseRequest(string Id, long Token);

	/// <summary>Deliver a subtree line's landings to mainline (<c>POST lines/deliver</c>).</summary>
	public sealed record DeliverRequest(string Line, string? Agent, bool DryRun, IReadOnlyList<LeaseToken>? Leases);

	public sealed record LandRequestDto(string Workspace, bool Strict, IReadOnlyList<string>? ReadSet, IReadOnlyList<LeaseToken>? Leases, bool Keep, bool DryRun, string? Agent)
	{
		public LandRequest ToRequest() => new(Workspace, Strict, ReadSet, Leases, Keep, DryRun, Agent);

		public static LandRequestDto From(LandRequest request) =>
			new(request.Workspace, request.Strict, request.ReadSet, request.Leases, request.Keep, request.DryRun, request.Agent);
	}

	/// <summary>A change pushed to watchers: a landing (with the prefixes it touched) or a workspace that moved.</summary>
	public sealed record WatchEvent(string Kind, long? Seq = null, IReadOnlyList<string>? Prefixes = null, string? Workspace = null, DateTimeOffset? Time = null);

	public sealed record ErrorReply(string Error);

	/// <summary>A request made by a service token for someone else: their user name (bassia-43d1ca96).</summary>
	public const string ActAsHeader = "X-Bassia-Act-As";

	/// <summary>The role of the person a service token acts for: reader, contributor (the default) or admin.</summary>
	public const string ActAsRoleHeader = "X-Bassia-Act-As-Role";

	/// <summary>
	/// Who the server takes the caller for. <c>Shared</c>: the server's shared token (or <c>-no-auth</c>), whose identity
	/// is the client's own <c>user.id</c>, as before per-user tokens. <c>Via</c>: the service acting for <c>User</c>.
	/// </summary>
	public sealed record WhoAmIReply(string User, string Role, bool Shared, string? TokenId = null, string? Via = null);

	public sealed record TokenIssueRequest(string User, string Role, string? Label = null, double? ExpiresDays = null);

	public sealed record TokenReply(string Id, string User, string Role, string? Label, DateTimeOffset Created, DateTimeOffset? Expires,
		DateTimeOffset? LastUsed, DateTimeOffset? Revoked, string? IssuedBy)
	{
		public static TokenReply From(TokenInfo info) =>
			new(info.Id, info.User, ServerTokens.Name(info.Role), info.Label, info.Created, info.Expires, info.LastUsed, info.Revoked, info.IssuedBy);
	}

	/// <summary>A token just issued: the secret, shown this once.</summary>
	public sealed record TokenIssuedReply(string Token, TokenReply Info);

	public sealed record TokenRevokeRequest(string Id);

	public sealed record TokenRevokeReply(bool Revoked);

	/// <summary>
	/// On a batched fetch's reply: how many of the ids asked for the server did not look at, because the reply had
	/// reached its size budget. They come last in the request; the client asks for them again.
	/// </summary>
	public const string TruncatedHeader = "X-Bassia-Truncated";

	public sealed record WorkspacesRequest(IReadOnlyList<string> Ids);

	/// <summary>
	/// Many objects in one body: for each, its 32-byte id, its length (4 bytes, little-endian) and its bytes. Used by
	/// <c>/objects/fetch</c> (the reply) and <c>/objects/put</c> (the request); compressed in transit when both sides can.
	/// </summary>
	public static class Frames
	{
		public const string MediaType = "application/vnd.bassia.objects";

		public static byte[] Write(IEnumerable<(ObjectId Id, ReadOnlyMemory<byte> Bytes)> objects)
		{
			using var stream = new MemoryStream();
			Span<byte> length = stackalloc byte[4];
			foreach (var (id, bytes) in objects)
			{
				stream.Write(id.ToBytes());
				System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
				stream.Write(length);
				stream.Write(bytes.Span);
			}

			return stream.ToArray();
		}

		public static List<(ObjectId Id, ReadOnlyMemory<byte> Bytes)> Read(ReadOnlyMemory<byte> body)
		{
			var result = new List<(ObjectId, ReadOnlyMemory<byte>)>();
			var offset = 0;
			while (offset < body.Length)
			{
				if (body.Length - offset < ObjectId.Bytes + 4)
				{
					throw new InvalidDataException("A truncated object frame.");
				}

				var id = ObjectId.FromBytes(body.Span.Slice(offset, ObjectId.Bytes));
				var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body.Span.Slice(offset + ObjectId.Bytes, 4));
				offset += ObjectId.Bytes + 4;
				if (length < 0 || length > body.Length - offset)
				{
					throw new InvalidDataException("A truncated object frame.");
				}

				result.Add((id, body.Slice(offset, length)));
				offset += length;
			}

			return result;
		}
	}
}
