using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminTokenConfigurationService(
    SealForgeDbContext db,
    IAdminActionAuthorizationService authorizationService,
    ISessionAuthorizationGuard sessionGuard,
    IAuditService auditService,
    WorkerTokenSlotsService workerInventory) : ITokenConfigurationService
{
    public async Task<TokenRegistration?> GetRegistrationAsync(CancellationToken cancellationToken = default)
    {
        var token = await db.RegisteredTokens.AsNoTracking().Include(t => t.Certificates)
            .SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
        return token is null ? null : new(token.Id, token.SlotId, token.Label, token.ModulePath, token.Serial,
            token.Manufacturer, token.Certificates.Select(c => new TokenCertificateInfo(c.Thumbprint, c.Label, c.Der, c.KeyId)).ToArray());
    }

    public async Task<TokenConfigurationResult> RegisterAsync(TokenSlotInfo requested, CancellationToken cancellationToken = default)
    {
        var adminId = await AuthorizeAsync(cancellationToken);
        if (!adminId.HasValue) return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
        if (await db.RegisteredTokens.AnyAsync(t => t.Enabled, cancellationToken))
            return TokenConfigurationResult.Failure("V1 supports one registered physical token. Remove it before enrolling another.");
        // Registration-time authenticated inventory: the worker re-checks the
        // selected identity against the configured discovery and reads every
        // certificate object (public and PIN-protected) through a fresh PIN
        // session. The unauthenticated discovery scan is not authoritative for
        // enrollment and may not claim a complete inventory.
        var inventory = await workerInventory.GetEnrollmentInventoryAsync(requested, cancellationToken);
        if (!inventory.Succeeded) return TokenConfigurationResult.Failure(inventory.Error!);
        // The worker round trip can outlive the fresh MFA window; re-check the
        // administrator session before anything is persisted.
        if (await AuthorizeAsync(cancellationToken) != adminId)
            return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
        var token = inventory.Token!;
        if (token.Certificates is not { Count: > 0 })
            return TokenConfigurationResult.Failure("The token has no complete readable X.509 inventory.");
        RegisteredToken registration;
        try
        {
            registration = new RegisteredToken(token.SlotId, token.SourceLib, token.Label ?? string.Empty, token.Serial!, token.Manufacturer!);
            foreach (var item in token.Certificates)
            {
                if (item.Error is not null || item.Der is not { Length: > 0 })
                    return TokenConfigurationResult.Failure("A certificate is missing its public DER data. Enrollment was not changed.");
                var certificate = new TokenCertificate(registration.Id, item.Label, item.Der, item.KeyId);
                if (certificate.Thumbprint != item.Thumbprint)
                    return TokenConfigurationResult.Failure("Certificate inventory fingerprint validation failed.");
                var duplicate = registration.Certificates.SingleOrDefault(c => c.Fingerprint == certificate.Fingerprint);
                if (duplicate is not null)
                {
                    if (duplicate.Label != certificate.Label || duplicate.KeyId != certificate.KeyId)
                        return TokenConfigurationResult.Failure("The token exposes ambiguous duplicate certificate objects.");
                    continue;
                }
                registration.Certificates.Add(certificate);
            }
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            return TokenConfigurationResult.Failure("The token identity or certificate inventory is invalid. Enrollment was not changed.");
        }
        db.RegisteredTokens.Add(registration);
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateException)
        {
            // Detach only this registration's graph so nothing is retried by a
            // later save; unrelated tracked changes are left untouched.
            foreach (var certificate in registration.Certificates)
                db.Entry(certificate).State = EntityState.Detached;
            db.Entry(registration).State = EntityState.Detached;
            return TokenConfigurationResult.Failure("Token registration conflicted with another operation. Reload and retry.");
        }
        await AuditAsync("TokenConfigurationRegistered", adminId.Value, registration, cancellationToken);
        return TokenConfigurationResult.Success();
    }

    public async Task<TokenConfigurationResult> RemoveAsync(CancellationToken cancellationToken = default)
    {
        var adminId = await AuthorizeAsync(cancellationToken);
        if (!adminId.HasValue) return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
        var registration = await db.RegisteredTokens.SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
        if (registration is not null)
        {
            registration.Retire();
            await db.SaveChangesAsync(cancellationToken);
            await AuditAsync("TokenConfigurationRemoved", adminId.Value, registration, cancellationToken);
        }
        return TokenConfigurationResult.Success();
    }

    private async Task<Guid?> AuthorizeAsync(CancellationToken ct)
    {
        var guard = await sessionGuard.AuthorizeAsync("TokenConfiguration", requireAdmin: true, requireMfaFresh: true, ct);
        if (!guard.IsAuthorized) return null;
        var auth = await authorizationService.GetCurrentAsync();
        if (!auth.IsAdmin || !auth.IsMfaAuthenticated || !auth.IsMfaFresh || !Guid.TryParse(auth.AdminUserId, out var id)) return null;
        return await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.Enabled && u.IsAdmin, ct) ? id : null;
    }

    private Task AuditAsync(string eventType, Guid adminId, RegisteredToken token, CancellationToken ct) =>
        auditService.RecordAuditAsync(new AuditRecord("TokenConfiguration", eventType, AuditOutcomes.Success,
            AuditActorTypes.AdminUser, ActorUserId: adminId,
            Metadata: new Dictionary<string, object?> { ["registeredTokenId"] = token.Id, ["certificateCount"] = token.Certificates.Count }), ct);
}
