using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Recovers signing jobs left in Processing after a worker crash or OOM kill.
/// The artifact is verified against the job's authorized certificate fingerprint
/// before it is finalized. No signing operation is replayed: an in-place artifact
/// may already be signed, so the safe outcomes are verified-ready or failed-closed.
/// </summary>
public sealed class StaleProcessingJobRecoveryService(
    SealForgeDbContext db,
    IArtifactStorage storage,
    IVerificationTool verification,
    ISigningPermissionAuthorizationService permissions,
    IAuditService audit,
    ILogger<StaleProcessingJobRecoveryService> logger)
{
    private const string RecoveryErrorCode = "WORKER_INTERRUPTED";
    private const string RecoveryFailedReason =
        "Worker interrupted before completion. The artifact could not be verified; resubmit the job.";

    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        // A crashed legacy worker could leave Processing with no lease at all.
        // Only adopt that state after a grace period so a live handoff is not
        // stolen. Normal lease expiry keeps the original path.
        var nullLeaseCutoff = now.AddMinutes(-5);
        var staleJobs = await db.SigningJobs
            .Where(job =>
                job.Status == SigningJobStatus.Processing &&
                ((job.LeaseExpiresAt != null && job.LeaseExpiresAt <= now) ||
                 (job.LeaseExpiresAt == null &&
                  (job.LeasedAt ?? job.CreatedAt) <= nullLeaseCutoff)))
            .OrderBy(job => job.LeaseExpiresAt ?? job.CreatedAt)
            .Take(20)
            .ToListAsync(cancellationToken);

        if (staleJobs.Count == 0)
            return 0;

        var recovered = 0;
        foreach (var job in staleJobs)
        {
            try
            {
                if (await RecoverJobAsync(job, cancellationToken))
                    recovered++;
            }
            catch (DbUpdateConcurrencyException)
            {
                logger.LogInformation(
                    "Skipped stale job {JobId}; another process changed it during recovery.",
                    job.Id);
                db.ChangeTracker.Clear();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Could not recover stale job {JobId}.", job.Id);
                db.ChangeTracker.Clear();
            }
        }

        if (recovered > 0)
            logger.LogInformation("Recovered {Count} stale signing job(s).", recovered);

        return recovered;
    }

    private async Task<bool> RecoverJobAsync(
        SigningJob job,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(job.InputArtifactReference) ||
            string.IsNullOrWhiteSpace(job.CertificateFingerprint))
        {
            await FailAsync(
                job,
                "The uploaded artifact or authorized signer fingerprint is missing; resubmit the job.",
                detail: null,
                cancellationToken);
            return false;
        }

        string inputPath;
        try
        {
            inputPath = await storage.PrepareForProcessingAsync(
                job.InputArtifactReference,
                cancellationToken);
        }
        catch (Exception ex)
        {
            await FailAsync(
                job,
                "The uploaded artifact is no longer available; resubmit the job.",
                ex.Message,
                cancellationToken);
            return false;
        }

        var authorization = await permissions.AuthorizeJobAsync(job, cancellationToken);
        if (!authorization.IsAuthorized)
        {
            await FailAsync(
                job,
                "The signing permission is no longer valid; resubmit the job.",
                authorization.Error,
                cancellationToken);
            return false;
        }

        var verificationResult = await verification.VerifyAsync(
            inputPath,
            job.ArtifactType,
            job.CertificateFingerprint,
            cancellationToken);
        if (!verificationResult.IsSigned)
        {
            await FailAsync(
                job,
                RecoveryFailedReason,
                verificationResult.Detail ?? verificationResult.Message,
                cancellationToken);
            return false;
        }

        var fileHash = await ComputeSha256HashAsync(inputPath, cancellationToken);
        var outputReference = await storage.StoreAsync(inputPath, "output", cancellationToken);

        // Re-read permission immediately before publish. A permission revoked
        // during verification must not leave a downloadable artifact.
        var publishPermission = await ReadPermissionAsync(job, cancellationToken);
        if (!publishPermission.IsAuthorized ||
            (job.SigningAssignmentId.HasValue && !publishPermission.MatchesJob(job)))
        {
            try
            {
                await storage.DeleteAsync(outputReference, CancellationToken.None);
            }
            catch
            {
                // Best-effort cleanup; the job still fails closed.
            }

            await FailAsync(
                job,
                "The signing permission was revoked, changed or is unavailable.",
                publishPermission.Error,
                cancellationToken);
            return false;
        }

        job.RecoverVerifiedOutput(outputReference);
        await db.SaveChangesAsync(cancellationToken);

        var evidenceMetadata = new Dictionary<string, object?>
        {
            ["recoveredAfterLeaseExpiry"] = true,
            ["certificateFingerprint"] = job.CertificateFingerprint,
            ["fileHash"] = fileHash
        };

        await audit.RecordAuditAsync(
            new AuditRecord(
                "SigningLifecycle",
                AuditEventTypes.VerificationSucceeded,
                AuditOutcomes.Success,
                AuditActorTypes.Worker,
                JobId: job.Id,
                ClientCorrelationId: job.ClientCorrelationId,
                Metadata: evidenceMetadata),
            cancellationToken);

        try
        {
            await storage.DeleteInputAsync(inputPath, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Recovered job {JobId}, but its input artifact could not be deleted.",
                job.Id);
        }

        await audit.RecordAuditAsync(
            new AuditRecord(
                "SigningLifecycle",
                AuditEventTypes.SigningRecovered,
                AuditOutcomes.Success,
                AuditActorTypes.Worker,
                JobId: job.Id,
                ClientCorrelationId: job.ClientCorrelationId,
                Metadata: evidenceMetadata),
            cancellationToken);

        logger.LogInformation(
            "Recovered stale job {JobId} as ReadyForDownload after lease expiry.",
            job.Id);
        return true;
    }

    private async Task<SigningPermissionDecision> ReadPermissionAsync(
        SigningJob job,
        CancellationToken cancellationToken)
    {
        try
        {
            return await permissions.AuthorizeJobAsync(job, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return SigningPermissionDecision.Denied();
        }
    }

    private async Task FailAsync(
        SigningJob job,
        string reason,
        string? detail,
        CancellationToken cancellationToken)
    {
        job.RecordSignFailure(reason, detail, RecoveryErrorCode);
        job.ReleaseLease();
        await db.SaveChangesAsync(cancellationToken);

        await audit.RecordAuditAsync(
            new AuditRecord(
                "SigningLifecycle",
                AuditEventTypes.SigningRecoveryFailed,
                AuditOutcomes.Failure,
                AuditActorTypes.Worker,
                JobId: job.Id,
                ClientCorrelationId: job.ClientCorrelationId,
                Metadata: new Dictionary<string, object?>
                {
                    ["recoveredAfterLeaseExpiry"] = false,
                    ["errorCode"] = RecoveryErrorCode
                }),
            cancellationToken);

        logger.LogWarning(
            "Failed stale job {JobId} closed after lease expiry; no signing operation was replayed.",
            job.Id);
    }

    private static async Task<string> ComputeSha256HashAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexStringLower(hash);
    }
}
