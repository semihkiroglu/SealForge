using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.Services;

/// <summary>
/// Reads and writes the selected PKCS#11 token in runtime_configuration.
/// The worker remains the source of operational token metadata; the Web app
/// persists only the sanitized selection fields.
/// </summary>
public sealed class AdminTokenConfigurationService : ITokenConfigurationService
{
    private const string AuthorizationError =
        "A fresh MFA-authenticated administrator session is required.";

    private readonly SealForgeDbContext _db;
    private readonly IAdminActionAuthorizationService _authorizationService;
    private readonly ISessionAuthorizationGuard _sessionGuard;
    private readonly IAuditService _auditService;

    public AdminTokenConfigurationService(
        SealForgeDbContext db,
        IAdminActionAuthorizationService authorizationService,
        ISessionAuthorizationGuard sessionGuard,
        IAuditService auditService)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _sessionGuard = sessionGuard ?? throw new ArgumentNullException(nameof(sessionGuard));
        _auditService = auditService ?? throw new ArgumentNullException(nameof(auditService));
    }

    public async Task<TokenSelection?> GetSelectionAsync(
        CancellationToken cancellationToken = default)
    {
        var values = await _db.RuntimeConfigurations
            .AsNoTracking()
            .Where(configuration => TokenRuntimeConfigurationKeys.SelectionKeys.Contains(configuration.Key))
            .ToDictionaryAsync(configuration => configuration.Key, configuration => configuration.Value,
                StringComparer.OrdinalIgnoreCase, cancellationToken);

        if (!TryParseSlot(values, out var slotId) ||
            !values.TryGetValue(TokenRuntimeConfigurationKeys.SourceLib, out var sourceLib) ||
            string.IsNullOrWhiteSpace(sourceLib))
        {
            return null;
        }

        values.TryGetValue(TokenRuntimeConfigurationKeys.SelectedLabel, out var selectedLabel);
        values.TryGetValue(TokenRuntimeConfigurationKeys.SelectedThumbprint, out var selectedThumbprint);
        values.TryGetValue(TokenRuntimeConfigurationKeys.RegisteredLabel, out var registeredLabel);
        values.TryGetValue(TokenRuntimeConfigurationKeys.RegisteredSerial, out var registeredSerial);
        values.TryGetValue(TokenRuntimeConfigurationKeys.CertificateInventory, out var inventoryJson);

        return new TokenSelection(
            slotId,
            TokenLabel: EmptyToNull(registeredLabel),
            CertificateLabel: EmptyToNull(selectedLabel),
            CertificateThumbprint: EmptyToNull(selectedThumbprint),
            SourceLib: sourceLib,
            TokenSerial: EmptyToNull(registeredSerial),
            Certificates: ReadInventory(inventoryJson));
    }

    public async Task<TokenConfigurationResult> SaveSelectionAsync(
        TokenSlotInfo token,
        CancellationToken cancellationToken = default)
    {
        if (token.Status != TokenSlotStatus.Operable)
            return TokenConfigurationResult.Failure("Only an operable token can be selected.");

        if (string.IsNullOrWhiteSpace(token.SourceLib))
            return TokenConfigurationResult.Failure("The token source library is unavailable.");

        // A token is enrolled with its entire public certificate inventory.
        // A signing certificate is NEVER chosen here; a principal must be
        // explicitly authorized for one certificate by Signing Permissions.
        var certificates = GetCertificates(token);
        if (certificates.Count == 0)
            return TokenConfigurationResult.Failure("The token has no readable X.509 certificates.");

        var guardResult = await _sessionGuard.AuthorizeAsync(
            "TokenConfiguration",
            requireAdmin: true,
            requireMfaFresh: true,
            cancellationToken);
        if (!guardResult.IsAuthorized)
            return TokenConfigurationResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminUserId))
        {
            return TokenConfigurationResult.Failure(AuthorizationError);
        }

        var currentAdmin = await _db.Users
            .AsNoTracking()
            .AnyAsync(user => user.Id == adminUserId && user.Enabled && user.IsAdmin, cancellationToken);
        if (!currentAdmin)
            return TokenConfigurationResult.Failure(AuthorizationError);

        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SelectedSlot,
            token.SlotId.ToString(CultureInfo.InvariantCulture),
            "Selected PKCS#11 token slot.",
            cancellationToken);
        // Clear any legacy single-certificate selection on re-enrollment.
        // No implicit first-certificate fallback is permitted.
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SelectedLabel,
            string.Empty,
            "Legacy certificate selector; deliberately unset for certificate-permission routing.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SelectedThumbprint,
            string.Empty,
            "Legacy certificate selector; deliberately unset for certificate-permission routing.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SourceLib,
            token.SourceLib,
            "Registered PKCS#11 module path.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.RegisteredLabel,
            token.Label ?? string.Empty,
            "Registered token label.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.RegisteredSerial,
            token.Serial ?? string.Empty,
            "Registered token serial for stable inventory matching.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.CertificateInventory,
            JsonSerializer.Serialize(certificates),
            "Public certificate inventory captured during token registration.",
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        // The selection fields are public token metadata; no PIN or secret is
        // included in this audit event.
        await _auditService.RecordAuditAsync(new AuditRecord(
            "TokenConfiguration",
            "TokenConfigurationSelected",
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                [TokenRuntimeConfigurationKeys.SelectedSlot] = token.SlotId,
                [TokenRuntimeConfigurationKeys.RegisteredLabel] = token.Label,
                [TokenRuntimeConfigurationKeys.RegisteredSerial] = token.Serial,
                ["certificateCount"] = certificates.Count,
                [TokenRuntimeConfigurationKeys.SourceLib] = token.SourceLib
            }),
            cancellationToken);

        return TokenConfigurationResult.Success();
    }

    public async Task<TokenConfigurationResult> ClearSelectionAsync(
        CancellationToken cancellationToken = default)
    {
        var guardResult = await _sessionGuard.AuthorizeAsync(
            "TokenConfiguration",
            requireAdmin: true,
            requireMfaFresh: true,
            cancellationToken);
        if (!guardResult.IsAuthorized)
            return TokenConfigurationResult.Failure(guardResult.FailureReason ?? AuthorizationError);

        var authorization = await _authorizationService.GetCurrentAsync();
        if (!authorization.IsAdmin ||
            !authorization.IsMfaAuthenticated ||
            !authorization.IsMfaFresh ||
            !Guid.TryParse(authorization.AdminUserId, out var adminUserId))
        {
            return TokenConfigurationResult.Failure(AuthorizationError);
        }

        var currentAdmin = await _db.Users
            .AsNoTracking()
            .AnyAsync(user => user.Id == adminUserId && user.Enabled && user.IsAdmin, cancellationToken);
        if (!currentAdmin)
            return TokenConfigurationResult.Failure(AuthorizationError);

        var selectionRows = await _db.RuntimeConfigurations
            .Where(configuration => TokenRuntimeConfigurationKeys.SelectionKeys.Contains(configuration.Key))
            .ToListAsync(cancellationToken);

        _db.RuntimeConfigurations.RemoveRange(selectionRows);
        await _db.SaveChangesAsync(cancellationToken);

        // The selection fields are public token metadata; no PIN or secret is
        // included in this audit event.
        await _auditService.RecordAuditAsync(new AuditRecord(
            "TokenConfiguration",
            "TokenConfigurationRemoved",
            AuditOutcomes.Success,
            AuditActorTypes.AdminUser,
            ActorUserId: adminUserId,
            Metadata: new Dictionary<string, object?>
            {
                ["removedKeys"] = selectionRows.Select(row => row.Key).ToArray()
            }),
            cancellationToken);

        return TokenConfigurationResult.Success();
    }

    private static IReadOnlyList<TokenCertificateInfo> GetCertificates(TokenSlotInfo token)
    {
        var inventory = token.Certificates ??
            (string.IsNullOrWhiteSpace(token.CertificateThumbprint)
                ? Array.Empty<TokenCertificateInfo>()
                : new[] { new TokenCertificateInfo(token.CertificateThumbprint, token.CertificateLabel) });

        return inventory
            .Where(certificate => certificate.Thumbprint is { Length: 40 } value &&
                value.All(Uri.IsHexDigit))
            .GroupBy(certificate => certificate.Thumbprint!, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }

    private static IReadOnlyList<TokenCertificateInfo> ReadInventory(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<TokenCertificateInfo>();

        try
        {
            var certificates = JsonSerializer.Deserialize<List<TokenCertificateInfo>>(json);
            return certificates is null ? Array.Empty<TokenCertificateInfo>() : certificates;
        }
        catch (JsonException)
        {
            // A corrupt inventory is never interpreted as an authorized certificate.
            return Array.Empty<TokenCertificateInfo>();
        }
    }

    private async Task UpsertAsync(
        string key,
        string value,
        string description,
        CancellationToken cancellationToken)
    {
        var configuration = await _db.RuntimeConfigurations
            .SingleOrDefaultAsync(item => item.Key == key, cancellationToken);

        if (configuration is null)
        {
            _db.RuntimeConfigurations.Add(new RuntimeConfiguration(
                key,
                value,
                description,
                isRuntimeModifiable: true));
            return;
        }

        configuration.SetValue(value);
    }

    private static bool TryParseSlot(
        IReadOnlyDictionary<string, string> values,
        out ulong slotId)
    {
        slotId = 0;
        return values.TryGetValue(TokenRuntimeConfigurationKeys.SelectedSlot, out var rawSlot) &&
            ulong.TryParse(rawSlot, NumberStyles.Integer, CultureInfo.InvariantCulture, out slotId);
    }

    private static string? EmptyToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;
}
