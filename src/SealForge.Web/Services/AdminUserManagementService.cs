using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminUserManagementService : IUserManagementService
{
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";

    private readonly SealForgeDbContext _db;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly ISessionAuthorizationGuard _sessionGuard;
    private readonly IAuditService _auditService;
    private readonly ISessionActivityStore _sessionStore;
    private readonly PasswordHasher<User> _passwordHasher = new();

    public AdminUserManagementService(
        SealForgeDbContext db,
        IAdminActionAuthorizationService authorizationService,
        ISessionAuthorizationGuard sessionGuard,
        IAuditService auditService,
        ISessionActivityStore sessionStore)
    {
        _db = db;
        _authorizationService = authorizationService;
        _sessionGuard = sessionGuard;
        _auditService = auditService;
        _sessionStore = sessionStore;
    }

    public async Task<UserManagementResult> SetEnabledAsync(
        Guid targetUserId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "UserManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return UserManagementResult.Failure(guardResult.FailureReason ?? AuthorizationError);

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
        {
            target.Disable();
            _sessionStore.RevokeAllForUser(targetUserId, "user-disabled");
        }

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
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "UserManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return UserManagementResult.Failure(guardResult.FailureReason ?? AuthorizationError);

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

    /// <summary>
    /// Creates a local user and initializes an unenrolled MFA state. The
    /// <paramref name="realmName"/> parameter is retained for interface
    /// compatibility, but V1 user creation supports only the built-in local
    /// realm. When no password is supplied, a random unusable password is hashed
    /// so the existing reset-code flow can activate the account without storing
    /// or returning a secret.
    /// </summary>
    public async Task<UserManagementResult> CreateUserAsync(
        string displayName,
        string email,
        string? initialPassword,
        bool isAdmin,
        string? realmName,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "UserManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return UserManagementResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorizationFailure = await AuthorizeAsync(cancellationToken);
        if (authorizationFailure != null)
            return authorizationFailure;

        var normalizedDisplayName = displayName?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedDisplayName))
            return UserManagementResult.Failure("Display name is required.");

        var normalizedEmail = email?.Trim();
        if (string.IsNullOrWhiteSpace(normalizedEmail))
            return UserManagementResult.Failure("Email is required.");

        if (!new EmailAddressAttribute().IsValid(normalizedEmail))
            return UserManagementResult.Failure("A valid email address is required.");

        var requestedRealmName = string.IsNullOrWhiteSpace(realmName)
            ? AuthRealm.LocalRealmName
            : realmName.Trim();
        if (!string.Equals(
                requestedRealmName,
                AuthRealm.LocalRealmName,
                StringComparison.OrdinalIgnoreCase))
        {
            return UserManagementResult.Failure(
                "Only local user creation is currently supported.");
        }

        var realm = await _db.AuthRealms
            .SingleOrDefaultAsync(
                candidate => candidate.Enabled &&
                    candidate.IsBuiltIn &&
                    candidate.Name.ToLower() == AuthRealm.LocalRealmName,
                cancellationToken);
        if (realm == null)
            return UserManagementResult.Failure("The local authentication realm is not available.");

        var emailLookup = normalizedEmail.ToLowerInvariant();
        if (await _db.Users.AnyAsync(
                user => user.Email.ToLower() == emailLookup,
                cancellationToken))
        {
            return UserManagementResult.Failure("A user with this email already exists.");
        }

        if (await _db.UserIdentities.AnyAsync(
                identity => identity.AuthRealmId == realm.Id && identity.Username.ToLower() == emailLookup,
                cancellationToken))
        {
            return UserManagementResult.Failure("A local identity with this username already exists.");
        }

        var password = initialPassword;
        if (string.IsNullOrWhiteSpace(password))
        {
            password = GenerateUnusablePassword();
        }
        else
        {
            var passwordError = PasswordPolicy.ValidateNewPassword(password);
            if (passwordError != null)
                return UserManagementResult.Failure(passwordError);
        }

        var user = new User(normalizedDisplayName, normalizedEmail, isAdmin);
        var passwordHash = _passwordHasher.HashPassword(user, password);
        var identity = new UserIdentity(normalizedEmail, realm, passwordHash);
        user.AddIdentity(identity);
        _db.Users.Add(user);
        _db.UserIdentities.Add(identity);
        _db.MfaStates.Add(new MfaState(user.Id));

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent request can win the unique email/realm identity race
            // between the preflight checks and SaveChangesAsync.
            return UserManagementResult.Failure("A user with this email or local identity already exists.");
        }

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "UserManagement",
            AuditEventTypes.UserCreated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["TargetUserId"] = user.Id,
                ["AuthRealm"] = realm.Name,
                ["IsAdmin"] = isAdmin
            }),
            cancellationToken);

        return UserManagementResult.Created(user);
    }

    private static string GenerateUnusablePassword() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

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
