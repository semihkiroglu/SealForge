using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;

namespace SealForge.Application.Services;

/// <summary>
/// Orchestrates the signing job processing pipeline:
/// scanner -> key access guard -> sign -> timestamp -> verify -> storage retention.
/// The worker resolves a processing file path from the neutral InputArtifactReference
/// via the storage abstraction, keeping the domain storage-neutral.
/// </summary>
public class SigningJobProcessor
{
    private readonly IArtifactScanner _scanner;
    private readonly IKeyAccessProvider _keyAccessProvider;
    private readonly ISigningTool _signingTool;
    private readonly IVerificationTool _verificationTool;
    private readonly IArtifactStorage _storage;
    private readonly KeySelector _keySelector;

    /// <summary>
    /// Creates a processor with the given key selector.
    /// </summary>
    public SigningJobProcessor(
        IArtifactScanner scanner,
        IKeyAccessProvider keyAccessProvider,
        ISigningTool signingTool,
        IVerificationTool verificationTool,
        IArtifactStorage storage,
        KeySelector keySelector)
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _keyAccessProvider = keyAccessProvider ?? throw new ArgumentNullException(nameof(keyAccessProvider));
        _signingTool = signingTool ?? throw new ArgumentNullException(nameof(signingTool));
        _verificationTool = verificationTool ?? throw new ArgumentNullException(nameof(verificationTool));
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
    }

    /// <summary>
    /// Process a signing job through the full pipeline. Returns the final status.
    /// The processing file path is obtained from the input artifact reference.
    /// </summary>
    public async Task<SigningJobStatus> ProcessAsync(
        SigningJob job,
        KeyAccessState keyAccessState,
        CancellationToken cancellationToken)
    {
        // Resolve the processing file path from the neutral input artifact reference
        string processingPath;
        try
        {
            processingPath = await _storage.PrepareForProcessingAsync(
                job.InputArtifactReference ?? job.FileName, cancellationToken);
        }
        catch (Exception ex)
        {
            job.RecordSignFailure($"Unable to resolve input artifact for processing: {ex.Message}");
            return job.Status;
        }

        try
        {
            // 1. Scan the artifact
            var scanResult = await _scanner.ScanAsync(processingPath, cancellationToken);

            // If scanner reports Infected, fail immediately
            if (scanResult.Status == ScannerStatus.Infected)
            {
                job.RecordSignFailure($"Artifact scan failed: {scanResult.Message}");
                return job.Status;
            }
            // Skipped or Clean are both acceptable — proceed

            // 2. Check key access
            var keyResult = await _keyAccessProvider.SelectKeyAsync(
                _keySelector, cancellationToken);

            if (!keyResult.Success)
            {
                // Soft-lock the key access state — no automatic retry
                keyAccessState.SoftLock(keyResult.Message ?? "Key access error");
                job.BlockByTokenState();
                return job.Status;
            }

            // 3. Sign
            var signResult = await _signingTool.SignAsync(processingPath, job.ArtifactType, cancellationToken);
            if (!signResult.Success)
            {
                job.RecordSignFailure(signResult.Message ?? "Signing failed");
                // Clean up failed artifacts
                await CleanupFailedArtifacts(job, cancellationToken);
                return job.Status;
            }
            job.RecordSignSuccess();

            // 4. Timestamp (mandatory — no skip flag)
            var timestampResult = await _signingTool.TimestampAsync(processingPath, cancellationToken);
            if (!timestampResult.Success)
            {
                job.RecordTimestampFailure(timestampResult.Message ?? "Timestamping failed");
                await CleanupFailedArtifacts(job, cancellationToken);
                return job.Status;
            }
            job.RecordTimestampSuccess();

            // 5. Verify
            var verifyResult = await _verificationTool.VerifyAsync(processingPath, cancellationToken);
            if (!verifyResult.IsSigned)
            {
                job.RecordVerifyFailure(verifyResult.Message ?? "Verification failed");
                await CleanupFailedArtifacts(job, cancellationToken);
                return job.Status;
            }
            job.RecordVerifySuccess();

            // 6. Store the signed output
            var artifactReference = await _storage.StoreAsync(processingPath, "output", cancellationToken);

            // 7. Mark ready for download
            job.MarkReadyForDownload(artifactReference);

            // 8. Delete input file after successful completion
            await _storage.DeleteInputAsync(processingPath, cancellationToken);

            return job.Status;
        }
        catch (Exception ex)
        {
            // Unexpected error — fail the job
            job.RecordSignFailure($"Unexpected processing error: {ex.Message}");
            await CleanupFailedArtifacts(job, cancellationToken);
            return job.Status;
        }
    }

    private async Task CleanupFailedArtifacts(SigningJob job, CancellationToken cancellationToken)
    {
        try
        {
            // Clean up any partial outputs stored for this job
            if (job.OutputArtifactReference != null)
            {
                await _storage.DeleteAsync(job.OutputArtifactReference, cancellationToken);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
