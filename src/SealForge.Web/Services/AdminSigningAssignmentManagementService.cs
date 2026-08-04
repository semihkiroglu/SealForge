using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminSigningAssignmentManagementService
    : ISigningAssignmentManagementService
{
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";

    private readonly SealForgeDbContext _db;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly ISessionAuthorizationGuard _sessionGuard;
    private readonly IAuditService _auditService;

    public AdminSigningAssignmentManagementService(
        SealForgeDbContext db,
        IAdminActionAuthorizationService authorizationService,
        ISessionAuthorizationGuard sessionGuard,
        IAuditService auditService)
    {
        _db = db;
        _authorizationService = authorizationService;
        _sessionGuard = sessionGuard;
        _auditService = auditService;
    }

    public async Task<SigningAssignmentManagementResult> CreateAsync(
        SigningAssignmentChange change,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "SigningAssignment", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return SigningAssignmentManagementResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorizationFailure = await AuthorizeAsync(cancellationToken);
        if (authorizationFailure != null)
            return authorizationFailure;

        var validationFailure = await ValidateChangeAsync(change, cancellationToken);
        if (validationFailure != null)
            return validationFailure;

        // V2: remove single-token guard — allow multiple operational tokens.
        var singleTokenFailure = await GuardSingleOperationalTokenAsync(
            change, existingAssignmentId: null, cancellationToken);
        if (singleTokenFailure != null)
            return singleTokenFailure;

        var assignment = new SigningAssignment(change.Name);
        assignment.Configure(
            change.Name,
            change.UserId,
            change.ApiClientId,
            change.CertificateThumbprint,
            change.Enabled);

        _db.SigningAssignments.Add(assignment);
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "SigningAssignment",
            AuditEventTypes.SigningAssignmentCreated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["AssignmentId"] = assignment.Id,
                ["AssignmentName"] = change.Name
            }),
            cancellationToken);

        return SigningAssignmentManagementResult.Success(assignment.Id, changed: true);
    }

    public async Task<SigningAssignmentManagementResult> UpdateAsync(
        Guid assignmentId,
        SigningAssignmentChange change,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "SigningAssignment", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return SigningAssignmentManagementResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorizationFailure = await AuthorizeAsync(cancellationToken);
        if (authorizationFailure != null)
            return authorizationFailure;

        var validationFailure = await ValidateChangeAsync(change, cancellationToken);
        if (validationFailure != null)
            return validationFailure;

        // V2: remove single-token guard — allow multiple operational tokens.
        var singleTokenFailure = await GuardSingleOperationalTokenAsync(
            change, existingAssignmentId: assignmentId, cancellationToken);
        if (singleTokenFailure != null)
            return singleTokenFailure;

        var assignment = await _db.SigningAssignments
            .SingleOrDefaultAsync(item => item.Id == assignmentId, cancellationToken);
        if (assignment == null)
            return SigningAssignmentManagementResult.Failure("Signing assignment was not found.");

        var normalizedName = change.Name.Trim();
        var normalizedThumbprint = string.IsNullOrWhiteSpace(change.CertificateThumbprint)
            ? null
            : change.CertificateThumbprint.Trim();
        var changed = assignment.Name != normalizedName
            || assignment.UserId != change.UserId
            || assignment.ApiClientId != change.ApiClientId
            || assignment.CertificateThumbprint != normalizedThumbprint
            || assignment.Enabled != change.Enabled;

        if (!changed)
            return SigningAssignmentManagementResult.Success(assignment.Id, changed: false);

        assignment.Configure(
            change.Name,
            change.UserId,
            change.ApiClientId,
            change.CertificateThumbprint,
            change.Enabled);

        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "SigningAssignment",
            AuditEventTypes.SigningAssignmentUpdated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["AssignmentId"] = assignmentId,
                ["AssignmentName"] = change.Name
            }),
            cancellationToken);

        return SigningAssignmentManagementResult.Success(assignment.Id, changed: true);
    }

    private async Task<Guid?> GetAdminUserIdAsync()
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        return Guid.TryParse(authorization.AdminUserId, out var adminUserId)
            ? adminUserId
            : null;
    }

    private async Task<SigningAssignmentManagementResult?> AuthorizeAsync(
        CancellationToken cancellationToken)
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminUserId))
        {
            return SigningAssignmentManagementResult.Failure(AuthorizationError);
        }

        var isCurrentAdmin = await _db.Users.AsNoTracking().AnyAsync(
            user => user.Id == adminUserId && user.Enabled && user.IsAdmin,
            cancellationToken);

        return isCurrentAdmin
            ? null
            : SigningAssignmentManagementResult.Failure(AuthorizationError);
    }

    private async Task<SigningAssignmentManagementResult?> ValidateChangeAsync(
        SigningAssignmentChange change,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(change.Name))
            return SigningAssignmentManagementResult.Failure("Assignment name is required.");

        var hasUser = change.UserId.HasValue && change.UserId.Value != Guid.Empty;
        var hasApiClient = change.ApiClientId.HasValue && change.ApiClientId.Value != Guid.Empty;
        if (hasUser == hasApiClient)
        {
            return SigningAssignmentManagementResult.Failure(
                "Exactly one user or API client must be assigned.");
        }

        if (hasUser && !await _db.Users.AsNoTracking().AnyAsync(
                user => user.Id == change.UserId!.Value,
                cancellationToken))
        {
            return SigningAssignmentManagementResult.Failure("Assigned user was not found.");
        }

        if (hasApiClient && !await _db.ApiClients.AsNoTracking().AnyAsync(
                client => client.Id == change.ApiClientId!.Value,
                cancellationToken))
        {
            return SigningAssignmentManagementResult.Failure("Assigned API client was not found.");
        }

        return null;
    }

    /// <summary>
    /// V1 single-operational-token guard: rejects creation or update of a second
    /// enabled signing assignment that has a certificate thumbprint configured.
    /// </summary>
    /// <remarks>
    /// V2: remove single-token guard — delete this method and both call sites.
    /// </remarks>
    private async Task<SigningAssignmentManagementResult?> GuardSingleOperationalTokenAsync(
        SigningAssignmentChange change,
        Guid? existingAssignmentId,
        CancellationToken cancellationToken)
    {
        // Only guard assignments that are enabled and have a certificate thumbprint.
        if (!change.Enabled || string.IsNullOrWhiteSpace(change.CertificateThumbprint))
            return null;

        // V2: remove single-token guard — the query below rejects a second operational token.
        var hasExisting = await _db.SigningAssignments.AsNoTracking().AnyAsync(
            a => a.Enabled
                && a.CertificateThumbprint != null
                && a.CertificateThumbprint != ""
                && (existingAssignmentId == null || a.Id != existingAssignmentId.Value),
            cancellationToken);

        return hasExisting
            ? SigningAssignmentManagementResult.Failure(
                "V1 supports only one operational hardware token. " +
                "An enabled signing assignment with a certificate thumbprint already exists. " +
                "Multi-token support will be available in V2.")
            : null;
    }
}
