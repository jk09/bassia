namespace Bassia.Stores;

using System.Security.Cryptography;
using System.Text;

/// <summary>
/// What the holder of a server token may do (bassia-43d1ca96). Ordered by strength for <see cref="TokenRole.Reader"/>,
/// <see cref="TokenRole.Contributor"/> and <see cref="TokenRole.Admin"/>; <see cref="TokenRole.Service"/> is a client
/// that acts for others (Studio).
/// </summary>
public enum TokenRole
{
	/// <summary>Only reads.</summary>
	Reader,

	/// <summary>Changes its own workspaces and the leases they hold, and lands them.</summary>
	Contributor,

	/// <summary>Changes anyone's workspaces and leases, and manages tokens.</summary>
	Admin,

	/// <summary>
	/// A client that acts for its signed-in people (<c>X-Bassia-Act-As</c>), as them and with their role (at most admin);
	/// without the header it acts as its own user with admin rights. It may issue tokens for runs.
	/// </summary>
	Service
}

/// <summary>A per-user server token as the server lists it: never its secret.</summary>
public sealed record TokenInfo(
	string Id,
	string User,
	TokenRole Role,
	string? Label,
	DateTimeOffset Created,
	DateTimeOffset? Expires,
	DateTimeOffset? LastUsed,
	DateTimeOffset? Revoked,
	string? IssuedBy)
{
	public bool IsLive(DateTimeOffset now) => Revoked is null && (Expires is null || Expires > now);
}

/// <summary>A token just issued: its record, and the secret shown this once.</summary>
public sealed record IssuedToken(TokenInfo Info, string Token);

/// <summary>The per-user tokens of a server, kept as hashes (bassia-43d1ca96).</summary>
public interface ITokenStore
{
	/// <summary>Issues a token for <paramref name="user"/>: the secret is returned once and only its hash is stored.</summary>
	Task<IssuedToken> IssueAsync(string user, TokenRole role, string? label, DateTimeOffset? expires, string? issuedBy, CancellationToken ct = default);

	/// <summary>Every token, newest first; revoked and expired ones too.</summary>
	Task<IReadOnlyList<TokenInfo>> ListTokensAsync(CancellationToken ct = default);

	/// <summary>A token's record and the hash of its secret, by id; null when there is none.</summary>
	Task<(TokenInfo Info, byte[] Hash)?> FindTokenAsync(string id, CancellationToken ct = default);

	/// <summary>Revokes a token; false when there is no such token or it was already revoked.</summary>
	Task<bool> RevokeAsync(string id, CancellationToken ct = default);

	/// <summary>Records that a token was used (callers do so at most about once a minute per token).</summary>
	Task TouchAsync(string id, DateTimeOffset when, CancellationToken ct = default);
}

/// <summary>The shape of a per-user token: <c>bst_&lt;id&gt;_&lt;secret&gt;</c>, hex, so no command line reads it as a switch.</summary>
public static class ServerTokens
{
	public const string Prefix = "bst_";

	/// <summary>A new token id (12 hex digits) and the full token for it.</summary>
	public static (string Id, string Token) New()
	{
		var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
		return (id, $"{Prefix}{id}_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))}");
	}

	/// <summary>The id a presented token names, or null when it is not a per-user token.</summary>
	public static string? IdOf(string token)
	{
		if (!token.StartsWith(Prefix, StringComparison.Ordinal))
		{
			return null;
		}

		var end = token.IndexOf('_', Prefix.Length);
		return end > Prefix.Length ? token[Prefix.Length..end] : null;
	}

	/// <summary>What the server stores of a token: the SHA-256 of its text.</summary>
	public static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

	/// <summary>Whether a presented token matches a stored hash, in constant time.</summary>
	public static bool Matches(string token, byte[] hash) => CryptographicOperations.FixedTimeEquals(Hash(token), hash);

	public static string Name(TokenRole role) => role.ToString().ToLowerInvariant();

	public static TokenRole ParseRole(string text) => Enum.TryParse<TokenRole>(text, ignoreCase: true, out var role) && Enum.IsDefined(role)
		? role
		: throw new ArgumentException($"'{text}' is not a role: use reader, contributor, admin or service.");
}
