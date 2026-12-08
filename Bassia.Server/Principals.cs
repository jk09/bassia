namespace Bassia.Server;

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Bassia.Stores;
using Microsoft.AspNetCore.Http;

/// <summary>
/// Who a request is from (bassia-43d1ca96). <see cref="Shared"/>: the server's shared token or <c>-no-auth</c>, served
/// as before per-user tokens: full access, with the identity the client claims. Otherwise the user and role of a
/// per-user token, or of the person a service token acts for (<see cref="Via"/> naming the service).
/// </summary>
internal sealed record Principal(string User, TokenRole Role, bool Shared, string? TokenId = null, string? Via = null)
{
	/// <summary>The shared token's principal: a built-in admin whose identity checks are skipped.</summary>
	public static readonly Principal SharedToken = new("server", TokenRole.Admin, true);

	/// <summary>Every caller of a server started with <c>-no-auth</c>.</summary>
	public static readonly Principal Anonymous = new("anonymous", TokenRole.Admin, true);

	/// <summary>May change the monorepo (its own workspaces at least).</summary>
	public bool CanChange => Role >= TokenRole.Contributor;

	/// <summary>May change what others own.</summary>
	public bool IsAdmin => Role is TokenRole.Admin or TokenRole.Service;

	/// <summary>Whether the identity a client claims must be this principal's.</summary>
	public bool Enforced => !Shared;

	public Api.WhoAmIReply Reply() => new(User, ServerTokens.Name(Role), Shared, TokenId, Via);

	private const string Key = "bassia.principal";

	public static Principal Of(HttpContext context) => context.Items[Key] as Principal ?? throw new InvalidOperationException("The request was not authenticated.");

	public void Attach(HttpContext context) => context.Items[Key] = this;
}

/// <summary>
/// Turns a presented bearer token into a <see cref="Principal"/>: the shared token, or a per-user token by its id,
/// checked against the stored hash. Per-user tokens are cached for a few seconds; a revocation clears them at once on
/// this node, and on the others when they hear it (<see cref="IServerEvents.Tokens"/>).
/// </summary>
internal sealed class TokenAuthenticator(ITokenStore store, string? shared)
{
	/// <summary>How long a looked-up token is trusted without asking the database again.</summary>
	public static TimeSpan CacheFor { get; set; } = TimeSpan.FromSeconds(5);

	/// <summary>How often a token's last use is written back.</summary>
	private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(1);

	private readonly ConcurrentDictionary<string, Entry> cache = new();

	private sealed record Entry(TokenInfo? Info, byte[]? Hash, DateTimeOffset Fetched)
	{
		public DateTimeOffset Touched { get; set; }
	}

	public async Task<Principal?> AuthenticateAsync(string? presented, CancellationToken ct = default)
	{
		if (presented is null)
		{
			return null;
		}

		if (shared is not null && CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(presented)), SHA256.HashData(Encoding.UTF8.GetBytes(shared))))
		{
			return Principal.SharedToken;
		}

		if (ServerTokens.IdOf(presented) is not { } id)
		{
			return null;
		}

		var now = DateTimeOffset.UtcNow;
		if (!cache.TryGetValue(id, out var entry) || now - entry.Fetched > CacheFor)
		{
			var found = await store.FindTokenAsync(id, ct);
			entry = new Entry(found?.Info, found?.Hash, now) { Touched = found?.Info.LastUsed ?? DateTimeOffset.MinValue };
			cache[id] = entry;
		}

		if (entry.Info is not { } info || entry.Hash is null || !ServerTokens.Matches(presented, entry.Hash) || !info.IsLive(now))
		{
			return null;
		}

		if (now - entry.Touched > TouchEvery)
		{
			entry.Touched = now;
			_ = TouchAsync(id, now);
		}

		return new Principal(info.User, info.Role, false, info.Id);
	}

	/// <summary>Drops a token from the cache (it was revoked here or on another node).</summary>
	public void Forget(string id) => cache.TryRemove(id, out _);

	private async Task TouchAsync(string id, DateTimeOffset when)
	{
		try
		{
			await store.TouchAsync(id, when);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException)
		{
			// The last use is a hint for whoever lists tokens; a missed write is made up for at the next use.
		}
	}
}
