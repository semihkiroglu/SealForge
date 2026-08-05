using SealForge.Domain.Enums;

namespace SealForge.Application.Dtos;

/// <summary>
/// Status response for a signing job. Intentionally minimal — no download
/// convenience fields are included. FailureReason carries a short L1 message,
/// ErrorCode carries a stable machine-readable classification, and
/// FailureDetail is never included in this public response.
/// </summary>
public record SigningJobStatusResponse(
    Guid JobId,
    string Status,
    string FileName,
    string? ArtifactType,
    string? ClientCorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string? FailureReason,
    string? ErrorCode);
