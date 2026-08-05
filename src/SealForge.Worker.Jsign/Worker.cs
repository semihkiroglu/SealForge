using Microsoft.EntityFrameworkCore;
using SealForge.Application.Interfaces;
using SealForge.Application.Services;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Background worker that processes signing jobs.
/// 
/// Concurrency: 1 (single worker, processes at most one leased job at a time).
/// No repeated failed-job processing on failure or key-access error.
/// 
/// Processing flow per job:
///   1. Acquire next queued job via <see cref="SigningJobQueueService"/>.
///   2. Load or create a default <see cref="KeyAccessState"/>.
///   3. Invoke <see cref="SigningJobProcessor"/> to run the full pipeline.
///   4. Persist changes (job status, key access state).
///   5. Release the job's lease.
///   6. Wait for poll interval before next iteration.
/// 
/// No repeated failed-job processing: if a job fails, it stays in Failed state.
/// If key access errors occur, the key access state is soft-locked.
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

        // A PIN provisioned by the administrator resumes jobs held in
        // AwaitingAdminApproval. Keep them held while the PIN is unavailable.
        if (pinProvider is not null)
        {
            try
            {
                var pinStatus = await pinProvider.GetStatusAsync("token_pin", stoppingToken);
                if (pinStatus.Available)
                    await queueService.RequeueAwaitingAdminApprovalJobsAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "PIN preflight failed; awaiting-admin jobs remain held.");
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
            // 2. Load or create a default KeyAccessState
            var keyAccessState = await GetOrCreateDefaultKeyAccessStateAsync(dbContext, stoppingToken);

            // 3. Start processing (sets job status to Processing)
            job.StartProcessing();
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
    /// Get or create a default KeyAccessState for the worker.
    /// Uses a well-known key instance ID for single-worker operation.
    /// </summary>
    private static async Task<KeyAccessState> GetOrCreateDefaultKeyAccessStateAsync(
        SealForgeDbContext dbContext, CancellationToken cancellationToken)
    {
        const string defaultKeyInstanceId = "default-pkcs11-key";
        const string defaultDisplayName = "Default PKCS#11 Key (V1)";

        var state = await dbContext.KeyAccessStates
            .FirstOrDefaultAsync(s => s.KeyInstanceId == defaultKeyInstanceId, cancellationToken);

        if (state != null)
            return state;

        state = new KeyAccessState(defaultKeyInstanceId, defaultDisplayName);
        dbContext.KeyAccessStates.Add(state);
        await dbContext.SaveChangesAsync(cancellationToken);

        return state;
    }
}
