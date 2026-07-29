namespace SealForge.Application.Dtos;

/// <summary>
/// Sanitized hardware-token status returned by the worker status endpoint.
/// It never contains the PIN or the contents of the PIN secret file.
/// </summary>
public sealed record HardwareTokenStatusResponse(
    string Status,
    bool ModuleConfigured,
    bool ModuleAvailable,
    bool ConfigurationComplete,
    bool TokenDetected,
    string? TokenLabel,
    string? TokenSerialNumber,
    IReadOnlyList<string> TokenCertificateThumbprints,
    string? TokenCertificateThumbprint,
    string? ConfiguredCertificateThumbprint,
    bool? CertificateThumbprintMatches,
    bool PinSecretFileConfigured,
    bool PinSecretFileExists,
    bool PinSecretFileReadable,
    bool PinSecretFileOwnerOnly,
    bool PinSecretFileHasContent,
    string? Message,
    DateTimeOffset CheckedAtUtc)
{
    public const string DetectedStatus = "Detected";
    public const string NotDetectedStatus = "NotDetected";
    public const string NotConfiguredStatus = "NotConfigured";
    public const string UnavailableStatus = "Unavailable";

    public static HardwareTokenStatusResponse Unavailable(string message) => new(
        UnavailableStatus,
        ModuleConfigured: false,
        ModuleAvailable: false,
        ConfigurationComplete: false,
        TokenDetected: false,
        TokenLabel: null,
        TokenSerialNumber: null,
        TokenCertificateThumbprints: Array.Empty<string>(),
        TokenCertificateThumbprint: null,
        ConfiguredCertificateThumbprint: null,
        CertificateThumbprintMatches: null,
        PinSecretFileConfigured: false,
        PinSecretFileExists: false,
        PinSecretFileReadable: false,
        PinSecretFileOwnerOnly: false,
        PinSecretFileHasContent: false,
        Message: message,
        CheckedAtUtc: DateTimeOffset.UtcNow);
}
