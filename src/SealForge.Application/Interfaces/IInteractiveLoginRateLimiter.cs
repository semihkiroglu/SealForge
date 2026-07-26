namespace SealForge.Application.Interfaces;

/// <summary>
/// Rate limiter for interactive login attempts.
/// Tracks failed attempts per IP and per username with automatic expiry.
/// Thread-safe implementation required.
/// </summary>
public interface IInteractiveLoginRateLimiter
{
    /// <summary>
    /// Increments the failed attempt count for the given IP address.
    /// Returns the current count after increment.
    /// </summary>
    int IncrementIpFailure(string ip);

    /// <summary>
    /// Increments the failed attempt count for the given username.
    /// Returns the current count after increment.
    /// </summary>
    int IncrementUsernameFailure(string username);

    /// <summary>
    /// Returns the remaining block time for the given IP.
    /// Returns <see cref="TimeSpan.Zero"/> if the IP is not currently blocked.
    /// </summary>
    TimeSpan GetRemainingIpBlockTime(string ip);

    /// <summary>
    /// Returns the remaining block time for the given username.
    /// Returns <see cref="TimeSpan.Zero"/> if the username is not currently blocked.
    /// </summary>
    TimeSpan GetRemainingUsernameBlockTime(string username);

    /// <summary>
    /// Resets failure counts and active blocks for the given IP and username.
    /// Called on successful login or manual admin unlock.
    /// </summary>
    void Reset(string ip, string username);

    /// <summary>
    /// Manually unlocks a specific blocked entry by key and type.
    /// Called from the admin unlock endpoint.
    /// </summary>
    void Unlock(string key, BlockedEntryType type);

    /// <summary>
    /// Returns all currently blocked entries for admin overview.
    /// </summary>
    IReadOnlyList<BlockedEntry> GetAllBlockedEntries();
}

/// <summary>Type of blocked entry.</summary>
public enum BlockedEntryType { Ip, Username }

/// <summary>Snapshot of a blocked entry for admin listing.</summary>
public record BlockedEntry(
    string Key,
    BlockedEntryType Type,
    DateTimeOffset BlockedUntil,
    int FailureCount);
