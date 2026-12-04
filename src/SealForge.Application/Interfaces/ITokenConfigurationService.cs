using SealForge.Application.Dtos;

namespace SealForge.Application.Interfaces;

/// <summary>One physical registration in V1; every certificate is inventoried without a default.</summary>
public sealed record TokenRegistration(Guid Id, ulong SlotId, string TokenLabel, string SourceLib,
    string TokenSerial, string TokenManufacturer, string TimestampUrl, bool PinPersist,
    IReadOnlyList<TokenCertificateInfo> Certificates);

public sealed record TokenOperationalSettings(string TimestampUrl, bool PinPersist);

public sealed record TokenConfigurationResult(bool Succeeded, string? Error = null, string? Warning = null)
{
    public static TokenConfigurationResult Success() => new(true);
    public static TokenConfigurationResult Failure(string error) => new(false, error);
}

public interface ITokenLifecycleService
{
    /// <summary>
    /// Refreshes the certificate inventory of the current physical registration
    /// by module/slot/serial/manufacturer. Existing fingerprints keep their IDs;
    /// new certificates are added; missing certificates are retired, not deleted.
    /// </summary>
    Task<TokenConfigurationResult> RefreshInventoryAsync(
        Guid expectedRegistrationId,
        TokenSlotInfo requested,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the most recently retired token registration, if any.</summary>
    Task<TokenRegistration?> GetPreviousRegistrationAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Migrates permissions from the previous retired registration to the current
    /// one by exact, unique certificate label. Permission IDs are preserved and
    /// their revision is bumped; unmatched permissions are disabled.
    /// </summary>
    Task<TokenConfigurationResult> MigratePermissionsFromPreviousAsync(
        Guid currentRegistrationId,
        CancellationToken cancellationToken = default);
}

public interface ITokenConfigurationService
{
    Task<TokenRegistration?> GetRegistrationAsync(CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> RegisterAsync(TokenSlotInfo token, TokenOperationalSettings settings,
        EncryptedPinBlob encryptedPin, CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> UpdateSettingsAsync(Guid expectedRegistrationId,
        TokenOperationalSettings originalSettings, TokenOperationalSettings settings,
        CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> ReplacePinAsync(Guid expectedRegistrationId, EncryptedPinBlob encryptedPin,
        CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> RemoveAsync(Guid expectedRegistrationId,
        CancellationToken cancellationToken = default);
    Task<TokenConfigurationResult> ReEnableKeyAccessAsync(Guid keyAccessStateId,
        string confirmationPhrase, CancellationToken cancellationToken = default);
}
