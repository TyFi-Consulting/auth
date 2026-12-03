using Npgsql;
using TyFi.Auth.Identity.Abstractions;

namespace TyFi.Auth.Identity.Postgres;

/// <summary>Persists identity accounts in the application's own PostgreSQL database.</summary>
public sealed class NpgsqlUserAccountStore(NpgsqlDataSource dataSource) : IUserAccountStore
{
    private readonly NpgsqlDataSource _source = dataSource ?? throw new ArgumentNullException(nameof(dataSource));
    private const string Columns = "id,email,roles,pending_code_hash,pending_code_expires_utc,pending_code_attempts,failed_login_attempts,lockout_end_utc,created_at_utc,last_login_utc,last_code_sent_utc,concurrency_stamp";

    /// <inheritdoc/>
    public Task<AuthUserRecord?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedEmail);
        return FindAsync("email = @value", normalizedEmail, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<AuthUserRecord?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        FindAsync("id = @value", Guid.Parse(userId), cancellationToken);

    private async Task<AuthUserRecord?> FindAsync(string predicate, object value, CancellationToken cancellationToken)
    {
        await using var command = _source.CreateCommand($"SELECT {Columns} FROM auth_accounts WHERE {predicate}");
        command.Parameters.AddWithValue("value", value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new AuthUserRecord
        {
            Id = reader.GetGuid(0).ToString(), Email = reader.GetString(1), Roles = [.. reader.GetFieldValue<string[]>(2)],
            PendingCodeHash = reader.IsDBNull(3) ? null : reader.GetString(3),
            PendingCodeExpiresUtc = reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
            PendingCodeAttempts = reader.GetInt32(5), FailedLoginAttempts = reader.GetInt32(6),
            LockoutEndUtc = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            CreatedUtc = reader.GetFieldValue<DateTimeOffset>(8), LastLoginUtc = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
            LastCodeSentUtc = reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10), ConcurrencyStamp = reader.GetString(11)
        };
    }

    /// <inheritdoc/>
    public async Task<AuthUserRecord> CreateAsync(AuthUserRecord user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var stamp = Guid.NewGuid().ToString("N");
        await using var command = _source.CreateCommand($"""
            INSERT INTO auth_accounts ({Columns}) VALUES (@id,@email,@roles,@hash,@expires,@attempts,@failed,@lockout,@created,@login,@sent,@stamp)
            ON CONFLICT (email) DO NOTHING
            """);
        Bind(command, user, stamp);
        command.Parameters.AddWithValue("created", user.CreatedUtc);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            return await FindByEmailAsync(user.Email, cancellationToken) ?? throw new InvalidOperationException("Conflicting account no longer exists.");
        user.ConcurrencyStamp = stamp;
        return user;
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateAsync(AuthUserRecord user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.ConcurrencyStamp);
        var stamp = Guid.NewGuid().ToString("N");
        await using var command = _source.CreateCommand("""
            UPDATE auth_accounts SET email=@email,roles=@roles,pending_code_hash=@hash,pending_code_expires_utc=@expires,
                pending_code_attempts=@attempts,failed_login_attempts=@failed,lockout_end_utc=@lockout,last_login_utc=@login,
                last_code_sent_utc=@sent,concurrency_stamp=@stamp WHERE id=@id AND concurrency_stamp=@expected
            """);
        Bind(command, user, stamp);
        command.Parameters.AddWithValue("expected", user.ConcurrencyStamp);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) return false;
        user.ConcurrencyStamp = stamp;
        return true;
    }

    private static void Bind(NpgsqlCommand command, AuthUserRecord user, string stamp)
    {
        command.Parameters.AddWithValue("id", Guid.Parse(user.Id));
        command.Parameters.AddWithValue("email", user.Email);
        command.Parameters.AddWithValue("roles", user.Roles.ToArray());
        command.Parameters.AddWithValue("hash", (object?)user.PendingCodeHash ?? DBNull.Value);
        command.Parameters.AddWithValue("expires", (object?)user.PendingCodeExpiresUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("attempts", user.PendingCodeAttempts);
        command.Parameters.AddWithValue("failed", user.FailedLoginAttempts);
        command.Parameters.AddWithValue("lockout", (object?)user.LockoutEndUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("login", (object?)user.LastLoginUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("sent", (object?)user.LastCodeSentUtc ?? DBNull.Value);
        command.Parameters.AddWithValue("stamp", stamp);
    }
}