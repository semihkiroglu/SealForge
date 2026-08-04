using System.Text.Json.Serialization;

namespace SealForge.Application.Dtos;

/// <summary>
/// Operational state reported for a token-present PKCS#11 slot.
/// </summary>
public enum TokenSlotStatus
{
    Operable,
    PinRequired,
    Error
}

/// <summary>
/// Load state reported for one configured PKCS#11 module.
/// </summary>
public enum Pkcs11LibraryLoadStatus
{
    Loaded,
    LoadFailed,
    ArchitectureMismatch,
    Missing
}

/// <summary>
/// Public certificate metadata exposed by a PKCS#11 token scan.
/// </summary>
public sealed record TokenCertificateInfo(
    string? Thumbprint,
    string? Label);

/// <summary>
/// Sanitized metadata for one token-present PKCS#11 slot.
/// </summary>
public sealed record TokenSlotInfo(
    ulong SlotId,
    string? Label,
    string? Serial,
    string? Manufacturer,
    string SourceLib,
    string? CertificateThumbprint,
    string? CertificateLabel,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    TokenSlotStatus Status,
    string? ErrorCode = null,
    string? Message = null,
    IReadOnlyList<TokenCertificateInfo>? Certificates = null);

/// <summary>
/// Sanitized load result for one configured PKCS#11 module.
/// </summary>
public sealed record Pkcs11LibraryInventory(
    string SourceLib,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    Pkcs11LibraryLoadStatus Status,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    Pkcs11ModuleFailureCode? FailureCode,
    string? Message);

/// <summary>
/// Combined multi-library token inventory returned by the worker.
/// </summary>
public sealed record TokenSlotsResponse(
    IReadOnlyList<TokenSlotInfo> Tokens,
    IReadOnlyList<Pkcs11LibraryInventory> LoadedLibraries,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Machine-readable result emitted by the isolated child process.
/// </summary>
public sealed record Pkcs11ChildScanResponse(
    bool Loaded,
    [property: JsonConverter(typeof(JsonStringEnumConverter))]
    Pkcs11ModuleFailureCode? FailureCode,
    string? Message,
    IReadOnlyList<TokenSlotInfo> Tokens);
