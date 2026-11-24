namespace SealForge.Application.Interfaces;

/// <summary>
/// Persists only currently active rate-limit blocks so that a principal which is
/// already blocked stays blocked across Web restarts. Below-threshold failure
/// counters are intentionally not persisted.
/// </summary>
public interface IActiveRateLimitBlockStore
{
    /// <summary>
    /// Adds or extends an active block. The same key and kind never create a
    /// second row; the furthest block expiry wins.
    /// </summary>
    Task SaveActiveAsync(
        RateLimitKind kind,
        string key,
        DateTimeOffset blockedUntil,
        int failureCount,
        CancellationToken cancellationToken = default);

    /// <summary>Removes the active block for the given kind and key, if any.</summary>
    Task RemoveAsync(RateLimitKind kind, string key, CancellationToken cancellationToken = default);

    /// <summary>Returns all active blocks that have not expired yet.</summary>
    Task<IReadOnlyList<ActiveRateLimitBlockInfo>> GetActiveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes expired blocks and returns the ones this caller removed, so the
    /// caller can audit each timeout exactly once.
    /// </summary>
    Task<IReadOnlyList<ActiveRateLimitBlockInfo>> RemoveExpiredAsync(CancellationToken cancellationToken = default);
}

/// <summary>Snapshot of a persisted active rate-limit block.</summary>
public sealed record ActiveRateLimitBlockInfo(
    RateLimitKind Kind,
    string Key,
    DateTimeOffset BlockedUntil,
    int FailureCount);

/// <summary>Shared normalization for persisted rate-limit keys.</summary>
public static class RateLimitKeys
{
    /// <summary>
    /// The in-memory limiters compare keys with <see cref="StringComparer.OrdinalIgnoreCase"/>,
    /// so the persisted lookup key is upper-cased. The display key keeps its original casing.
    /// </summary>
    public static string Normalize(string key) => key.Trim().ToUpperInvariant();
}
