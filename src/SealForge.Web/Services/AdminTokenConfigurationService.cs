using System.Globalization;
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

        return new TokenSelection(
            slotId,
            TokenLabel: null,
            CertificateLabel: EmptyToNull(selectedLabel),
            CertificateThumbprint: EmptyToNull(selectedThumbprint),
            SourceLib: sourceLib);
    }

    public async Task<TokenConfigurationResult> SaveSelectionAsync(
        TokenSlotInfo token,
        CancellationToken cancellationToken = default)
    {
        if (token.Status != TokenSlotStatus.Operable)
            return TokenConfigurationResult.Failure("Only an operable token can be selected.");

        if (string.IsNullOrWhiteSpace(token.SourceLib))
            return TokenConfigurationResult.Failure("The token source library is unavailable.");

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
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SelectedLabel,
            token.CertificateLabel ?? token.Label ?? string.Empty,
            "Selected PKCS#11 certificate label (CKA_LABEL), falling back to the token label.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SelectedThumbprint,
            token.CertificateThumbprint ?? string.Empty,
            "Selected PKCS#11 certificate SHA-1 thumbprint.",
            cancellationToken);
        await UpsertAsync(
            TokenRuntimeConfigurationKeys.SourceLib,
            token.SourceLib,
            "Selected PKCS#11 source library path.",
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
                [TokenRuntimeConfigurationKeys.SelectedLabel] = token.CertificateLabel ?? token.Label,
                [TokenRuntimeConfigurationKeys.SelectedThumbprint] = token.CertificateThumbprint,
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
