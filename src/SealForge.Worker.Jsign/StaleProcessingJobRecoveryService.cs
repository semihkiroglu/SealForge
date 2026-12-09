using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;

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
    ILogger<StaleProcessingJobRecoveryService> logger)
{
    private const string RecoveryErrorCode = "WORKER_INTERRUPTED";
    private const string RecoveryFailedReason =
        "Worker interrupted before completion. The artifact could not be verified; resubmit the job.";

    public async Task<int> RecoverAsync(CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var nullLeaseCutoff = now.AddMinutes(-5);
        var staleIds = await db.SigningJobs
            .Where(job =>
                job.Status == SigningJobStatus.Processing &&
                ((job.LeaseExpiresAt != null && job.LeaseExpiresAt <= now) ||
                 (job.LeaseExpiresAt == null &&
                  (job.LeasedAt ?? job.CreatedAt) <= nullLeaseCutoff)))
            .OrderBy(job => job.LeaseExpiresAt ?? job.CreatedAt)
            .Take(20)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);

        var recovered = 0;
        foreach (var jobId in staleIds)
        {
            // Re-query after every failure. ChangeTracker.Clear() detaches the
            // remaining candidates; reusing those detached entities could save
            // nothing and still delete their inputs.
            var job = await db.SigningJobs.SingleOrDefaultAsync(
                candidate => candidate.Id == jobId, cancellationToken);
            if (job is null || job.Status != SigningJobStatus.Processing)
                continue;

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
        try
        {
            await storage.CleanupJobOutputsAsync(job.Id.ToString("N"), CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not clear previous outputs for stale job {JobId}.", job.Id);
        }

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

        // A recovered package proves only the outer package signature. For a
        // job that also signs files inside the package, the completed inner
        // signatures leave no durable evidence after a crash, so a partially
        // rebuilt package must not be published as a success.
        if (job.NupkgInnerArtifactTypes != 0)
        {
            await FailAsync(
                job,
                "Worker interrupted during NuGet inner-file signing. The completed inner " +
                "signatures cannot be proven; resubmit the job.",
                detail: null,
                cancellationToken);
            return false;
        }

        string processingCopyPath;
        try
        {
            processingCopyPath = await storage.CreateProcessingCopyAsync(
                job.InputArtifactReference,
                job.Id.ToString("N"),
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

        var terminalStateSaved = false;
        try
        {
            var recovered = await RecoverJobWithCopyAsync(job, processingCopyPath, cancellationToken);
            // Both the success and failure paths persist a terminal state
            // before returning. Only then is it safe to discard the signed copy.
            terminalStateSaved = true;
            return recovered;
        }
        finally
        {
            if (terminalStateSaved)
            {
                try
                {
                    await storage.DeleteProcessingCopyAsync(processingCopyPath, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Recovered job {JobId}, but its processing copy could not be deleted.",
                        job.Id);
                }
            }
        }
    }

    private async Task<bool> RecoverJobWithCopyAsync(
        SigningJob job,
        string processingPath,
        CancellationToken cancellationToken)
    {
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
            processingPath,
            job.ArtifactType,
            job.CertificateFingerprint!,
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

        var fileHash = await ComputeSha256HashAsync(processingPath, cancellationToken);
        var outputReference = await storage.StoreForJobAsync(
            processingPath,
            "output",
            job.Id.ToString("N"),
            cancellationToken);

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
        var evidenceMetadata = new Dictionary<string, object?>
        {
            ["recoveredAfterLeaseExpiry"] = true,
            ["certificateFingerprint"] = job.CertificateFingerprint,
            ["fileHash"] = fileHash
        };
        db.AuditEvents.Add(AuditEventFactory.Create(new AuditRecord(
            "SigningLifecycle",
            AuditEventTypes.VerificationSucceeded,
            AuditOutcomes.Success,
            AuditActorTypes.Worker,
            JobId: job.Id,
            ClientCorrelationId: job.ClientCorrelationId,
            Metadata: evidenceMetadata)));
        db.AuditEvents.Add(AuditEventFactory.Create(new AuditRecord(
            "SigningLifecycle",
            AuditEventTypes.SigningRecovered,
            AuditOutcomes.Success,
            AuditActorTypes.Worker,
            JobId: job.Id,
            ClientCorrelationId: job.ClientCorrelationId,
            Metadata: evidenceMetadata)));
        await db.SaveChangesAsync(cancellationToken);

        try
        {
            await storage.DeleteAsync(job.InputArtifactReference!, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Recovered job {JobId}, but its input artifact could not be deleted.",
                job.Id);
        }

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
        db.AuditEvents.Add(AuditEventFactory.Create(new AuditRecord(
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
            })));
        await db.SaveChangesAsync(cancellationToken);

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
