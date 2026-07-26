using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using SealForge.Application.Interfaces;

namespace SealForge.Web.Auth;

/// <summary>
/// The reason a cookie session was rejected by lifecycle validation.
/// </summary>
public enum SessionExpiryReason
{
    None,
    SessionTimeout,
    IdleExpiry
}

/// <summary>
/// Result of validating the lifecycle claims carried by an interactive session cookie.
/// </summary>
public readonly record struct SessionValidationResult(
    bool IsValid,
    SessionExpiryReason ExpiryReason);

/// <summary>
/// Validates and renews interactive session lifecycle claims.
///
/// The cookie itself is non-persistent, has a fixed absolute expiration, and has
/// sliding expiration disabled. These claims provide the idle timeout while the
/// absolute lifetime remains bounded even when the cookie is renewed.
/// </summary>
public sealed class SessionManagementService
{
    private const string AuditCategory = "SessionManagement";

    private readonly IAuditService _auditService;
    private readonly ILogger<SessionManagementService> _logger;

    public SessionManagementService(
        IAuditService auditService,
        ILogger<SessionManagementService> logger)
    {
        _auditService = auditService;
        _logger = logger;
    }

    /// <summary>
    /// Validates the absolute lifetime and idle timeout claims in an interactive
    /// principal. Expiry is audited exactly once for the failing validation path.
    /// </summary>
    public Task<SessionValidationResult> ValidateAsync(
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken = default)
    {
        return ValidateAsync(principal, DateTimeOffset.UtcNow, cancellationToken);
    }

    /// <summary>
    /// Deterministic overload used by tests and by the cookie validation event.
    /// </summary>
    public async Task<SessionValidationResult> ValidateAsync(
        ClaimsPrincipal? principal,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (principal is null)
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.SessionTimeout,
                "SessionPrincipalMissing",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.SessionTimeout);
        }

        if (!TryReadTimestamp(principal, AuthConstants.SessionCreatedAtClaim, out var sessionCreatedAt))
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.SessionTimeout,
                "SessionCreatedAtMissingOrInvalid",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.SessionTimeout);
        }

        if (sessionCreatedAt > now)
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.SessionTimeout,
                "SessionCreatedAtInFuture",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.SessionTimeout);
        }

        if (now - sessionCreatedAt > AuthConstants.SessionAbsoluteLifetime)
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.SessionTimeout,
                "AbsoluteLifetimeExceeded",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.SessionTimeout);
        }

        if (!TryReadTimestamp(principal, AuthConstants.LastActivityAtClaim, out var lastActivityAt))
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.IdleExpiry,
                "LastActivityAtMissingOrInvalid",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.IdleExpiry);
        }

        if (lastActivityAt > now)
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.IdleExpiry,
                "LastActivityAtInFuture",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.IdleExpiry);
        }

        if (now - lastActivityAt > AuthConstants.SessionIdleTimeout)
        {
            await AuditExpiryAsync(
                principal,
                AuditEventTypes.IdleExpiry,
                "IdleTimeoutExceeded",
                cancellationToken);
            return new SessionValidationResult(false, SessionExpiryReason.IdleExpiry);
        }

        return new SessionValidationResult(true, SessionExpiryReason.None);
    }

    /// <summary>
    /// Replaces all existing last-activity claims with the current UTC timestamp.
    /// The cookie validation event sets <c>ShouldRenew</c> after this mutation,
    /// so the refreshed claim is persisted without enabling sliding expiration.
    /// </summary>
    public static bool RefreshLastActivityClaim(ClaimsPrincipal? principal, DateTimeOffset now)
    {
        if (principal?.Identity is not ClaimsIdentity identity)
        {
            return false;
        }

        foreach (var claim in identity.FindAll(AuthConstants.LastActivityAtClaim).ToList())
        {
            identity.RemoveClaim(claim);
        }

        identity.AddClaim(new Claim(
            AuthConstants.LastActivityAtClaim,
            now.ToString("O", CultureInfo.InvariantCulture)));
        return true;
    }

    private async Task AuditExpiryAsync(
        ClaimsPrincipal? principal,
        string eventType,
        string reason,
        CancellationToken cancellationToken)
    {
        var actorUserId = TryGetActorUserId(principal);
        var actorType = actorUserId.HasValue
            ? AuditActorTypes.User
            : AuditActorTypes.Anonymous;

        try
        {
            await _auditService.RecordAuditAsync(
                new AuditRecord(
                    AuditCategory,
                    eventType,
                    AuditOutcomes.Denied,
                    actorType,
                    ActorUserId: actorUserId,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["Reason"] = reason
                    }),
                cancellationToken);
        }
        catch (Exception ex)
        {
            // Session validation must fail closed even if the audit store is
            // temporarily unavailable; do not turn an expired cookie into 500.
            _logger.LogError(
                ex,
                "Failed to persist session expiry audit event {EventType} ({Reason})",
                eventType,
                reason);
        }
    }

    private static Guid? TryGetActorUserId(ClaimsPrincipal? principal)
    {
        var rawUserId = principal?.FindFirst(AuthConstants.AdminUserIdClaim)?.Value
            ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;

        return Guid.TryParse(rawUserId, out var userId)
            ? userId
            : null;
    }

    private static bool TryReadTimestamp(
        ClaimsPrincipal principal,
        string claimType,
        out DateTimeOffset timestamp)
    {
        timestamp = default;
        var rawValue = principal.FindFirst(claimType)?.Value;
        return !string.IsNullOrWhiteSpace(rawValue)
            && DateTimeOffset.TryParse(
                rawValue,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out timestamp);
    }
}
