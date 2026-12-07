using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Explicit token/certificate migration. Previews are read-only; commits must
/// re-scan and match the preview snapshot before writing. Add Token remains in
/// <see cref="AdminTokenConfigurationService"/> and is not called here.
/// </summary>
public sealed class AdminTokenMigrationService(
    SealForgeDbContext db,
    IAdminActionAuthorizationService authorizationService,
    ISessionAuthorizationGuard sessionGuard,
    WorkerTokenSlotsService workerInventory) : ITokenMigrationService
{
    private static readonly TokenMigrationAssignmentSummary EmptySummary =
        new(0, 0, Array.Empty<string>(), Array.Empty<string>());

    public async Task<TokenMigrationPreviewResult> PreviewCurrentTokenAsync(
        Guid sourceRegistrationId,
        CancellationToken cancellationToken = default)
    {
        if (!await AuthorizeAsync(cancellationToken))
            return TokenMigrationPreviewResult.Failure(
                "A fresh MFA-authenticated administrator session is required.");

        var registration = await db.RegisteredTokens.AsNoTracking()
            .Include(token => token.Certificates)
            .SingleOrDefaultAsync(
                token => token.Enabled && token.Id == sourceRegistrationId,
                cancellationToken);
        if (registration is null)
            return TokenMigrationPreviewResult.Failure(
                "The current token registration is stale. Reload and retry.");

        var assignments = await LoadAssignmentsAsync(registration.Id, cancellationToken);
        var summaries = BuildSummaries(assignments);

        var requested = new TokenSlotInfo(
            registration.SlotId,
            registration.Label,
            registration.Serial,
            registration.Manufacturer,
            registration.ModulePath,
            TokenSlotStatus.Operable);
        var inventory = await workerInventory.GetEnrollmentInventoryAsync(
            requested,
            cancellationToken);
        if (!inventory.Succeeded || inventory.Token is null)
            return TokenMigrationPreviewResult.Failure(
                inventory.Error ?? "The authenticated token inventory failed.");
        var observed = inventory.Token;
        if (!IdentityMatches(registration, observed))
            return TokenMigrationPreviewResult.Failure(
                "The worker returned a different physical token identity. Migration was not applied.");
        if (observed.Certificates is not { Count: > 0 })
            return TokenMigrationPreviewResult.Failure(
                "The current token has no readable certificate inventory.");

        var now = DateTimeOffset.UtcNow;
        var newCertificates = new List<TokenMigrationNewCertificate>();
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in observed.Certificates)
        {
            if (item.Error is not null || item.Der is not { Length: > 0 })
                return TokenMigrationPreviewResult.Failure(
                    "A certificate is missing its public DER data. Migration was not applied.");

            var thumbprint = Convert.ToHexString(SHA1.HashData(item.Der));
            var fingerprint = Convert.ToHexString(SHA256.HashData(item.Der));
            if (!string.Equals(thumbprint, item.Thumbprint, StringComparison.OrdinalIgnoreCase))
                return TokenMigrationPreviewResult.Failure(
                    "Certificate inventory fingerprint validation failed. Migration was not applied.");
            if (!fingerprints.Add(fingerprint))
                return TokenMigrationPreviewResult.Failure(
                    "The token exposes ambiguous duplicate certificate objects. Migration was not applied.");

            var eligibility = string.IsNullOrWhiteSpace(item.KeyId)
                ? "No private key identity is present."
                : CodeSigningCertificatePolicy.Validate(item.Der, now);
            newCertificates.Add(new TokenMigrationNewCertificate(
                item.Label ?? string.Empty,
                thumbprint,
                fingerprint,
                item.KeyId ?? string.Empty,
                eligibility is null,
                eligibility));
        }

        var activeOld = registration.Certificates
            .Where(certificate => !certificate.IsRetired)
            .ToArray();
        var unchanged = activeOld
            .Where(certificate => fingerprints.Contains(certificate.Fingerprint))
            .Select(certificate => certificate.Fingerprint)
            .ToArray();
        var missing = activeOld
            .Where(certificate => !fingerprints.Contains(certificate.Fingerprint))
            .Select(certificate => certificate.Fingerprint)
            .ToArray();
        var reactivatable = registration.Certificates
            .Where(certificate => certificate.IsRetired &&
                fingerprints.Contains(certificate.Fingerprint))
            .Select(certificate => certificate.Fingerprint)
            .ToArray();

        var oldCertificates = registration.Certificates
            .Where(certificate => !certificate.IsRetired ||
                summaries.ContainsKey(certificate.Id))
            .OrderBy(certificate => certificate.Label, StringComparer.Ordinal)
            .Select(certificate => new TokenMigrationOldCertificate(
                certificate.Id,
                certificate.Label,
                certificate.Thumbprint,
                certificate.Fingerprint,
                certificate.KeyId,
                certificate.IsRetired,
                summaries.GetValueOrDefault(certificate.Id) ?? EmptySummary))
            .ToArray();

        var target = new TokenMigrationTarget(
            observed.SlotId,
            observed.Label ?? registration.Label,
            observed.Serial,
            observed.Manufacturer,
            observed.SourceLib ?? registration.ModulePath);
        var source = new TokenMigrationSource(
            registration.Id,
            registration.SlotId,
            registration.Label,
            registration.Serial,
            registration.Manufacturer,
            registration.ModulePath,
            registration.TimestampUrl,
            registration.PinPersist,
            Attached: true);
        var snapshot = new TokenMigrationSnapshot(
            registration.Id,
            oldCertificates
                .Select(certificate => certificate.Fingerprint)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            assignments
                .Select(assignment => new TokenMigrationAssignmentRevision(
                    assignment.Id,
                    assignment.Revision))
                .ToArray(),
            fingerprints.OrderBy(fingerprint => fingerprint, StringComparer.Ordinal).ToArray(),
            target);

        var changed = missing.Length > 0 ||
            reactivatable.Length > 0 ||
            newCertificates.Any(certificate => !registration.Certificates
                .Any(old => old.Fingerprint == certificate.Fingerprint));
        var preview = new TokenMigrationPreview(
            TokenMigrationMode.CurrentTokenCertificates,
            source,
            target,
            oldCertificates,
            newCertificates,
            unchanged,
            missing,
            reactivatable,
            snapshot,
            changed ? null : "No certificate change detected.");
        return TokenMigrationPreviewResult.Success(preview);
    }

    public Task<TokenMigrationPreviewResult> PreviewNewTokenAsync(
        Guid sourceRegistrationId,
        TokenMigrationTarget target,
        EncryptedPinBlob encryptedPin,
        CancellationToken cancellationToken = default)
        => Task.FromResult(TokenMigrationPreviewResult.Failure(
            "New-token migration preview is not available yet."));

    public Task<TokenConfigurationResult> CommitCurrentTokenAsync(
        TokenCurrentCertificateCommitRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(TokenConfigurationResult.Failure(
            "Current-token migration commit is not available yet."));

    public Task<TokenConfigurationResult> CommitNewTokenAsync(
        TokenNewTokenCommitRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(TokenConfigurationResult.Failure(
            "New-token migration commit is not available yet."));

    private async Task<List<AssignmentRow>> LoadAssignmentsAsync(
        Guid registrationId,
        CancellationToken cancellationToken)
    {
        var rows = await db.SigningAssignments.AsNoTracking()
            .Where(assignment => assignment.TokenCertificate.RegisteredTokenId == registrationId)
            .Select(assignment => new AssignmentRow(
                assignment.Id,
                assignment.Revision,
                assignment.Enabled,
                assignment.TokenCertificateId,
                assignment.UserId,
                assignment.ApiClientId))
            .ToListAsync(cancellationToken);

        var userIds = rows
            .Where(row => row.UserId.HasValue)
            .Select(row => row.UserId!.Value)
            .Distinct()
            .ToArray();
        var clientIds = rows
            .Where(row => row.ApiClientId.HasValue)
            .Select(row => row.ApiClientId!.Value)
            .Distinct()
            .ToArray();
        var users = userIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.Users.AsNoTracking()
                .Where(user => userIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.DisplayName, cancellationToken);
        var clients = clientIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.ApiClients.AsNoTracking()
                .Where(client => clientIds.Contains(client.Id))
                .ToDictionaryAsync(client => client.Id, client => client.Name, cancellationToken);

        return rows.Select(row => row with
        {
            PrincipalName = row.UserId is { } userId
                ? users.GetValueOrDefault(userId) ?? $"user {userId}"
                : clients.GetValueOrDefault(row.ApiClientId!.Value) ?? $"client {row.ApiClientId}"
        }).ToList();
    }

    private static Dictionary<Guid, TokenMigrationAssignmentSummary> BuildSummaries(
        IReadOnlyList<AssignmentRow> assignments) =>
        assignments
            .GroupBy(assignment => assignment.CertificateId)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var enabled = group.Where(assignment => assignment.Enabled).ToArray();
                    var disabled = group.Where(assignment => !assignment.Enabled).ToArray();
                    return new TokenMigrationAssignmentSummary(
                        enabled.Length,
                        disabled.Length,
                        enabled.Select(assignment => assignment.PrincipalName)
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(name => name, StringComparer.Ordinal)
                            .ToArray(),
                        disabled.Select(assignment => assignment.PrincipalName)
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(name => name, StringComparer.Ordinal)
                            .ToArray());
                });

    private async Task<bool> AuthorizeAsync(CancellationToken cancellationToken)
    {
        var guard = await sessionGuard.AuthorizeAsync(
            "TokenMigration",
            requireAdmin: true,
            requireMfaFresh: true,
            cancellationToken);
        if (!guard.IsAuthorized)
            return false;
        var authorization = await authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminId))
            return false;

        return await db.Users.AsNoTracking()
            .AnyAsync(user => user.Id == adminId && user.Enabled && user.IsAdmin, cancellationToken);
    }

    private static bool IdentityMatches(RegisteredToken registration, TokenSlotInfo observed) =>
        observed.SlotId == registration.SlotId &&
        string.Equals(observed.SourceLib, registration.ModulePath, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(observed.Serial, registration.Serial, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(observed.Manufacturer, registration.Manufacturer, StringComparison.OrdinalIgnoreCase);

    private sealed record AssignmentRow(
        Guid Id,
        Guid Revision,
        bool Enabled,
        Guid CertificateId,
        Guid? UserId,
        Guid? ApiClientId,
        string PrincipalName = "");
}
