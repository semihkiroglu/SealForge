using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminSigningAssignmentManagementService(
    SealForgeDbContext db,
    IAdminActionAuthorizationService authorizationService,
    ISessionAuthorizationGuard sessionGuard,
    IAuditService auditService,
    ICertificateKeyVerifier keyVerifier) : ISigningAssignmentManagementService
{
    public Task<SigningAssignmentManagementResult> CreateAsync(SigningAssignmentChange change, CancellationToken cancellationToken = default)
        => SaveAsync(null, change, cancellationToken);

    public Task<SigningAssignmentManagementResult> UpdateAsync(Guid assignmentId, SigningAssignmentChange change, CancellationToken cancellationToken = default)
        => SaveAsync(assignmentId, change, cancellationToken);

    private async Task<SigningAssignmentManagementResult> SaveAsync(Guid? id, SigningAssignmentChange change, CancellationToken ct)
    {
        var guard = await sessionGuard.AuthorizeAsync("SigningPermission", requireAdmin: true, requireMfaFresh: true, ct);
        var auth = await authorizationService.GetCurrentAsync();
        if (!guard.IsAuthorized || !auth.IsAdmin || !auth.IsMfaAuthenticated || !auth.IsMfaFresh ||
            !Guid.TryParse(auth.AdminUserId, out var adminId) ||
            !await db.Users.AsNoTracking().AnyAsync(u => u.Id == adminId && u.IsAdmin && u.Enabled, ct))
            return SigningAssignmentManagementResult.Failure("A fresh MFA-authenticated administrator session is required.");
        var assignment = id.HasValue ? await db.SigningAssignments.SingleOrDefaultAsync(p => p.Id == id, ct) : null;
        if (id.HasValue && assignment is null)
            return SigningAssignmentManagementResult.Failure("Signing permission was not found.");
        if (string.IsNullOrWhiteSpace(change.Name) || change.Name.Trim().Length > 255)
            return SigningAssignmentManagementResult.Failure("Permission name is required and must not exceed 255 characters.");
        if (change.UserId.HasValue == change.ApiClientId.HasValue || change.UserId == Guid.Empty || change.ApiClientId == Guid.Empty)
            return SigningAssignmentManagementResult.Failure("Exactly one user or client must be assigned.");
        if (change.UserId.HasValue && !await db.Users.AsNoTracking().AnyAsync(u => u.Id == change.UserId && (!change.Enabled || u.Enabled), ct))
            return SigningAssignmentManagementResult.Failure("Assigned user was not found or is disabled.");
        if (change.ApiClientId.HasValue)
        {
            var client = await db.ApiClients.AsNoTracking().SingleOrDefaultAsync(
                c => c.Id == change.ApiClientId && c.DeletedAt == null && (!change.Enabled || c.Enabled), ct);
            if (client is null || (change.Enabled && client.IsExpired()))
                return SigningAssignmentManagementResult.Failure("Assigned client was not found, is disabled or has expired.");
        }
        var certificate = await db.TokenCertificates.AsNoTracking().Include(c => c.RegisteredToken)
            .SingleOrDefaultAsync(c => c.Id == change.TokenCertificateId, ct);
        if (certificate is null)
            return SigningAssignmentManagementResult.Failure("Select an enrolled certificate.");
        // Revocation remains possible even when the token/PIN/certificate is unavailable.
        if (change.Enabled)
        {
            if (!certificate.RegisteredToken.Enabled || string.IsNullOrWhiteSpace(certificate.Label) || string.IsNullOrWhiteSpace(certificate.KeyId))
                return SigningAssignmentManagementResult.Failure("The certificate has no usable enrolled token/key identity.");
            var eligibility = CodeSigningCertificatePolicy.Validate(certificate.Der, DateTimeOffset.UtcNow);
            if (eligibility is not null) return SigningAssignmentManagementResult.Failure(eligibility);
            var key = await keyVerifier.VerifyAsync(SigningPermissionDecision.ToTarget(certificate), ct);
            if (!key.Success || key.KeyId != certificate.KeyId || key.CertificateLabel != certificate.Label)
                return SigningAssignmentManagementResult.Failure(key.Message ?? "The matching private key could not be verified.");
        }
        if (await db.SigningAssignments.AsNoTracking().AnyAsync(p => p.Id != id && p.UserId == change.UserId &&
            p.ApiClientId == change.ApiClientId && p.TokenCertificateId == certificate.Id, ct))
            return SigningAssignmentManagementResult.Failure("This principal already has a permission for this certificate. Edit the existing permission.");
        if (assignment is not null && assignment.Name == change.Name.Trim() && assignment.UserId == change.UserId &&
            assignment.ApiClientId == change.ApiClientId && assignment.TokenCertificateId == certificate.Id && assignment.Enabled == change.Enabled)
            return SigningAssignmentManagementResult.Success(assignment.Id, false);
        var currentGuard = await sessionGuard.AuthorizeAsync("SigningPermission", requireAdmin: true, requireMfaFresh: true, ct);
        var currentAuth = await authorizationService.GetCurrentAsync();
        if (!currentGuard.IsAuthorized || !currentAuth.IsAdmin || !currentAuth.IsMfaAuthenticated || !currentAuth.IsMfaFresh ||
            currentAuth.AdminUserId != auth.AdminUserId || !await db.Users.AsNoTracking().AnyAsync(u => u.Id == adminId && u.Enabled && u.IsAdmin, ct))
            return SigningAssignmentManagementResult.Failure("Administrator authorization changed during certificate validation.");
        assignment ??= new SigningAssignment(change.Name);
        assignment.Configure(change.Name, change.UserId, change.ApiClientId, certificate.Id, change.Enabled);
        if (!id.HasValue) db.SigningAssignments.Add(assignment);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return SigningAssignmentManagementResult.Failure("Permission update conflicted with another operation. Reload and retry.");
        }
        await auditService.RecordAuditAsync(new AuditRecord("SigningPermission",
            id.HasValue ? AuditEventTypes.SigningAssignmentUpdated : AuditEventTypes.SigningAssignmentCreated,
            AuditOutcomes.Success, AuditActorTypes.AdminUser, ActorUserId: adminId,
            Metadata: new Dictionary<string, object?> { ["assignmentId"] = assignment.Id, ["certificateId"] = certificate.Id,
                ["userId"] = change.UserId, ["apiClientId"] = change.ApiClientId, ["enabled"] = change.Enabled }), ct);
        return SigningAssignmentManagementResult.Success(assignment.Id, true);
    }
}
