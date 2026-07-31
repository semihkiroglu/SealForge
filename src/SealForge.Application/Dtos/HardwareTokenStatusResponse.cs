using System.Text.Json.Serialization;

namespace SealForge.Application.Dtos;

/// <summary>
/// Hardware token operational status for UI display and API responses.
/// Enum member names match the serialized string values exactly.
/// </summary>
public enum HardwareTokenStatus
{
    Detected,
    NotDetected,
    NotConfigured,
    Unavailable
}

/// <summary>
/// Sanitized hardware-token status returned by the worker status endpoint.
/// It never contains the PIN or the contents of the PIN secret file.
/// </summary>
public sealed record HardwareTokenStatusResponse(
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    HardwareTokenStatus Status,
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
    public static HardwareTokenStatusResponse Unavailable(string message) => new(
        HardwareTokenStatus.Unavailable,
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
