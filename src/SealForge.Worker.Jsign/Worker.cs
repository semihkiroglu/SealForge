using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Processes one leased job at a time through <see cref="SigningJobProcessor"/>.
/// Reauthorizes the immutable permission target before obtaining that token's PIN failure state.
/// A key-access failure zeroizes the PIN and requires explicit administrator recovery; failed jobs are not retried.
/// </summary>
public class Worker : BackgroundService
{
    private readonly ILogger<Worker> _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly string _workerId;

    /// <summary>
    /// Interval between queue polls when no job is available.
    /// </summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Duration for each job lease.
    /// </summary>
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    public Worker(ILogger<Worker> logger, IServiceProvider serviceProvider)
    {
        _logger = logger;
        _serviceProvider = serviceProvider;
        _workerId = $"worker-{Environment.MachineName}-{Guid.NewGuid():N}";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "SealForge Worker starting. WorkerId: {WorkerId}", _workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessNextJobAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled error in worker loop for {WorkerId}", _workerId);
                // Brief delay before restarting the loop (not job replay)
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }

        _logger.LogInformation(
            "SealForge Worker stopping. WorkerId: {WorkerId}", _workerId);
    }

    /// <summary>
    /// Process the next available job. If no job is available, wait and return.
    /// Single concurrency: acquires at most one job per call.
    /// No repeated failed-job processing on failure.
    /// </summary>
    private async Task ProcessNextJobAsync(CancellationToken stoppingToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var services = scope.ServiceProvider;

        var queueService = services.GetRequiredService<SigningJobQueueService>();
        var dbContext = services.GetRequiredService<SealForgeDbContext>();
        var processor = services.GetRequiredService<SigningJobProcessor>();
        var pinProvider = services.GetService<ISecretFileLeaseProvider>();

        // A previous worker may have been OOM-killed mid-pipeline. Recover
        // expired Processing jobs before leasing new work: finalize a verified
        // artifact or close it failed; never replay an in-place signing step.
        await services.GetRequiredService<StaleProcessingJobRecoveryService>()
            .RecoverAsync(stoppingToken);

        // A usable PIN resumes PIN-held jobs, never jobs awaiting a human decision.
        if (pinProvider is not null)
        {
            try
            {
                var pinStatus = await pinProvider.GetStatusAsync("token_pin", stoppingToken);
                if (pinStatus.Available)
                    await queueService.RequeueAwaitingPinJobsAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "PIN preflight failed; PIN-held jobs remain held.");
                // Discard any staged requeues before attempting to lease a job.
                dbContext.ChangeTracker.Clear();
            }
        }

        // 1. Try to acquire the next queued job (single lease per call)
        var job = await queueService.TryAcquireNextQueuedJobAsync(
            _workerId, LeaseDuration, stoppingToken);

        if (job == null)
        {
            // No work available — wait before polling again
            await Task.Delay(PollInterval, stoppingToken);
            return;
        }

        _logger.LogInformation(
            "Acquired job {JobId} ({FileName}) for processing. WorkerId: {WorkerId}",
            job.Id, job.FileName, _workerId);

        // Wrap job processing in a structured logging scope so every log
        // emitted during this job carries top-level jobId (+ correlationId)
        // in the JSON output, enabling jq 'select(.jobId==\"...\")' filtering.
        var scopeState = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["jobId"] = job.Id
        };
        if (!string.IsNullOrWhiteSpace(job.ClientCorrelationId))
            scopeState["correlationId"] = job.ClientCorrelationId;

        using var _ = _logger.BeginScope(scopeState);

        try
        {
            job.StartProcessing();
            var authorization = services.GetRequiredService<ISigningPermissionAuthorizationService>();
            var decision = await authorization.AuthorizeJobAsync(job, stoppingToken);
            if (!decision.IsAuthorized)
            {
                job.RecordSignFailure("The signing permission was revoked, changed or is unavailable.", errorCode: "SIGNING_PERMISSION_DENIED");
                await services.GetRequiredService<IAuditService>().RecordAuditAsync(new AuditRecord("SigningLifecycle",
                    AuditEventTypes.SigningFailed, AuditOutcomes.Denied, AuditActorTypes.Worker, JobId: job.Id,
                    Metadata: new Dictionary<string, object?> { ["assignmentId"] = job.SigningAssignmentId }), stoppingToken);
                await dbContext.SaveChangesAsync(stoppingToken);
                return;
            }
            var keyAccessState = await GetOrCreateTokenKeyAccessStateAsync(dbContext, decision.Target!.RegisteredTokenId, stoppingToken);
            await dbContext.SaveChangesAsync(stoppingToken);

            // 4. Run the signing pipeline
            var finalStatus = await processor.ProcessAsync(job, keyAccessState, stoppingToken);

            // 5. Save changes (job status update, key access state updates)
            await dbContext.SaveChangesAsync(stoppingToken);

            _logger.LogInformation(
                "Job {JobId} finished with status {Status}. WorkerId: {WorkerId}",
                job.Id, finalStatus, _workerId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Error processing job {JobId}. WorkerId: {WorkerId}",
                job.Id, _workerId);

            // Fail the job if processing threw unexpectedly
            try
            {
                job.StartProcessing(); // Safe to call again if not yet started
            }
            catch
            {
                // Ignore if already processing
            }

            try
            {
                job.RecordSignFailure($"Unexpected processing error: {ex.Message}");
                await dbContext.SaveChangesAsync(stoppingToken);
            }
            catch
            {
                // Best-effort failure recording
            }
        }
        finally
        {
            // 6. Release lease regardless of outcome
            await queueService.TryReleaseLeaseAsync(job.Id, _workerId, stoppingToken);
            _logger.LogInformation(
                "Released lease for job {JobId}. WorkerId: {WorkerId}",
                job.Id, _workerId);
        }
    }

    /// <summary>
    /// Get or create the enrolled token's PIN failure state.
    /// A PIN failure protects all certificates on that physical registration.
    /// </summary>
    private static async Task<KeyAccessState> GetOrCreateTokenKeyAccessStateAsync(
        SealForgeDbContext dbContext, Guid registeredTokenId, CancellationToken cancellationToken)
    {
        var tokenInstanceId = $"token:{registeredTokenId:N}";

        var state = await dbContext.KeyAccessStates
            .FirstOrDefaultAsync(s => s.KeyInstanceId == tokenInstanceId, cancellationToken);

        if (state != null)
            return state;

        var tokenLabel = await dbContext.RegisteredTokens
            .AsNoTracking()
            .Where(t => t.Id == registeredTokenId)
            .Select(t => t.Label)
            .FirstOrDefaultAsync(cancellationToken);

        var tokenDisplayName = string.IsNullOrWhiteSpace(tokenLabel)
            ? "Registered PKCS#11 Token"
            : tokenLabel;

        state = new KeyAccessState(tokenInstanceId, tokenDisplayName);
        dbContext.KeyAccessStates.Add(state);
        await dbContext.SaveChangesAsync(cancellationToken);

        return state;
    }
}
