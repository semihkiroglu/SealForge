using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminUserManagementService : IUserManagementService
{
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";

    private readonly SealForgeDbContext _db;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly IAuditService _auditService;

    public AdminUserManagementService(
        SealForgeDbContext db,
        IAdminActionAuthorizationService authorizationService,
        IAuditService auditService)
    {
        _db = db;
        _authorizationService = authorizationService;
        _auditService = auditService;
    }

    public async Task<UserManagementResult> SetEnabledAsync(
        Guid targetUserId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var authorizationFailure = await AuthorizeAsync(cancellationToken);
        if (authorizationFailure != null)
            return authorizationFailure;

        var target = await _db.Users
            .SingleOrDefaultAsync(user => user.Id == targetUserId, cancellationToken);
        if (target == null)
            return UserManagementResult.Failure("Target user was not found.");

        if (target.Enabled == enabled)
            return UserManagementResult.Success(changed: false);

        if (!enabled && target.IsAdmin &&
            !await HasAnotherEnabledAdminAsync(target.Id, cancellationToken))
        {
            return UserManagementResult.Failure(
                "The last enabled administrator cannot be disabled.");
        }

        if (enabled)
            target.Enable();
        else
            target.Disable();

        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "UserManagement",
            enabled ? AuditEventTypes.UserEnabled : AuditEventTypes.UserDisabled,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["TargetUserId"] = targetUserId
            }),
            cancellationToken);

        return UserManagementResult.Success(changed: true);
    }

    public async Task<UserManagementResult> SetAdminRoleAsync(
        Guid targetUserId,
        bool isAdmin,
        CancellationToken cancellationToken = default)
    {
        var authorizationFailure = await AuthorizeAsync(cancellationToken);
        if (authorizationFailure != null)
            return authorizationFailure;

        var target = await _db.Users
            .SingleOrDefaultAsync(user => user.Id == targetUserId, cancellationToken);
        if (target == null)
            return UserManagementResult.Failure("Target user was not found.");

        if (target.IsAdmin == isAdmin)
            return UserManagementResult.Success(changed: false);

        if (!isAdmin && target.Enabled &&
            !await HasAnotherEnabledAdminAsync(target.Id, cancellationToken))
        {
            return UserManagementResult.Failure(
                "The last enabled administrator cannot be demoted.");
        }

        target.SetIsAdmin(isAdmin);
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "UserManagement",
            isAdmin ? AuditEventTypes.UserAdminRoleGranted : AuditEventTypes.UserAdminRoleRevoked,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["TargetUserId"] = targetUserId
            }),
            cancellationToken);

        return UserManagementResult.Success(changed: true);
    }

    private async Task<Guid?> GetAdminUserIdAsync()
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        return Guid.TryParse(authorization.AdminUserId, out var adminUserId)
            ? adminUserId
            : null;
    }

    private async Task<UserManagementResult?> AuthorizeAsync(CancellationToken cancellationToken)
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminUserId))
        {
            return UserManagementResult.Failure(AuthorizationError);
        }

        var isCurrentAdmin = await _db.Users.AsNoTracking().AnyAsync(
            user => user.Id == adminUserId && user.Enabled && user.IsAdmin,
            cancellationToken);

        return isCurrentAdmin
            ? null
            : UserManagementResult.Failure(AuthorizationError);
    }

    private Task<bool> HasAnotherEnabledAdminAsync(
        Guid targetUserId,
        CancellationToken cancellationToken) =>
        _db.Users.AsNoTracking().AnyAsync(
            user => user.Id != targetUserId && user.Enabled && user.IsAdmin,
            cancellationToken);
}
