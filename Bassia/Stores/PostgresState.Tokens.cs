namespace Bassia.Stores;

using Npgsql;

/// <summary>Per-user tokens (bassia-43d1ca96): one row each, holding the SHA-256 of the secret and never the secret.</summary>
public sealed partial class PostgresState
{
	private const string TokenColumns = "id, \"user\", role, label, created, expires, last_used, revoked, issued_by";

	public async Task<IssuedToken> IssueAsync(string user, TokenRole role, string? label, DateTimeOffset? expires, string? issuedBy, CancellationToken ct = default)
	{
		if (string.IsNullOrWhiteSpace(user))
		{
			throw new ArgumentException("A token needs a user.");
		}

		expires = expires?.ToUniversalTime();
		var (id, token) = ServerTokens.New();
		var created = DateTimeOffset.UtcNow;
		await using var connection = await source.OpenConnectionAsync(ct);
		await ExecuteAsync(connection,
			$"INSERT INTO bassia_tokens (hash, {TokenColumns}) VALUES (@hash, @id, @user, @role, @label, @created, @expires, NULL, NULL, @issued_by)", null, ct,
			("hash", ServerTokens.Hash(token)), ("id", id), ("user", user.Trim()), ("role", ServerTokens.Name(role)), ("label", label),
			("created", created), ("expires", expires), ("issued_by", issuedBy));
		return new IssuedToken(new TokenInfo(id, user.Trim(), role, label, created, expires, null, null, issuedBy), token);
	}

	public async Task<IReadOnlyList<TokenInfo>> ListTokensAsync(CancellationToken ct = default)
	{
		await using var connection = await source.OpenConnectionAsync(ct);
		await using var command = new NpgsqlCommand($"SELECT {TokenColumns} FROM bassia_tokens ORDER BY created DESC, id", connection);
		await using var reader = await command.ExecuteReaderAsync(ct);
		var tokens = new List<TokenInfo>();
		while (await reader.ReadAsync(ct))
		{
			tokens.Add(ReadToken(reader));
		}

		return tokens;
	}

	public async Task<(TokenInfo Info, byte[] Hash)?> FindTokenAsync(string id, CancellationToken ct = default)
	{
		await using var connection = await source.OpenConnectionAsync(ct);
		await using var command = new NpgsqlCommand($"SELECT {TokenColumns}, hash FROM bassia_tokens WHERE id = @id", connection);
		command.Parameters.AddWithValue("id", id);
		await using var reader = await command.ExecuteReaderAsync(ct);
		return await reader.ReadAsync(ct) ? (ReadToken(reader), (byte[])reader[9]) : null;
	}

	public async Task<bool> RevokeAsync(string id, CancellationToken ct = default)
	{
		await using var connection = await source.OpenConnectionAsync(ct);
		var revoked = await ExecuteAsync(connection, "UPDATE bassia_tokens SET revoked = @now WHERE id = @id AND revoked IS NULL", null, ct,
			("id", id), ("now", DateTimeOffset.UtcNow)) > 0;
		if (revoked)
		{
			await NotifyAsync(IServerEvents.Tokens, id, ct);
		}

		return revoked;
	}

	public async Task TouchAsync(string id, DateTimeOffset when, CancellationToken ct = default)
	{
		await using var connection = await source.OpenConnectionAsync(ct);
		await ExecuteAsync(connection, "UPDATE bassia_tokens SET last_used = @when WHERE id = @id AND (last_used IS NULL OR last_used < @when)", null, ct,
			("id", id), ("when", when.ToUniversalTime()));
	}

	private static TokenInfo ReadToken(NpgsqlDataReader reader)
	{
		DateTimeOffset? Time(int column) => reader.IsDBNull(column) ? null : reader.GetFieldValue<DateTimeOffset>(column);
		return new TokenInfo(reader.GetString(0), reader.GetString(1), ServerTokens.ParseRole(reader.GetString(2)), reader.IsDBNull(3) ? null : reader.GetString(3),
			Time(4)!.Value, Time(5), Time(6), Time(7), reader.IsDBNull(8) ? null : reader.GetString(8));
	}
}
