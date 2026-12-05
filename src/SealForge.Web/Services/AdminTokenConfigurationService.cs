using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

public sealed class AdminTokenConfigurationService(
    SealForgeDbContext db,
    IAdminActionAuthorizationService authorizationService,
    ISessionAuthorizationGuard sessionGuard,
    WorkerTokenSlotsService workerInventory,
    WorkerPinSecretService pinSecretService,
    ICertificateKeyVerifier keyVerifier,
    IServiceScopeFactory scopeFactory) : ITokenConfigurationService, ITokenLifecycleService
{
    private static readonly SemaphoreSlim MutationGate = new(1, 1);

    public async Task<TokenRegistration?> GetRegistrationAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var token = await commandDb.RegisteredTokens.AsNoTracking().Include(t => t.Certificates)
            .SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
        return token is null ? null : new(token.Id, token.SlotId, token.Label, token.ModulePath, token.Serial,
            token.Manufacturer, token.TimestampUrl, token.PinPersist,
            token.Certificates.Where(c => !c.IsRetired)
                .Select(c => new TokenCertificateInfo(c.Thumbprint, c.Label, c.Der, c.KeyId, Id: c.Id)).ToArray());
    }

    public async Task<TokenConfigurationResult> RegisterAsync(TokenSlotInfo requested,
        TokenOperationalSettings settings, EncryptedPinBlob encryptedPin, CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue)
                return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
            if (!TimestampAuthorityUrl.TryNormalize(settings.TimestampUrl, out var timestampUrl, out _))
                return TokenConfigurationResult.Failure("The timestamp authority URL is invalid.");

            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            if (await commandDb.RegisteredTokens.AsNoTracking().AnyAsync(t => t.Enabled, cancellationToken))
                return TokenConfigurationResult.Failure("V1 supports one registered signing token. Remove it before enrolling another.");

            var pinResult = await pinSecretService.StoreEncryptedBlobAsync(encryptedPin, cancellationToken);
            if (!pinResult.Success)
                return TokenConfigurationResult.Failure(pinResult.Message ?? "The encrypted PIN could not be delivered to the worker.");

            var commitAttempted = false;
            TokenConfigurationResult? result = null;
            try
            {
                // Authenticated enrollment checks identity and inventories every certificate with a fresh PIN session.
                var inventory = await workerInventory.GetEnrollmentInventoryAsync(requested, cancellationToken);
                if (!inventory.Succeeded)
                    result = TokenConfigurationResult.Failure(inventory.Error ?? "Authenticated token inventory failed.");
                else if (await AuthorizeAsync(cancellationToken) != adminId)
                    result = TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
                else if (inventory.Token!.Certificates is not { Count: > 0 })
                    result = TokenConfigurationResult.Failure("The token has no complete readable X.509 inventory.");
                else
                {
                    try
                    {
                        var token = inventory.Token;
                        var registration = new RegisteredToken(token.SlotId, token.SourceLib,
                            token.Label ?? string.Empty, token.Serial!, token.Manufacturer!);
                        registration.SetOperationalSettings(timestampUrl, settings.PinPersist);
                        foreach (var item in token.Certificates!)
                        {
                            if (item.Error is not null || item.Der is not { Length: > 0 })
                            {
                                result = TokenConfigurationResult.Failure(
                                    "A certificate is missing its public DER data. Enrollment was not changed.");
                                break;
                            }

                            var certificate = new TokenCertificate(registration.Id, item.Label, item.Der, item.KeyId);
                            if (certificate.Thumbprint != item.Thumbprint)
                            {
                                result = TokenConfigurationResult.Failure("Certificate inventory fingerprint validation failed.");
                                break;
                            }

                            var duplicate = registration.Certificates.SingleOrDefault(c => c.Fingerprint == certificate.Fingerprint);
                            if (duplicate is not null)
                            {
                                if (duplicate.Label != certificate.Label || duplicate.KeyId != certificate.KeyId)
                                    result = TokenConfigurationResult.Failure(
                                        "The token exposes ambiguous duplicate certificate objects.");
                                if (result is not null)
                                    break;
                                continue;
                            }

                            registration.Certificates.Add(certificate);
                        }

                        if (result is null)
                        {
                            commandDb.RegisteredTokens.Add(registration);
                            await SaveAuditedAsync(commandDb, commandAudit, "TokenConfigurationRegistered", adminId.Value,
                                registration, cancellationToken, () => commitAttempted = true);
                            result = TokenConfigurationResult.Success();
                        }
                    }
                    catch (Exception error) when (error is ArgumentException or CryptographicException)
                    {
                        result = TokenConfigurationResult.Failure(
                            "The token identity or certificate inventory is invalid. Enrollment was not changed.");
                    }
                    catch (DbUpdateException)
                    {
                        result = TokenConfigurationResult.Failure(
                            "Token registration conflicted with another operation. Reload and retry.");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                result = TokenConfigurationResult.Failure("The token configuration could not be saved.");
            }
            finally
            {
                if (result?.Succeeded != true && !commitAttempted)
                    await CleanupKnownFailedEnrollmentAsync(commandDb);
            }

            return result ?? TokenConfigurationResult.Failure("The token configuration could not be saved.");
        }
        finally { MutationGate.Release(); }
    }

    public async Task<TokenConfigurationResult> RefreshInventoryAsync(
        Guid expectedRegistrationId,
        TokenSlotInfo requested,
        CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue)
                return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");

            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var registration = await commandDb.RegisteredTokens
                .Include(token => token.Certificates)
                .SingleOrDefaultAsync(token => token.Enabled && token.Id == expectedRegistrationId, cancellationToken);
            if (registration is null)
                return TokenConfigurationResult.Failure("Token registration is stale. Reload and retry.");

            if (registration.SlotId != requested.SlotId ||
                !string.Equals(registration.ModulePath, requested.SourceLib, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(registration.Serial, requested.Serial, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(registration.Manufacturer, requested.Manufacturer, StringComparison.OrdinalIgnoreCase))
            {
                return TokenConfigurationResult.Failure(
                    "The selected physical token does not match the registered token. Refresh was not applied.");
            }

            var inventory = await workerInventory.GetEnrollmentInventoryAsync(requested, cancellationToken);
            if (!inventory.Succeeded || inventory.Token is null)
                return TokenConfigurationResult.Failure(inventory.Error ?? "The authenticated token inventory failed.");
            if (inventory.Token.SlotId != registration.SlotId ||
                !string.Equals(inventory.Token.SourceLib, registration.ModulePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(inventory.Token.Serial, registration.Serial, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(inventory.Token.Manufacturer, registration.Manufacturer, StringComparison.OrdinalIgnoreCase))
            {
                return TokenConfigurationResult.Failure(
                    "The worker returned a different physical token identity. Inventory refresh was not applied.");
            }
            if (inventory.Token.Certificates is not { Count: > 0 })
                return TokenConfigurationResult.Failure(
                    "The refreshed inventory contains no readable certificates. Inventory refresh was not applied.");

            var observed = new Dictionary<string, TokenCertificate>(StringComparer.Ordinal);
            var added = 0;
            var reactivated = 0;
            foreach (var item in inventory.Token.Certificates ?? [])
            {
                if (item.Error is not null || item.Der is not { Length: > 0 })
                    return TokenConfigurationResult.Failure(
                        "A certificate is missing its public DER data. Inventory refresh was not applied.");

                TokenCertificate certificate;
                try
                {
                    certificate = new TokenCertificate(registration.Id, item.Label, item.Der, item.KeyId);
                }
                catch (Exception error) when (error is ArgumentException or CryptographicException)
                {
                    return TokenConfigurationResult.Failure(
                        "The refreshed certificate inventory is invalid. Inventory refresh was not applied.");
                }

                if (certificate.Thumbprint != item.Thumbprint)
                    return TokenConfigurationResult.Failure(
                        "Certificate inventory fingerprint validation failed. Inventory refresh was not applied.");
                if (observed.ContainsKey(certificate.Fingerprint))
                    return TokenConfigurationResult.Failure(
                        "The token exposes ambiguous duplicate certificate objects. Inventory refresh was not applied.");

                var existing = registration.Certificates.SingleOrDefault(
                    candidate => candidate.Fingerprint == certificate.Fingerprint);
                if (existing is not null)
                {
                    if (!string.Equals(existing.Label, certificate.Label, StringComparison.Ordinal) ||
                        !string.Equals(existing.KeyId, certificate.KeyId, StringComparison.Ordinal))
                    {
                        return TokenConfigurationResult.Failure(
                            "A certificate fingerprint reappeared with different identity metadata. Inventory refresh was not applied.");
                    }

                    if (existing.IsRetired)
                    {
                        existing.Reactivate();
                        reactivated++;
                    }

                    observed[certificate.Fingerprint] = existing;
                    continue;
                }

                registration.Certificates.Add(certificate);
                commandDb.TokenCertificates.Add(certificate);
                observed[certificate.Fingerprint] = certificate;
                added++;
            }

            var retired = 0;
            foreach (var existing in registration.Certificates.Where(candidate => !candidate.IsRetired))
            {
                if (!observed.ContainsKey(existing.Fingerprint))
                {
                    existing.Retire();
                    retired++;
                }
            }

            if (await AuthorizeAsync(cancellationToken) != adminId)
                return TokenConfigurationResult.Failure(
                    "Administrator authorization changed during inventory refresh. No changes were saved.");

            await SaveAuditedAsync(commandDb, commandAudit, "TokenInventoryRefreshed", adminId.Value,
                registration, cancellationToken);
            return new TokenConfigurationResult(true,
                Warning: $"Certificate inventory refreshed: {added} added, {reactivated} reactivated, {retired} retired.");
        }
        catch (DbUpdateException)
        {
            return TokenConfigurationResult.Failure(
                "The refreshed inventory conflicted with another token operation. Reload and retry.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return TokenConfigurationResult.Failure("The token inventory could not be refreshed.");
        }
        finally { MutationGate.Release(); }
    }

    public async Task<TokenRegistration?> GetPreviousRegistrationAsync(
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var previous = await commandDb.RegisteredTokens.AsNoTracking()
            .Include(token => token.Certificates)
            .Where(token => !token.Enabled && token.Certificates.Any(certificate => certificate.RetiredAt == null))
            .OrderByDescending(token => token.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
        return previous is null ? null : ToRegistration(previous);
    }

    public async Task<TokenConfigurationResult> MigratePermissionsFromPreviousAsync(
        Guid currentRegistrationId,
        CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue)
                return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");

            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var current = await commandDb.RegisteredTokens.Include(token => token.Certificates)
                .SingleOrDefaultAsync(token => token.Enabled && token.Id == currentRegistrationId, cancellationToken);
            if (current is null)
                return TokenConfigurationResult.Failure("The current token registration is stale. Reload and retry.");

            var previous = await commandDb.RegisteredTokens.Include(token => token.Certificates)
                .Where(token => !token.Enabled && token.Id != current.Id)
                .OrderByDescending(token => token.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            if (previous is null)
                return TokenConfigurationResult.Failure("No previous token registration is available to migrate from.");

            var previousCertificates = previous.Certificates.Where(certificate => !certificate.IsRetired).ToArray();
            var currentCertificates = current.Certificates.Where(certificate => !certificate.IsRetired).ToArray();
            if (previousCertificates.Length == 0 || currentCertificates.Length == 0)
                return TokenConfigurationResult.Failure(
                    "Both the previous and current registrations need an active certificate inventory.");

            if (previousCertificates
                .GroupBy(certificate => certificate.Label, StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            {
                return TokenConfigurationResult.Failure(
                    "The previous token has duplicate certificate labels. No permissions were changed.");
            }

            var labelCounts = currentCertificates
                .GroupBy(certificate => certificate.Label, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var mapping = new Dictionary<Guid, Guid>();
            foreach (var oldCertificate in previousCertificates)
            {
                if (string.IsNullOrWhiteSpace(oldCertificate.Label) ||
                    !labelCounts.TryGetValue(oldCertificate.Label, out var count) ||
                    count != 1)
                {
                    return TokenConfigurationResult.Failure(
                        $"Certificate '{oldCertificate.Label}' does not have exactly one match in the current token. No permissions were changed.");
                }

                mapping[oldCertificate.Id] = currentCertificates
                    .Single(certificate => string.Equals(certificate.Label, oldCertificate.Label, StringComparison.Ordinal))
                    .Id;
            }

            var oldIds = previousCertificates.Select(certificate => certificate.Id).ToArray();
            var assignments = await commandDb.SigningAssignments
                .Where(assignment => oldIds.Contains(assignment.TokenCertificateId))
                .ToListAsync(cancellationToken);

            foreach (var newCertificateId in assignments
                .Select(assignment => mapping.GetValueOrDefault(assignment.TokenCertificateId))
                .Where(id => id != Guid.Empty)
                .Distinct())
            {
                var certificate = currentCertificates.Single(candidate => candidate.Id == newCertificateId);
                var target = new SigningTarget(
                    RegisteredTokenId: current.Id,
                    TokenCertificateId: certificate.Id,
                    ModulePath: current.ModulePath,
                    SlotId: current.SlotId,
                    TokenSerial: current.Serial,
                    TokenManufacturer: current.Manufacturer,
                    CertificateThumbprint: certificate.Thumbprint,
                    CertificateFingerprint: certificate.Fingerprint,
                    CertificateLabel: certificate.Label,
                    KeyId: certificate.KeyId,
                    TimestampUrl: current.TimestampUrl);
                var key = await keyVerifier.VerifyAsync(target, cancellationToken);
                if (!key.Success || key.KeyId != certificate.KeyId ||
                    !string.Equals(key.CertificateLabel, certificate.Label, StringComparison.Ordinal))
                {
                    return TokenConfigurationResult.Failure(
                        "The current token certificate did not pass live private-key validation. No permissions were changed.");
                }
            }

            var duplicate = assignments
                .Where(assignment => mapping.ContainsKey(assignment.TokenCertificateId))
                .GroupBy(assignment => new
                {
                    assignment.UserId,
                    assignment.ApiClientId,
                    CertificateId = mapping[assignment.TokenCertificateId]
                })
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate is not null)
                return TokenConfigurationResult.Failure(
                    "The migration would create duplicate permissions for one principal and certificate. No permissions were changed.");

            var migrated = 0;
            var disabled = 0;
            foreach (var oldCertificate in previousCertificates)
                oldCertificate.Retire();
            foreach (var assignment in assignments)
            {
                if (!mapping.TryGetValue(assignment.TokenCertificateId, out var newCertificateId))
                {
                    if (assignment.Enabled)
                    {
                        assignment.Configure(assignment.Name, assignment.UserId, assignment.ApiClientId,
                            assignment.TokenCertificateId, enabled: false, assignment.RequiresAdminApproval);
                        disabled++;
                    }
                    continue;
                }

                assignment.Configure(assignment.Name, assignment.UserId, assignment.ApiClientId,
                    newCertificateId, assignment.Enabled, assignment.RequiresAdminApproval);
                migrated++;
            }

            if (await AuthorizeAsync(cancellationToken) != adminId)
                return TokenConfigurationResult.Failure(
                    "Administrator authorization changed during permission migration. No permissions were changed.");

            await using var transaction = commandDb.Database.IsRelational()
                ? await commandDb.Database.BeginTransactionAsync(cancellationToken)
                : null;
            try
            {
                await commandDb.SaveChangesAsync(cancellationToken);
                await commandAudit.RecordAuditAsync(new AuditRecord(
                    "TokenConfiguration",
                    "TokenPermissionsMigrated",
                    AuditOutcomes.Success,
                    AuditActorTypes.AdminUser,
                    ActorUserId: adminId.Value,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["previousRegistrationId"] = previous.Id,
                        ["currentRegistrationId"] = current.Id,
                        ["migrated"] = migrated,
                        ["disabled"] = disabled
                    }), cancellationToken);
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }

            return new TokenConfigurationResult(true,
                Warning: $"Permissions migrated: {migrated} updated, {disabled} disabled because no matching certificate exists.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DbUpdateException)
        {
            return TokenConfigurationResult.Failure(
                "The permission migration conflicted with another operation. No permissions were changed.");
        }
        catch
        {
            return TokenConfigurationResult.Failure("The permission migration could not be completed.");
        }
        finally { MutationGate.Release(); }
    }

    private static TokenRegistration ToRegistration(RegisteredToken token) =>
        new(token.Id, token.SlotId, token.Label, token.ModulePath, token.Serial,
            token.Manufacturer, token.TimestampUrl, token.PinPersist,
            token.Certificates.Where(certificate => !certificate.IsRetired)
                .Select(certificate => new TokenCertificateInfo(
                    certificate.Thumbprint, certificate.Label, certificate.Der, certificate.KeyId,
                    Id: certificate.Id)).ToArray());

    public async Task<TokenConfigurationResult> UpdateSettingsAsync(Guid expectedRegistrationId,
        TokenOperationalSettings originalSettings, TokenOperationalSettings settings, CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue) return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
            if (!TimestampAuthorityUrl.TryNormalize(settings.TimestampUrl, out var normalized, out _))
                return TokenConfigurationResult.Failure("The timestamp authority URL is invalid.");
            if (!string.IsNullOrWhiteSpace(originalSettings.TimestampUrl) && string.IsNullOrWhiteSpace(settings.TimestampUrl))
                return TokenConfigurationResult.Failure(
                    "The timestamp authority URL cannot be cleared once configured.");
            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var token = await commandDb.RegisteredTokens.SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
            if (token is null || token.Id != expectedRegistrationId ||
                token.TimestampUrl != originalSettings.TimestampUrl || token.PinPersist != originalSettings.PinPersist)
                return TokenConfigurationResult.Failure("Token settings changed or registration is stale. Reload and retry.");
            token.SetOperationalSettings(normalized, settings.PinPersist);
            commandDb.Entry(token).Property(item => item.TimestampUrl).IsModified = true;
            commandDb.Entry(token).Property(item => item.PinPersist).IsModified = true;
            await SaveAuditedAsync(commandDb, commandAudit, "TokenConfigurationSettingsChanged", adminId.Value, token, cancellationToken);
            return TokenConfigurationResult.Success();
        }
        finally { MutationGate.Release(); }
    }

    public async Task<TokenConfigurationResult> ReplacePinAsync(Guid expectedRegistrationId, EncryptedPinBlob encryptedPin,
        CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue) return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var registration = await commandDb.RegisteredTokens.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Enabled && t.Id == expectedRegistrationId, cancellationToken);
            if (registration is null)
                return TokenConfigurationResult.Failure("Token registration is stale. Reload and retry.");
            var result = await pinSecretService.StoreEncryptedBlobAsync(encryptedPin, cancellationToken);
            if (!result.Success)
                return TokenConfigurationResult.Failure(result.Message ?? "The encrypted PIN could not be delivered to the worker.");

            // The PIN itself is never recorded; the event only names the token.
            await AuditAsync(commandAudit, AuditEventTypes.PinProvisioned, adminId.Value, registration, cancellationToken);
            return TokenConfigurationResult.Success();
        }
        finally { MutationGate.Release(); }
    }

    public async Task<TokenConfigurationResult> RemoveAsync(Guid expectedRegistrationId, CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue)
                return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");

            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var registration = await commandDb.RegisteredTokens.SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
            if (registration is null || registration.Id != expectedRegistrationId)
                return TokenConfigurationResult.Failure("Token registration is stale. Reload and retry.");

            registration.Retire();
            await SaveAuditedAsync(commandDb, commandAudit, "TokenConfigurationRemoved", adminId.Value,
                registration, cancellationToken);
            var zeroizeResult = await ZeroizeAfterCommitAsync();
            return zeroizeResult.Success ? TokenConfigurationResult.Success() :
                new TokenConfigurationResult(true, Warning: SanitizeCleanupWarning(zeroizeResult.Message));
        }
        finally { MutationGate.Release(); }
    }

    public async Task<TokenConfigurationResult> ReEnableKeyAccessAsync(Guid keyAccessStateId,
        string confirmationPhrase, CancellationToken cancellationToken = default)
    {
        await MutationGate.WaitAsync(cancellationToken);
        try
        {
            var adminId = await AuthorizeAsync(cancellationToken);
            if (!adminId.HasValue)
                return TokenConfigurationResult.Failure("A fresh MFA-authenticated administrator session is required.");
            if (!string.Equals(confirmationPhrase, KeyAccessState.ReEnableConfirmationPhrase, StringComparison.Ordinal))
                return TokenConfigurationResult.Failure(
                    $"The exact confirmation phrase is required: \"{KeyAccessState.ReEnableConfirmationPhrase}\".");

            await using var scope = scopeFactory.CreateAsyncScope();
            var commandDb = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var commandAudit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            var registration = await commandDb.RegisteredTokens.AsNoTracking()
                .SingleOrDefaultAsync(t => t.Enabled, cancellationToken);
            if (registration is null)
                return TokenConfigurationResult.Failure("No enabled token registration is available.");

            await using var transaction = commandDb.Database.IsRelational()
                ? await commandDb.Database.BeginTransactionAsync(cancellationToken)
                : null;
            try
            {
                var keyInstanceId = $"token:{registration.Id:N}";
                var state = await commandDb.KeyAccessStates
                    .SingleOrDefaultAsync(candidate =>
                        candidate.Id == keyAccessStateId &&
                        candidate.KeyInstanceId == keyInstanceId,
                        cancellationToken);
                if (state is null)
                    return TokenConfigurationResult.Failure(
                        "The token lock state is stale or belongs to another registration. Reload and retry.");
                if (!state.IsLocked)
                    return TokenConfigurationResult.Success();

                state.AdminReEnable(
                    adminMfaAuthenticated: true,
                    confirmationPhrase: confirmationPhrase,
                    adminUserId: adminId.Value.ToString());

                await commandDb.SaveChangesAsync(cancellationToken);
                await commandAudit.RecordAuditAsync(new AuditRecord(
                    "TokenReEnable",
                    EventType: "TokenReEnabled",
                    Outcome: AuditOutcomes.Success,
                    ActorType: AuditActorTypes.AdminUser,
                    ActorUserId: adminId.Value,
                    Metadata: new Dictionary<string, object?>
                    {
                        ["keyInstanceId"] = state.KeyInstanceId,
                        ["displayName"] = state.DisplayName,
                        ["mfaAuthenticated"] = true,
                        ["mfaFresh"] = true
                    }), cancellationToken);
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);

                return TokenConfigurationResult.Success();
            }
            catch (DbUpdateConcurrencyException)
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(CancellationToken.None);
                commandDb.ChangeTracker.Clear();
                return TokenConfigurationResult.Failure(
                    "The token lock state changed concurrently. Reload and retry.");
            }
            catch
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(CancellationToken.None);
                commandDb.ChangeTracker.Clear();
                throw;
            }
        }
        finally { MutationGate.Release(); }
    }

    private async Task<Guid?> AuthorizeAsync(CancellationToken ct)
    {
        var guard = await sessionGuard.AuthorizeAsync("TokenConfiguration", requireAdmin: true, requireMfaFresh: true, ct);
        if (!guard.IsAuthorized) return null;
        var auth = await authorizationService.GetCurrentAsync();
        if (!auth.IsAdmin || !auth.IsMfaAuthenticated || !auth.IsMfaFresh || !Guid.TryParse(auth.AdminUserId, out var id)) return null;
        return await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.Enabled && u.IsAdmin, ct) ? id : null;
    }

    private static Task AuditAsync(IAuditService audit, string eventType, Guid adminId, RegisteredToken token, CancellationToken ct) =>
        audit.RecordAuditAsync(new AuditRecord("TokenConfiguration", eventType, AuditOutcomes.Success,
            AuditActorTypes.AdminUser, ActorUserId: adminId,
             Metadata: new Dictionary<string, object?> { ["registeredTokenId"] = token.Id, ["certificateCount"] = token.Certificates.Count }), ct);

    private static async Task SaveAuditedAsync(SealForgeDbContext commandDb, IAuditService commandAudit,
        string eventType, Guid adminId, RegisteredToken token, CancellationToken ct, Action? commitStarting = null)
    {
        await using var transaction = commandDb.Database.IsRelational() ? await commandDb.Database.BeginTransactionAsync(ct) : null;
        try
        {
            await commandDb.SaveChangesAsync(ct);
            await AuditAsync(commandAudit, eventType, adminId, token, ct);
            commitStarting?.Invoke();
            if (transaction is not null) await transaction.CommitAsync(ct);
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task CleanupKnownFailedEnrollmentAsync(SealForgeDbContext commandDb)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (await commandDb.RegisteredTokens.AsNoTracking().AnyAsync(t => t.Enabled, timeout.Token))
                return;
            await pinSecretService.ZeroizeAsync(timeout.Token);
        }
        catch
        {
            // Preserve original enrollment failure; cleanup is best-effort.
        }
    }

    private async Task<PinStoreOperationResponse> ZeroizeAfterCommitAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            return await pinSecretService.ZeroizeAsync(timeout.Token);
        }
        catch
        {
            return new PinStoreOperationResponse(false, "Worker encrypted PIN store timed out.");
        }
    }

    private static string SanitizeCleanupWarning(string? message) => message switch
    {
        "Worker encrypted PIN store timed out." => "Worker PIN cleanup timed out. Re-enter the PIN before signing, or restart the worker.",
        "Worker encrypted PIN store is unavailable." => "Worker PIN cleanup could not reach the worker. Re-enter the PIN before signing, or restart the worker.",
        _ => "Worker PIN cleanup was rejected. Re-enter the PIN before signing, or restart the worker."
    };
}
