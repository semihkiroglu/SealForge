using System.Collections.Concurrent;
using SealForge.Web.Auth;

namespace SealForge.Web.Services;

/// <summary>
/// Keeps a server-side, circuit-independent record of an accepted MFA step-up
/// until the normal high-risk freshness window expires. This bridges the HTTP
/// cookie refresh performed by the re-verification endpoint and the existing
/// Blazor Server circuit that triggered it.
/// </summary>
public sealed class MfaReVerificationTicketStore
{
    private readonly ConcurrentDictionary<TicketKey, DateTimeOffset> _tickets = new();
    private readonly TimeProvider _timeProvider;

    public MfaReVerificationTicketStore(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    public void MarkVerified(Guid userId, string sessionId, DateTimeOffset verifiedAt)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        _tickets[new TicketKey(userId, sessionId)] = verifiedAt;
    }

    public bool IsFresh(Guid userId, string? sessionId)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        var key = new TicketKey(userId, sessionId);
        if (!_tickets.TryGetValue(key, out var verifiedAt))
        {
            return false;
        }

        var elapsed = _timeProvider.GetUtcNow() - verifiedAt;
        if (elapsed < TimeSpan.Zero || elapsed > AuthConstants.HighRiskActionMfaFreshnessWindow)
        {
            _tickets.TryRemove(key, out _);
            return false;
        }

        return true;
    }

    private readonly record struct TicketKey(Guid UserId, string SessionId);
}
