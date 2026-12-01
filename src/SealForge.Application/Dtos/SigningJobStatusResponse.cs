using SealForge.Domain.Entities;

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
    string? ErrorCode)
{
    public static SigningJobStatusResponse FromJob(SigningJob job) => new(
        job.Id, job.Status.ToString(), job.FileName, job.ArtifactType.ToString(),
        job.ClientCorrelationId, job.CreatedAt, job.CompletedAt, job.FailureReason, job.ErrorCode);
}
