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
    DateTimeOffset CheckedAtUtc,

    // ── New fields (GEN-103) ──────────────────────────────────
    bool PinConfigured = false,
    bool ToolsReady = false,
    ToolsStatus? Tools = null,
    bool TimestampReachable = false,
    string? TimestampUrl = null,
    SigningCertificateStatus? SigningCertificate = null,
    IReadOnlyList<LockedInstanceEntry>? LockedInstances = null)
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

/// <summary>
/// Readiness status of the signing and verification tools on the worker.
/// </summary>
public sealed record ToolsStatus(
    bool JsignAvailable,
    bool VerificationAvailable);

/// <summary>
/// Sanitized signing certificate metadata read from the hardware token.
/// Never contains raw certificate bytes or private key material.
/// </summary>
public sealed record SigningCertificateStatus(
    bool Valid,
    string? NotAfter,
    int? DaysRemaining,
    bool? ThumbprintMatch);

/// <summary>
/// Minimal locked key-access instance entry for the health status endpoint.
/// Contains no secrets or raw error details.
/// </summary>
public sealed record LockedInstanceEntry(
    string KeyInstanceId,
    string DisplayName,
    DateTimeOffset? LockedAt);
