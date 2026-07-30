using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public enum AdminMfaStepUpOutcome
{
    Accepted,
    InvalidCode,
    CredentialUnavailable,
    RateLimited
}

public sealed record AdminMfaStepUpVerificationResult(
    AdminMfaStepUpOutcome Outcome,
    TimeSpan? RemainingBlockTime = null);

/// <summary>
/// Verifies a stale admin MFA session before an MFA reset. TOTP validation and
/// consumption are delegated to the shared verifier; failed step-up attempts
/// are strictly limited by both actor account and session.
/// </summary>
public sealed class AdminMfaResetStepUpService
{
    private readonly SealForgeDbContext _db;
    private readonly ITotpVerificationService _totpVerificationService;
    private readonly IAdminMfaStepUpRateLimiter _rateLimiter;
    private readonly IAuditService _auditService;

    public AdminMfaResetStepUpService(
        SealForgeDbContext db,
        ITotpVerificationService totpVerificationService,
        IAdminMfaStepUpRateLimiter rateLimiter,
        IAuditService auditService)
    {
        _db = db;
        _totpVerificationService = totpVerificationService;
        _rateLimiter = rateLimiter;
        _auditService = auditService;
    }

    public async Task<AdminMfaStepUpVerificationResult> VerifyAsync(
        Guid adminUserId,
        string sessionId,
        Guid targetUserId,
        string totpCode,
        CancellationToken cancellationToken = default)
    {
        var currentLimit = _rateLimiter.GetStatus(adminUserId, sessionId);
        if (currentLimit.IsBlocked)
        {
            await AuditDeniedAsync(
                adminUserId,
                targetUserId,
                "StepUpRateLimited",
                AuditOutcomes.RateLimited,
                cancellationToken);
            return new AdminMfaStepUpVerificationResult(
                AdminMfaStepUpOutcome.RateLimited,
                currentLimit.RemainingBlockTime);
        }

        var mfaStateId = await _db.MfaStates
            .AsNoTracking()
            .Where(state => state.UserId == adminUserId && state.Enrolled && !state.ResetRequired)
            .Select(state => (Guid?)state.Id)
            .SingleOrDefaultAsync(cancellationToken);

        var verification = mfaStateId is null
            ? new TotpVerificationResult(TotpVerificationOutcome.CredentialUnavailable, null)
            : await _totpVerificationService.VerifyAndConsumeAsync(
                mfaStateId.Value,
                totpCode,
                cancellationToken);

        if (verification.Outcome == TotpVerificationOutcome.Accepted)
        {
            _rateLimiter.Reset(adminUserId, sessionId);
            return new AdminMfaStepUpVerificationResult(AdminMfaStepUpOutcome.Accepted);
        }

        var failureState = _rateLimiter.RegisterFailure(adminUserId, sessionId);
        await AuditDeniedAsync(
            adminUserId,
            targetUserId,
            verification.Outcome.ToString(),
            AuditOutcomes.Denied,
            cancellationToken);

        if (failureState.NewlyBlocked)
        {
            await _auditService.RecordAuditAsync(new AuditRecord(
                "MfaReset",
                AuditEventTypes.MfaResetStepUpLockout,
                AuditOutcomes.RateLimited,
                AuditActorTypes.AdminUser,
                ActorUserId: adminUserId,
                Metadata: new Dictionary<string, object?>
                {
                    ["TargetUserId"] = targetUserId,
                    ["FailureCount"] = failureState.FailureCount
                }),
                cancellationToken);
        }

        if (failureState.IsBlocked)
        {
            return new AdminMfaStepUpVerificationResult(
                AdminMfaStepUpOutcome.RateLimited,
                failureState.RemainingBlockTime);
        }

        var outcome = verification.Outcome == TotpVerificationOutcome.CredentialUnavailable
            ? AdminMfaStepUpOutcome.CredentialUnavailable
            : AdminMfaStepUpOutcome.InvalidCode;
        return new AdminMfaStepUpVerificationResult(outcome);
    }

    private Task AuditDeniedAsync(
        Guid adminUserId,
        Guid targetUserId,
        string reason,
        string outcome,
        CancellationToken cancellationToken)
        => _auditService.RecordAuditAsync(new AuditRecord(
            "MfaReset",
            AuditEventTypes.MfaResetDenied,
            outcome,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["TargetUserId"] = targetUserId,
                ["Reason"] = reason
            }),
            cancellationToken);
}
