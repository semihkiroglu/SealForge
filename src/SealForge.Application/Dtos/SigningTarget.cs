namespace SealForge.Application.Dtos;

/// <summary>
/// Immutable signing target authorized by a persisted certificate permission.
/// Every native step must match these exact values; nothing may be defaulted to
/// a module default, a first certificate or a first token-present slot.
/// </summary>
/// <param name="CertificateThumbprint">SHA-1 thumbprint (40 hex) for display/audit.</param>
/// <param name="CertificateFingerprint">SHA-256 over the full DER (64 hex); authoritative identity.</param>
/// <param name="KeyId">Full CKA_ID (hex) of the authorized certificate/private key object.</param>
public sealed record SigningTarget(
    Guid RegisteredTokenId,
    Guid TokenCertificateId,
    string ModulePath,
    ulong SlotId,
    string TokenSerial,
    string TokenManufacturer,
    string CertificateThumbprint,
    string CertificateFingerprint,
    string CertificateLabel,
    string KeyId,
    string TimestampUrl = "");
