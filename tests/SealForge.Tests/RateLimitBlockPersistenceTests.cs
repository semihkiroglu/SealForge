using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Security;
using SealForge.Infrastructure.Services;
using Testcontainers.PostgreSql;

namespace SealForge.Tests;

/// <summary>
/// Active blocked entries are the only rate-limit state that survives a Web
/// restart. Below-threshold counters stay process-local.
/// </summary>
public sealed class RateLimitBlockPersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = PostgreSqlFixture.CreateContainer();
    private readonly RecordingAuditService _audit = new();
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        var connectionString = _container.GetConnectionString();

        var options = PostgreSqlFixture.CreateOptions(connectionString);
        await using (var db = new SealForgeDbContext(options))
        {
            await db.Database.MigrateAsync();
        }

        var services = new ServiceCollection();
        services.AddDbContext<SealForgeDbContext>(builder => builder.UseNpgsql(connectionString));
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IAuditService>(_audit);
        services.AddSingleton<IActiveRateLimitBlockStore, EfActiveRateLimitBlockStore>();
        _provider = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _container.DisposeAsync();
    }

    [Fact]
    public async Task Store_RoundTripsAllFourKindsAndIsolatesThem()
    {
        var store = CreateStore();
        var until = DateTimeOffset.UtcNow.AddMinutes(10);

        await store.SaveActiveAsync(RateLimitKind.LoginIp, "203.0.113.7", until, 5);
        await store.SaveActiveAsync(RateLimitKind.LoginUsername, "alice", until, 5);
        await store.SaveActiveAsync(RateLimitKind.PasswordResetConsume, "198.51.100.9", until, 10);
        await store.SaveActiveAsync(RateLimitKind.PasswordResetGenerate, "198.51.100.10", until, 20);

        var active = await CreateStore().GetActiveAsync();

        Assert.Equal(4, active.Count);
        Assert.Contains(active, e => e.Kind == RateLimitKind.LoginIp && e.Key == "203.0.113.7" && e.FailureCount == 5);
        Assert.Contains(active, e => e.Kind == RateLimitKind.LoginUsername && e.Key == "alice");
        Assert.Contains(active, e => e.Kind == RateLimitKind.PasswordResetConsume && e.Key == "198.51.100.9" && e.FailureCount == 10);
        Assert.Contains(active, e => e.Kind == RateLimitKind.PasswordResetGenerate && e.Key == "198.51.100.10" && e.FailureCount == 20);
    }

    [Fact]
    public async Task Store_SameKeyDifferentKinds_StaysSeparate()
    {
        var store = CreateStore();
        var until = DateTimeOffset.UtcNow.AddMinutes(10);

        await store.SaveActiveAsync(RateLimitKind.LoginIp, "203.0.113.7", until, 5);
        await store.SaveActiveAsync(RateLimitKind.PasswordResetGenerate, "203.0.113.7", until, 20);

        var active = await store.GetActiveAsync();

        Assert.Equal(2, active.Count);
        Assert.Contains(active, e => e.Kind == RateLimitKind.LoginIp);
        Assert.Contains(active, e => e.Kind == RateLimitKind.PasswordResetGenerate);
    }

    [Fact]
    public async Task Store_KeysAreCaseInsensitive_AndRemoveDeletesOnlyRequestedKind()
    {
        var store = CreateStore();
        var until = DateTimeOffset.UtcNow.AddMinutes(10);

        await store.SaveActiveAsync(RateLimitKind.LoginUsername, "Alice", until, 5);
        await store.SaveActiveAsync(RateLimitKind.LoginIp, "alice", until, 5);

        var active = await store.GetActiveAsync();
        Assert.Equal(2, active.Count);
        Assert.Contains(active, e => e.Kind == RateLimitKind.LoginUsername && e.Key == "Alice");

        await store.RemoveAsync(RateLimitKind.LoginUsername, "ALICE");

        active = await CreateStore().GetActiveAsync();
        Assert.Single(active);
        Assert.Equal(RateLimitKind.LoginIp, active[0].Kind);
    }

    [Fact]
    public async Task RemoveExpired_DeletesOnlyExpiredRowsAndReportsThemOnce()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;

        await store.SaveActiveAsync(RateLimitKind.LoginIp, "expired-ip", now.AddSeconds(-1), 5);
        await store.SaveActiveAsync(RateLimitKind.LoginIp, "active-ip", now.AddMinutes(10), 5);

        var removed = await store.RemoveExpiredAsync();

        Assert.Single(removed);
        Assert.Equal("expired-ip", removed[0].Key);
        Assert.Empty(await store.RemoveExpiredAsync());

        var active = await store.GetActiveAsync();
        Assert.Single(active);
        Assert.Equal("active-ip", active[0].Key);
    }

    [Fact]
    public async Task BelowThresholdFailures_AreNotPersisted()
    {
        var login = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5, failureWindowSeconds: 300, blockDurationSeconds: 900);
        for (var i = 0; i < 4; i++)
        {
            login.IncrementIpFailure("192.0.2.44");
        }

        await CreateService(login, new InMemoryPasswordResetRateLimiter()).SynchronizeOnceAsync(CancellationToken.None);

        Assert.Empty(await CreateStore().GetActiveAsync());
    }

    [Fact]
    public async Task ActiveBlocks_ForAllFourKinds_SurviveAFreshLimiterInstance()
    {
        var login = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5, failureWindowSeconds: 300, blockDurationSeconds: 900);
        for (var i = 0; i < 5; i++)
        {
            login.IncrementIpFailure("203.0.113.7");
            login.IncrementUsernameFailure("alice");
        }

        var passwordReset = new InMemoryPasswordResetRateLimiter(
            consumeMaxFailures: 10, generateMaxRequests: 20, windowSeconds: 900, blockDurationSeconds: 900);
        for (var i = 0; i < 10; i++)
        {
            passwordReset.RecordFailedConsume("198.51.100.9");
        }
        for (var i = 0; i < 20; i++)
        {
            passwordReset.RecordCodeGeneration("198.51.100.10");
        }

        await CreateService(login, passwordReset).SynchronizeOnceAsync(CancellationToken.None);

        // Simulate a Web restart: fresh in-memory limiters, same database.
        var restartedLogin = new InMemoryInteractiveLoginRateLimiter(maxFailures: 5, failureWindowSeconds: 300, blockDurationSeconds: 900);
        var restartedPasswordReset = new InMemoryPasswordResetRateLimiter(
            consumeMaxFailures: 10, generateMaxRequests: 20, windowSeconds: 900, blockDurationSeconds: 900);

        await CreateService(restartedLogin, restartedPasswordReset).SynchronizeOnceAsync(CancellationToken.None);

        Assert.True(restartedLogin.GetRemainingIpBlockTime("203.0.113.7") > TimeSpan.Zero);
        Assert.True(restartedLogin.GetRemainingUsernameBlockTime("alice") > TimeSpan.Zero);
        Assert.False(restartedPasswordReset.IsConsumeAllowed("198.51.100.9"));
        Assert.False(restartedPasswordReset.IsGenerateAllowed("198.51.100.10"));

        // Unrelated principals stay allowed.
        Assert.Equal(TimeSpan.Zero, restartedLogin.GetRemainingIpBlockTime("203.0.113.8"));
        Assert.True(restartedPasswordReset.IsConsumeAllowed("198.51.100.11"));
    }

    [Fact]
    public async Task ExpiredBlock_RemovesTheRowAndWritesOneAuditEvent()
    {
        var store = CreateStore();
        var now = DateTimeOffset.UtcNow;
        await store.SaveActiveAsync(RateLimitKind.PasswordResetConsume, "198.51.100.9", now.AddSeconds(-1), 10);

        await CreateService(
            new InMemoryInteractiveLoginRateLimiter(),
            new InMemoryPasswordResetRateLimiter()).SynchronizeOnceAsync(CancellationToken.None);

        Assert.Empty(await CreateStore().GetActiveAsync());

        var expired = Assert.Single(_audit.Records, r => r.EventType == AuditEventTypes.RateLimitBlockExpired);
        Assert.Equal(AuditOutcomes.Success, expired.Outcome);
        Assert.Equal(AuditActorTypes.System, expired.ActorType);
        Assert.NotNull(expired.Metadata);
        Assert.Equal("198.51.100.9", expired.Metadata!["Key"]);
        Assert.Equal(nameof(RateLimitKind.PasswordResetConsume), expired.Metadata!["Kind"]);
    }

    private EfActiveRateLimitBlockStore CreateStore() =>
        new(_provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

    private RateLimitBlockPersistenceService CreateService(
        InMemoryInteractiveLoginRateLimiter login,
        InMemoryPasswordResetRateLimiter passwordReset) =>
        new(login, passwordReset, CreateStore(), _provider, NullLogger<RateLimitBlockPersistenceService>.Instance);

    private sealed class RecordingAuditService : IAuditService
    {
        private readonly List<AuditRecord> _records = new();

        public IReadOnlyList<AuditRecord> Records
        {
            get
            {
                lock (_records)
                {
                    return _records.ToList();
                }
            }
        }

        public Task RecordAuditAsync(AuditRecord record, CancellationToken cancellationToken = default)
        {
            lock (_records)
            {
                _records.Add(record);
            }

            return Task.CompletedTask;
        }

        public Task RecordAccessAsync(AccessRecord record, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}
