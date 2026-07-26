using SealForge.Application.Interfaces;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Persists interactive-login rate-limit events through the central audit service.
/// </summary>
public sealed class LoginRateLimitAuditPublisher : ILoginRateLimitAuditPublisher
{
    private readonly IAuditService _auditService;

    public LoginRateLimitAuditPublisher(IAuditService auditService)
    {
        _auditService = auditService ?? throw new ArgumentNullException(nameof(auditService));
    }

    public Task PublishAsync(
        LoginRateLimitTriggered auditEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);

        return _auditService.RecordAuditAsync(new AuditRecord(
            "InteractiveLogin",
            AuditEventTypes.LoginRateLimitTriggered,
            AuditOutcomes.Blocked,
            AuditActorTypes.Anonymous,
            SourceIp: auditEvent.IP,
            Metadata: new Dictionary<string, object?>
            {
                ["IP"] = auditEvent.IP,
                ["Username"] = auditEvent.Username,
                ["BlockDuration"] = auditEvent.BlockDuration,
                ["BlockDurationSeconds"] = auditEvent.BlockDuration.TotalSeconds,
                ["Timestamp"] = auditEvent.Timestamp,
                ["BlockType"] = auditEvent.BlockType
            }),
            cancellationToken);
    }
}
