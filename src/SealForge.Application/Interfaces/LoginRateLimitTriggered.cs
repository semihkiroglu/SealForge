namespace SealForge.Application.Interfaces;

/// <summary>
/// Immutable payload emitted when an interactive-login rate limit creates a new block.
/// </summary>
public sealed record LoginRateLimitTriggered(
    string? IP,
    string? Username,
    TimeSpan BlockDuration,
    DateTimeOffset Timestamp)
{
    /// <summary>
    /// Identifies which limiter caused the event (IP, username, or both).
    /// </summary>
    public string? BlockType { get; init; }
}
