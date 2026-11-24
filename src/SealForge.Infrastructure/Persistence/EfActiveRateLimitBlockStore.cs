using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Persistence;

/// <summary>
/// PostgreSQL-backed store for active rate-limit blocks. Registered as a
/// singleton: every operation opens its own short-lived scope so the store can
/// be used from singletons, Blazor circuits and background workers alike.
/// Non-relational test providers are a no-op; the in-memory limiters remain
/// authoritative there.
/// </summary>
public sealed class EfActiveRateLimitBlockStore : IActiveRateLimitBlockStore
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;

    public EfActiveRateLimitBlockStore(IServiceScopeFactory scopeFactory, TimeProvider timeProvider)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
    }

    public async Task SaveActiveAsync(
        RateLimitKind kind,
        string key,
        DateTimeOffset blockedUntil,
        int failureCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        if (!db.Database.IsRelational())
            return;

        var now = _timeProvider.GetUtcNow();
        var kindName = kind.ToString();
        var normalizedKey = RateLimitKeys.Normalize(key);

        // Single-statement upsert: concurrency-safe across application instances
        // and idempotent for the periodic reconcile loop.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO active_rate_limit_blocks ("Kind", "KeyNormalized", "Key", "FailureCount", "BlockedUntil", "CreatedAt")
            VALUES ({kindName}, {normalizedKey}, {key}, {failureCount}, {blockedUntil}, {now})
            ON CONFLICT ("Kind", "KeyNormalized") DO UPDATE
            SET "Key" = EXCLUDED."Key",
                "FailureCount" = GREATEST(active_rate_limit_blocks."FailureCount", EXCLUDED."FailureCount"),
                "BlockedUntil" = GREATEST(active_rate_limit_blocks."BlockedUntil", EXCLUDED."BlockedUntil")
            """, cancellationToken);
    }

    public async Task RemoveAsync(
        RateLimitKind kind,
        string key,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        if (!db.Database.IsRelational())
            return;

        var kindName = kind.ToString();
        var normalizedKey = RateLimitKeys.Normalize(key);
        await db.ActiveRateLimitBlocks
            .Where(row => row.Kind == kindName && row.KeyNormalized == normalizedKey)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ActiveRateLimitBlockInfo>> GetActiveAsync(
        CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        if (!db.Database.IsRelational())
            return Array.Empty<ActiveRateLimitBlockInfo>();

        var now = _timeProvider.GetUtcNow();
        var rows = await db.ActiveRateLimitBlocks
            .AsNoTracking()
            .Where(row => row.BlockedUntil > now)
            .Select(row => new { row.Kind, row.Key, row.BlockedUntil, row.FailureCount })
            .ToListAsync(cancellationToken);

        var active = new List<ActiveRateLimitBlockInfo>(rows.Count);
        foreach (var row in rows)
        {
            if (Enum.TryParse<RateLimitKind>(row.Kind, out var kind))
                active.Add(new ActiveRateLimitBlockInfo(kind, row.Key, row.BlockedUntil, row.FailureCount));
        }

        return active;
    }

    public async Task<IReadOnlyList<ActiveRateLimitBlockInfo>> RemoveExpiredAsync(
        CancellationToken cancellationToken = default)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        if (!db.Database.IsRelational())
            return Array.Empty<ActiveRateLimitBlockInfo>();

        var now = _timeProvider.GetUtcNow();
        var expired = await db.ActiveRateLimitBlocks
            .AsNoTracking()
            .Where(row => row.BlockedUntil <= now)
            .Select(row => new { row.Kind, row.KeyNormalized, row.Key, row.BlockedUntil, row.FailureCount })
            .ToListAsync(cancellationToken);

        var removed = new List<ActiveRateLimitBlockInfo>(expired.Count);
        foreach (var row in expired)
        {
            // Conditional delete keeps concurrent instances from auditing the
            // same timeout twice: only the instance that removed the row reports it.
            var deleted = await db.ActiveRateLimitBlocks
                .Where(candidate =>
                    candidate.Kind == row.Kind &&
                    candidate.KeyNormalized == row.KeyNormalized &&
                    candidate.BlockedUntil <= now)
                .ExecuteDeleteAsync(cancellationToken);

            if (deleted > 0 && Enum.TryParse<RateLimitKind>(row.Kind, out var kind))
                removed.Add(new ActiveRateLimitBlockInfo(kind, row.Key, row.BlockedUntil, row.FailureCount));
        }

        return removed;
    }
}
