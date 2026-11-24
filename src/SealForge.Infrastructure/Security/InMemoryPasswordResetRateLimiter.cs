using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Security;

/// <summary>
/// Thread-safe in-memory rate limiter for password reset code consumption
/// and admin code generation. Uses two independent internal trackers with
/// key-prefixed entries, built on the same <see cref="InMemoryInteractiveLoginRateLimiter"/>
/// pattern for consistency.
/// </summary>
public sealed class InMemoryPasswordResetRateLimiter : IPasswordResetRateLimiter
{
    private readonly InMemoryInteractiveLoginRateLimiter _consumeLimiter;
    private readonly InMemoryInteractiveLoginRateLimiter _generateLimiter;

    private const string ConsumeKeyPrefix = "pr-consume:";
    private const string GenerateKeyPrefix = "pr-generate:";

    /// <param name="consumeMaxFailures">Max failed consumption attempts before block (default 10).</param>
    /// <param name="generateMaxRequests">Max code generations before block (default 20).</param>
    /// <param name="windowSeconds">Window in seconds for counting (default 900 = 15 min).</param>
    /// <param name="blockDurationSeconds">Block duration in seconds (default 900 = 15 min).</param>
    public InMemoryPasswordResetRateLimiter(
        int consumeMaxFailures = 10,
        int generateMaxRequests = 20,
        int windowSeconds = 900,
        int blockDurationSeconds = 900)
    {
        _consumeLimiter = new InMemoryInteractiveLoginRateLimiter(
            maxFailures: consumeMaxFailures,
            failureWindowSeconds: windowSeconds,
            blockDurationSeconds: blockDurationSeconds);

        _generateLimiter = new InMemoryInteractiveLoginRateLimiter(
            maxFailures: generateMaxRequests,
            failureWindowSeconds: windowSeconds,
            blockDurationSeconds: blockDurationSeconds);
    }

    /// <inheritdoc />
    public bool IsConsumeAllowed(string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        var remaining = _consumeLimiter.GetRemainingIpBlockTime(ConsumeKey(ip));
        return remaining <= TimeSpan.Zero;
    }

    /// <inheritdoc />
    public PasswordResetRateLimitStatus RecordFailedConsume(string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        var key = ConsumeKey(ip);
        var wasBlocked = _consumeLimiter.GetRemainingIpBlockTime(key) > TimeSpan.Zero;
        var count = _consumeLimiter.IncrementIpFailure(key);
        var remaining = _consumeLimiter.GetRemainingIpBlockTime(key);
        var isBlocked = remaining > TimeSpan.Zero;

        return new PasswordResetRateLimitStatus(
            IsBlocked: isBlocked,
            RemainingBlockTime: remaining,
            FailureCount: count,
            NewlyBlocked: !wasBlocked && isBlocked);
    }

    /// <inheritdoc />
    public void RecordSuccessfulConsume(string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        _consumeLimiter.Reset(ConsumeKey(ip), string.Empty);
    }

    /// <inheritdoc />
    public bool IsGenerateAllowed(string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        var remaining = _generateLimiter.GetRemainingIpBlockTime(GenerateKey(ip));
        return remaining <= TimeSpan.Zero;
    }

    /// <inheritdoc />
    public PasswordResetRateLimitStatus RecordCodeGeneration(string ip)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);
        var key = GenerateKey(ip);
        var wasBlocked = _generateLimiter.GetRemainingIpBlockTime(key) > TimeSpan.Zero;
        var count = _generateLimiter.IncrementIpFailure(key);
        var remaining = _generateLimiter.GetRemainingIpBlockTime(key);
        var isBlocked = remaining > TimeSpan.Zero;

        return new PasswordResetRateLimitStatus(
            IsBlocked: isBlocked,
            RemainingBlockTime: remaining,
            FailureCount: count,
            NewlyBlocked: !wasBlocked && isBlocked);
    }

    /// <inheritdoc />
    public IReadOnlyList<PasswordResetBlockedEntry> GetAllEntries()
    {
        var entries = new List<PasswordResetBlockedEntry>();

        foreach (var entry in _consumeLimiter.GetAllBlockedEntries())
        {
            if (entry.Key.StartsWith(ConsumeKeyPrefix, StringComparison.Ordinal))
            {
                var ip = entry.Key[ConsumeKeyPrefix.Length..];
                entries.Add(new PasswordResetBlockedEntry(
                    ip, PasswordResetLimitType.Consume, entry.BlockedUntil, entry.FailureCount));
            }
        }

        foreach (var entry in _generateLimiter.GetAllBlockedEntries())
        {
            if (entry.Key.StartsWith(GenerateKeyPrefix, StringComparison.Ordinal))
            {
                var ip = entry.Key[GenerateKeyPrefix.Length..];
                entries.Add(new PasswordResetBlockedEntry(
                    ip, PasswordResetLimitType.Generate, entry.BlockedUntil, entry.FailureCount));
            }
        }

        return entries;
    }

    /// <inheritdoc />
    public void Unlock(string ip, PasswordResetLimitType type)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);

        if (type == PasswordResetLimitType.Consume)
        {
            _consumeLimiter.Unlock(ConsumeKey(ip), BlockedEntryType.Ip);
        }
        else
        {
            _generateLimiter.Unlock(GenerateKey(ip), BlockedEntryType.Ip);
        }
    }

    /// <summary>
    /// Restores an already-active password-reset block, for example after a Web restart.
    /// </summary>
    public void RestoreActiveBlock(
        string ip,
        PasswordResetLimitType type,
        DateTimeOffset blockedUntil,
        int failureCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ip);

        if (type == PasswordResetLimitType.Consume)
        {
            _consumeLimiter.RestoreActiveBlock(ConsumeKey(ip), BlockedEntryType.Ip, blockedUntil, failureCount);
        }
        else
        {
            _generateLimiter.RestoreActiveBlock(GenerateKey(ip), BlockedEntryType.Ip, blockedUntil, failureCount);
        }
    }

    private static string ConsumeKey(string ip) => $"{ConsumeKeyPrefix}{ip}";
    private static string GenerateKey(string ip) => $"{GenerateKeyPrefix}{ip}";
}
