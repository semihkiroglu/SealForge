namespace SealForge.Application.Dtos;

/// <summary>
/// Consolidated token-health data for health warning evaluation.
/// Contains sanitized fields from the worker token-status endpoint
/// and the soft-locked key-access count from the database.
/// </summary>
public sealed record TokenHealthSnapshot(
    HardwareTokenStatus Status,
    bool PinSecretFileConfigured,
    bool PinSecretFileExists,
    bool PinSecretFileReadable,
    bool PinSecretFileOwnerOnly,
    bool PinSecretFileHasContent,
    bool? CertificateThumbprintMatches,
    int SoftLockedKeyCount,
    bool EndpointReachable,
    string? UnreachableMessage,
    // Signing-tool readiness (defaults to healthy when unknown)
    bool JsignAvailable = true,
    bool VerificationAvailable = true,
    bool TimestampReachable = true);
