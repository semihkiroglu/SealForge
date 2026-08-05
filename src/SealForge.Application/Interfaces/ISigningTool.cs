using SealForge.Domain.Enums;

namespace SealForge.Application.Interfaces;

public interface ISigningTool
{
    ArtifactType SupportedArtifacts { get; }

    Task<SigningResult> SignAsync(string filePath, ArtifactType artifactType, CancellationToken cancellationToken = default);

    Task<TimestampResult> TimestampAsync(string filePath, CancellationToken cancellationToken = default);
}

public record SigningResult(
    string FilePath,
    bool Success,
    string? Message = null,
    string? CertificateThumbprint = null,
    string? TimestampUrl = null,
    SigningErrorCode? ErrorCode = null,
    string? Detail = null);

public record TimestampResult(string FilePath, bool Success, string? Message = null);
