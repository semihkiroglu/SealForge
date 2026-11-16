using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Admin service for managing API clients — create, disable/enable, rotate keys.
/// All operations require admin authorization and are audited.
/// </summary>
public sealed class AdminApiClientService
{
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";

    private readonly SealForgeDbContext _db;
    private readonly IApiKeyCredentialService _credentialService;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly ISessionAuthorizationGuard _sessionGuard;
    private readonly IAuditService _auditService;

    public AdminApiClientService(
        SealForgeDbContext db,
        IApiKeyCredentialService credentialService,
        IAdminActionAuthorizationService authorizationService,
        ISessionAuthorizationGuard sessionGuard,
        IAuditService auditService)
    {
        _db = db;
        _credentialService = credentialService;
        _authorizationService = authorizationService;
        _sessionGuard = sessionGuard;
        _auditService = auditService;
    }

    /// <summary>
    /// Creates a new API client with a generated key.
    /// Returns the plaintext key — this is the ONLY time it is available.
    /// </summary>
    public async Task<(ApiClient Client, string PlaintextKey)?> CreateAsync(
        string name,
        Guid ownerUserId,
        string? scopes,
        DateTimeOffset? expiresAt,
        string? ipAllowlist,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "ApiClientManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return null;

        var authFailure = await AuthorizeAsync(cancellationToken);
        if (authFailure != null)
            return null;

        if (!await IsEligibleOwnerAsync(ownerUserId, cancellationToken))
            return null;

        var result = _credentialService.CreateKey(name, scopes);
        var client = result.Client;
        client.AssignOwner(ownerUserId);

        if (expiresAt.HasValue)
            client.SetExpiry(expiresAt.Value);
        if (!string.IsNullOrWhiteSpace(ipAllowlist))
            client.SetIpAllowlist(ipAllowlist);

        _db.ApiClients.Add(client);
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "ApiClientManagement",
            AuditEventTypes.ApiClientCreated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["ApiClientId"] = client.Id,
                ["ApiClientName"] = name,
                ["OwnerUserId"] = ownerUserId,
                ["HasScopes"] = !string.IsNullOrWhiteSpace(scopes),
                ["HasExpiry"] = expiresAt.HasValue,
                ["HasIpAllowlist"] = !string.IsNullOrWhiteSpace(ipAllowlist)
            }),
            cancellationToken);

        return (client, result.PlaintextKey);
    }

    /// <summary>
    /// Disables an API client. Returns true if the state changed.
    /// </summary>
    public async Task<bool> DisableAsync(Guid clientId, CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "ApiClientManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return false;

        var authFailure = await AuthorizeAsync(cancellationToken);
        if (authFailure != null)
            return false;

        var client = await _db.ApiClients
            .SingleOrDefaultAsync(c => c.Id == clientId, cancellationToken);
        if (client == null || !client.Enabled)
            return false;

        client.Disable();
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "ApiClientManagement",
            AuditEventTypes.ApiClientDisabled,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["ApiClientId"] = clientId,
                ["ApiClientName"] = client.Name
            }),
            cancellationToken);

        return true;
    }

    /// <summary>
    /// Enables an API client. Returns true if the state changed.
    /// </summary>
    public async Task<bool> EnableAsync(Guid clientId, CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "ApiClientManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return false;

        var authFailure = await AuthorizeAsync(cancellationToken);
        if (authFailure != null)
            return false;

        var client = await _db.ApiClients
            .SingleOrDefaultAsync(c => c.Id == clientId, cancellationToken);
        if (client == null || client.Enabled)
            return false;

        client.Enable();
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "ApiClientManagement",
            AuditEventTypes.ApiClientEnabled,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["ApiClientId"] = clientId,
                ["ApiClientName"] = client.Name
            }),
            cancellationToken);

        return true;
    }

    /// <summary>
    /// Assigns the accountable owner for an existing client. This is metadata
    /// only and never changes the client's enabled state or permissions.
    /// </summary>
    public async Task<bool> AssignOwnerAsync(
        Guid clientId,
        Guid ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "ApiClientManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return false;

        var authFailure = await AuthorizeAsync(cancellationToken);
        if (authFailure != null)
            return false;

        if (!await IsEligibleOwnerAsync(ownerUserId, cancellationToken))
            return false;

        var client = await _db.ApiClients
            .SingleOrDefaultAsync(c => c.Id == clientId, cancellationToken);
        if (client == null || client.OwnerUserId == ownerUserId)
            return false;

        var previousOwnerUserId = client.OwnerUserId;
        client.AssignOwner(ownerUserId);
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "ApiClientManagement",
            AuditEventTypes.ApiClientOwnerAssigned,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["ApiClientId"] = clientId,
                ["ApiClientName"] = client.Name,
                ["PreviousOwnerUserId"] = previousOwnerUserId,
                ["OwnerUserId"] = ownerUserId
            }),
            cancellationToken);

        return true;
    }

    /// <summary>
    /// Rotates the API key for an existing client.
    /// Returns the new plaintext key — this is the ONLY time it is available.
    /// </summary>
    public async Task<(ApiClient Client, string PlaintextKey)?> RotateKeyAsync(
        Guid clientId,
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "ApiClientManagement", requireAdmin: true, requireMfaFresh: true, cancellationToken);
        if (!guardResult.IsAuthorized)
            return null;

        var authFailure = await AuthorizeAsync(cancellationToken);
        if (authFailure != null)
            return null;

        var client = await _db.ApiClients
            .SingleOrDefaultAsync(c => c.Id == clientId, cancellationToken);
        if (client == null)
            return null;

        var result = _credentialService.RotateKey(client);
        await _db.SaveChangesAsync(cancellationToken);

        var adminUserId = await GetAdminUserIdAsync();
        await _auditService.RecordAuditAsync(new AuditRecord(
            "ApiClientManagement",
            AuditEventTypes.ApiClientKeyRotated,
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["ApiClientId"] = clientId,
                ["ApiClientName"] = client.Name,
                ["NewKeyPrefix"] = result.KeyPrefix
            }),
            cancellationToken);

        return (client, result.PlaintextKey);
    }

    private Task<bool> IsEligibleOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        if (ownerUserId == Guid.Empty)
            return Task.FromResult(false);

        return _db.Users.AsNoTracking().AnyAsync(
            user => user.Id == ownerUserId && user.Enabled,
            cancellationToken);
    }

    private async Task<Guid?> GetAdminUserIdAsync()
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        return Guid.TryParse(authorization.AdminUserId, out var adminUserId)
            ? adminUserId
            : null;
    }

    private async Task<string?> AuthorizeAsync(CancellationToken cancellationToken)
    {
        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminUserId))
        {
            return AuthorizationError;
        }

        var isCurrentAdmin = await _db.Users.AsNoTracking().AnyAsync(
            user => user.Id == adminUserId && user.Enabled && user.IsAdmin,
            cancellationToken);

        return isCurrentAdmin ? null : AuthorizationError;
    }
}
