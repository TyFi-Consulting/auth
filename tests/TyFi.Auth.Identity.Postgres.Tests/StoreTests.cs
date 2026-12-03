using Npgsql;
using Testcontainers.PostgreSql;
using TyFi.Auth.Identity.Abstractions;
using Xunit;

namespace TyFi.Auth.Identity.Postgres.Tests;

public sealed class IdentityDatabase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
    public NpgsqlDataSource Source { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        Source = NpgsqlDataSource.Create(_container.GetConnectionString());
        using var readme = typeof(IdentityDatabase).Assembly.GetManifestResourceStream("PostgresPackageReadme");
        using var reader = new StreamReader(readme!);
        var schema = System.Text.RegularExpressions.Regex.Matches(await reader.ReadToEndAsync(),
            @"(?ms)^```sql\r?\n(?<sql>.*?)^```\r?$").Single().Groups["sql"].Value;
        await using var command = Source.CreateCommand(schema);
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (Source is not null) await Source.DisposeAsync();
        await _container.DisposeAsync();
    }
}

public sealed class StoreTests(IdentityDatabase db) : IClassFixture<IdentityDatabase>
{
    private readonly NpgsqlUserAccountStore _users = new(db.Source);
    private readonly NpgsqlRefreshTokenStore _tokens = new(db.Source);
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Created = new(2025, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static AuthUserRecord User(string email) => new() { Id = Guid.NewGuid().ToString(), Email = email, CreatedUtc = Created };
    private static RefreshTokenRecord Token(string userId, string family) => new()
    {
        TokenHash = Guid.NewGuid().ToString("N"), FamilyId = family, UserId = userId, ExpiresUtc = DateTimeOffset.UtcNow.AddHours(1)
    };

    [Fact]
    public async Task Concurrent_registration_returns_one_identity_and_stale_update_preserves_winner()
    {
        var email = "registration@example.invalid";
        var results = await Task.WhenAll(_users.CreateAsync(User(email), Ct), _users.CreateAsync(User(email), Ct));
        Assert.Equal(results[0].Id, results[1].Id);
        Assert.Equal(results[0].ConcurrencyStamp, results[1].ConcurrencyStamp);
        Assert.Empty(results[0].Roles);
        var winner = (await _users.FindByEmailAsync(email, Ct))!;
        var stale = (await _users.FindByIdAsync(winner.Id, Ct))!;
        winner.Roles = ["member"];
        winner.PendingCodeHash = "hash";
        winner.PendingCodeExpiresUtc = Created.AddMinutes(7);
        winner.PendingCodeAttempts = 2;
        winner.FailedLoginAttempts = 3;
        winner.LockoutEndUtc = Created.AddMinutes(5);
        winner.LastLoginUtc = Created.AddMinutes(1);
        winner.LastCodeSentUtc = Created.AddMinutes(2);
        Assert.True(await _users.UpdateAsync(winner, Ct));
        Assert.False(await _users.UpdateAsync(stale, Ct));
        var stored = await _users.FindByIdAsync(winner.Id, Ct);
        Assert.Equivalent(winner, stored, strict: true);
        Assert.NotEqual(stale.ConcurrencyStamp, winner.ConcurrencyStamp);
    }

    [Fact]
    public async Task Rotation_has_one_winner_and_revocation_stays_within_family()
    {
        var user = await _users.CreateAsync(User("rotation@example.invalid"), Ct);
        var original = Token(user.Id, "family");
        var unrelated = Token(user.Id, "other");
        await _tokens.StoreAsync(original, Ct);
        await _tokens.StoreAsync(unrelated, Ct);
        var successors = new[] { Token(user.Id, "family"), Token(user.Id, "family") };
        var results = await Task.WhenAll(successors.Select(token => _tokens.TryRotateAsync(original.TokenHash, token, Ct)));
        Assert.Single(results, won => won);
        Assert.NotNull((await _tokens.FindByTokenHashAsync(original.TokenHash, Ct))!.RotatedUtc);
        var winner = successors[Array.IndexOf(results, true)];
        Assert.Null(await _tokens.FindByTokenHashAsync(successors[Array.IndexOf(results, false)].TokenHash, Ct));
        await _tokens.RevokeFamilyAsync("family", Ct);
        Assert.NotNull((await _tokens.FindByTokenHashAsync(winner.TokenHash, Ct))!.RevokedUtc);
        Assert.Null((await _tokens.FindByTokenHashAsync(unrelated.TokenHash, Ct))!.RevokedUtc);
        var rejected = Token(user.Id, "family");
        Assert.False(await _tokens.TryRotateAsync(winner.TokenHash, rejected, Ct));
        Assert.Null(await _tokens.FindByTokenHashAsync(rejected.TokenHash, Ct));
    }

    [Fact]
    public async Task Expired_token_cannot_rotate()
    {
        var user = await _users.CreateAsync(User("expired@example.invalid"), Ct);
        var original = Token(user.Id, "expired");
        original.ExpiresUtc = Created;
        await _tokens.StoreAsync(original, Ct);
        var next = Token(user.Id, "expired");
        Assert.False(await _tokens.TryRotateAsync(original.TokenHash, next, Ct));
        Assert.Null(await _tokens.FindByTokenHashAsync(next.TokenHash, Ct));
        Assert.Null((await _tokens.FindByTokenHashAsync(original.TokenHash, Ct))!.RotatedUtc);
    }
}