using Npgsql;
using TyFi.Auth.Identity.Abstractions;

namespace TyFi.Auth.Identity.Postgres;

/// <summary>Stores hashed refresh tokens and atomically rotates active tokens in PostgreSQL.</summary>
public sealed class NpgsqlRefreshTokenStore(NpgsqlDataSource dataSource) : IRefreshTokenStore
{
    private readonly NpgsqlDataSource _source = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    private const string Columns = "token_hash,family_id,account_id,expires_utc,rotated_utc,revoked_utc";
    private const string Values = "@hash,@family,@account,@expires,@rotated,@revoked";

    /// <inheritdoc/>
    public async Task StoreAsync(RefreshTokenRecord token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);
        await using var command = _source.CreateCommand($"INSERT INTO auth_refresh_tokens ({Columns}) VALUES ({Values})");
        Bind(command, token);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<RefreshTokenRecord?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        await using var command = _source.CreateCommand($"SELECT {Columns} FROM auth_refresh_tokens WHERE token_hash=@hash");
        command.Parameters.AddWithValue("hash", tokenHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new RefreshTokenRecord
        {
            TokenHash = reader.GetString(0), FamilyId = reader.GetString(1), UserId = reader.GetGuid(2).ToString(),
            ExpiresUtc = reader.GetFieldValue<DateTimeOffset>(3), RotatedUtc = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            RevokedUtc = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5)
        };
    }

    /// <inheritdoc/>
    public async Task RevokeFamilyAsync(string familyId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(familyId);
        await using var command = _source.CreateCommand("UPDATE auth_refresh_tokens SET revoked_utc=now() WHERE family_id=@family AND revoked_utc IS NULL");
        command.Parameters.AddWithValue("family", familyId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Retires an active token and stores its successor in one PostgreSQL statement.</summary>
    /// <remarks>The insert reads from the update's RETURNING result. Only the request that marks
    /// the original as rotated can insert a successor; if the insert fails, the update rolls back too.</remarks>
    /// <param name="oldTokenHash">Hash of the token being exchanged.</param>
    /// <param name="newToken">Successor belonging to the same account and token family.</param>
    /// <param name="cancellationToken">Cancels the database operation.</param>
    /// <returns>True if the exchange succeeded; false if no active, unexpired token matched.</returns>
    public async Task<bool> TryRotateAsync(string oldTokenHash, RefreshTokenRecord newToken, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldTokenHash);
        ArgumentNullException.ThrowIfNull(newToken);
        await using var command = _source.CreateCommand($"""
            WITH rotated AS (
                UPDATE auth_refresh_tokens SET rotated_utc=now()
                WHERE token_hash=@old AND rotated_utc IS NULL AND revoked_utc IS NULL AND expires_utc>now()
                    AND family_id=@family AND account_id=@account RETURNING token_hash
            ) INSERT INTO auth_refresh_tokens ({Columns}) SELECT {Values} FROM rotated
            """);
        Bind(command, newToken);
        command.Parameters.AddWithValue("old", oldTokenHash);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>Binds the token fields shared by initial issuance and rotation. The account ID
    /// is bound as a PostgreSQL UUID; unset rotation and revocation timestamps become SQL NULL.</summary>
    /// <param name="command">The insert or rotation command to parameterize, without executing it.</param>
    /// <param name="token">The token record to persist, containing its hash rather than its plaintext value.</param>
    private static void Bind(NpgsqlCommand command, RefreshTokenRecord token)
    {
        command.Parameters.AddWithValue("hash", token.TokenHash);
        command.Parameters.AddWithValue("family", token.FamilyId);
        command.Parameters.AddWithValue("account", Guid.Parse(token.UserId));
        command.Parameters.AddWithValue("expires", token.ExpiresUtc);
        command.Parameters.AddWithValue("rotated", (object?)token.RotatedUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("revoked", (object?)token.RevokedUtc ?? DBNull.Value);
    }
}