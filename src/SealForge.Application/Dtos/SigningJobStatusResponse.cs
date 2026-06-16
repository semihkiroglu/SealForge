using SealForge.Domain.Enums;

namespace SealForge.Application.Dtos;

/// <summary>
/// Status response for a signing job. Intentionally minimal — no download convenience fields are included.
/// </summary>
public record SigningJobStatusResponse(
    Guid JobId,
    string Status,
    string FileName,
    string? ArtifactType,
    string? ClientCorrelationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string? FailureReason);
