using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Security;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Keeps persisted active rate-limit blocks in sync with the process-local
/// limiters. Only active blocks are stored: below-threshold counters are
/// intentionally process-local and may reset on restart.
///
/// Each cycle hydrates removed/foreign blocks into the local limiters, deletes
/// expired rows and audits each timeout once, then upserts the locally active
/// blocks. Failures are logged and never clear in-memory blocks, so a database
/// outage cannot turn a block into an allow.
/// </summary>
public sealed class RateLimitBlockPersistenceService : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    private readonly InMemoryInteractiveLoginRateLimiter _loginLimiter;
    private readonly InMemoryPasswordResetRateLimiter _passwordResetLimiter;
    private readonly IActiveRateLimitBlockStore _store;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<RateLimitBlockPersistenceService> _logger;

    public RateLimitBlockPersistenceService(
        InMemoryInteractiveLoginRateLimiter loginLimiter,
        InMemoryPasswordResetRateLimiter passwordResetLimiter,
        IActiveRateLimitBlockStore store,
        IServiceProvider serviceProvider,
        ILogger<RateLimitBlockPersistenceService> logger)
    {
        _loginLimiter = loginLimiter;
        _passwordResetLimiter = passwordResetLimiter;
        _store = store;
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await SynchronizeOnceAsync(stoppingToken);

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Graceful shutdown: flush active blocks so the restart keeps them.
        try
        {
            await PersistBlockedEntriesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist active rate-limit blocks during shutdown.");
        }
    }

    /// <summary>
    /// Runs one hydrate/expire/persist cycle. Exposed for tests; production
    /// execution goes through <see cref="ExecuteAsync"/>.
    /// </summary>
    internal async Task SynchronizeOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await HydrateFromStoreAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load persisted rate-limit blocks. In-memory blocks are unchanged.");
        }

        try
        {
            await RemoveExpiredPersistedBlocksAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove expired persisted rate-limit blocks.");
        }

        try
        {
            await PersistBlockedEntriesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist active rate-limit blocks. In-memory blocks are unchanged.");
        }
    }

    private async Task HydrateFromStoreAsync(CancellationToken cancellationToken)
    {
        var active = await _store.GetActiveAsync(cancellationToken);

        foreach (var block in active)
        {
            switch (block.Kind)
            {
                case RateLimitKind.LoginIp:
                    _loginLimiter.RestoreActiveBlock(
                        block.Key, BlockedEntryType.Ip, block.BlockedUntil, block.FailureCount);
                    break;
                case RateLimitKind.LoginUsername:
                    _loginLimiter.RestoreActiveBlock(
                        block.Key, BlockedEntryType.Username, block.BlockedUntil, block.FailureCount);
                    break;
                case RateLimitKind.PasswordResetConsume:
                    _passwordResetLimiter.RestoreActiveBlock(
                        block.Key, PasswordResetLimitType.Consume, block.BlockedUntil, block.FailureCount);
                    break;
                case RateLimitKind.PasswordResetGenerate:
                    _passwordResetLimiter.RestoreActiveBlock(
                        block.Key, PasswordResetLimitType.Generate, block.BlockedUntil, block.FailureCount);
                    break;
            }
        }
    }

    private async Task RemoveExpiredPersistedBlocksAsync(CancellationToken cancellationToken)
    {
        var removed = await _store.RemoveExpiredAsync(cancellationToken);
        if (removed.Count == 0)
            return;

        await using var scope = _serviceProvider.CreateAsyncScope();
        var auditService = scope.ServiceProvider.GetRequiredService<IAuditService>();

        foreach (var block in removed)
        {
            await auditService.RecordAuditAsync(
                new AuditRecord(
                    "RateLimit",
                    AuditEventTypes.RateLimitBlockExpired,
                    AuditOutcomes.Success,
                    AuditActorTypes.System,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["Kind"] = block.Kind.ToString(),
                        ["Key"] = block.Key,
                        ["BlockedUntil"] = block.BlockedUntil,
                        ["FailureCount"] = block.FailureCount
                    }),
                cancellationToken);
        }
    }

    private async Task PersistBlockedEntriesAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in _loginLimiter.GetAllBlockedEntries())
        {
            var kind = entry.Type == BlockedEntryType.Ip
                ? RateLimitKind.LoginIp
                : RateLimitKind.LoginUsername;

            await _store.SaveActiveAsync(kind, entry.Key, entry.BlockedUntil, entry.FailureCount, cancellationToken);
        }

        foreach (var entry in _passwordResetLimiter.GetAllEntries())
        {
            var kind = entry.Type == PasswordResetLimitType.Consume
                ? RateLimitKind.PasswordResetConsume
                : RateLimitKind.PasswordResetGenerate;

            await _store.SaveActiveAsync(kind, entry.Ip, entry.BlockedUntil, entry.FailureCount, cancellationToken);
        }
    }
}
