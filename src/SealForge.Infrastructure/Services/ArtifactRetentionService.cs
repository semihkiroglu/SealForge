using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SealForge.Application.Interfaces;
using SealForge.Domain.Entities;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services;

/// <summary>
/// Background service that periodically enforces artifact retention policy.
/// Default behavior (debug retention disabled):
///   - Failed / Cancelled / BlockedByTokenState: output artifacts deleted immediately.
///   - Failed / Cancelled: input artifacts deleted after 24h TTL.
///   - Expired: output artifacts deleted.
///   - ReadyForDownload past ArtifactExpiresAt: marked Expired, artifacts deleted.
/// When debug retention is enabled (RuntimeConfiguration key "artifacts.debug_retention"
/// set to "true"), the sweep does nothing — artifacts are preserved.
/// 
/// IAuditService is resolved from a scope because this service is registered as singleton.
/// </summary>
public class ArtifactRetentionService : BackgroundService, IArtifactRetentionService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<ArtifactRetentionService> _logger;

    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan DefaultNeverDownloadedTtl = TimeSpan.FromHours(24);
    private static readonly TimeSpan DefaultPostDownloadTtl = TimeSpan.FromMinutes(60);
    private static readonly TimeSpan DefaultFailedInputTtl = TimeSpan.FromHours(24);

    public ArtifactRetentionService(
        IServiceProvider serviceProvider,
        ILogger<ArtifactRetentionService> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ArtifactRetentionService starting.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunRetentionSweepAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during retention sweep.");
                try
                {
                    using var scope = _serviceProvider.CreateScope();
                    var auditService = scope.ServiceProvider.GetRequiredService<IAuditService>();
                    await auditService.RecordAuditAsync(new AuditRecord(
                        "ArtifactRetention",
                        AuditEventTypes.RetentionSweepFailed,
                        AuditOutcomes.Failure,
                        "System",
                        Metadata: new Dictionary<string, object?>
                        {
                            ["ErrorMessage"] = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message
                        }),
                        CancellationToken.None);
                }
                catch
                {
                    // Audit failure must not block the sweep loop
                }
            }

            await Task.Delay(SweepInterval, stoppingToken);
        }

        _logger.LogInformation("ArtifactRetentionService stopping.");
    }

    /// <inheritdoc />
    public async Task RunRetentionSweepAsync(CancellationToken cancellationToken = default)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IArtifactStorage>();
        var auditService = scope.ServiceProvider.GetRequiredService<IAuditService>();

        // Check debug retention flag
        if (await IsDebugRetentionEnabledAsync(dbContext, cancellationToken))
        {
            _logger.LogDebug("Debug retention enabled — retention sweep skipped.");
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var deletedCount = 0;
        var expiredCount = 0;
        var staleCount = 0;
        var inputCleanedCount = 0;

        await auditService.RecordAuditAsync(new AuditRecord(
            "ArtifactRetention",
            AuditEventTypes.RetentionSweepStarted,
            AuditOutcomes.Started,
            "System"),
            cancellationToken);

        // 1. Failed / Cancelled / BlockedByTokenState — delete output artifacts
        var terminalStatuses = new[]
        {
            SigningJobStatus.Failed,
            SigningJobStatus.Cancelled,
            SigningJobStatus.BlockedByTokenState,
            SigningJobStatus.Expired
        };

        foreach (var status in terminalStatuses)
        {
            var jobs = await dbContext.SigningJobs
                .Where(j => j.Status == status && j.OutputArtifactReference != null)
                .ToListAsync(cancellationToken);

            foreach (var job in jobs)
            {
                await DeleteOutputAsync(storage, job, cancellationToken);
                deletedCount++;
            }
        }

        if (dbContext.ChangeTracker.HasChanges())
            await dbContext.SaveChangesAsync(cancellationToken);

        // 1b. Failed / Cancelled input cleanup — delete input artifacts after TTL
        await auditService.RecordAuditAsync(new AuditRecord(
            "ArtifactRetention",
            AuditEventTypes.InputCleanupStarted,
            AuditOutcomes.Started,
            "System"),
            cancellationToken);

        var failedInputStatuses = new[]
        {
            SigningJobStatus.Failed,
            SigningJobStatus.Cancelled
        };

        foreach (var status in failedInputStatuses)
        {
            var jobsWithInput = await dbContext.SigningJobs
                .Where(j => j.Status == status
                            && j.InputArtifactReference != null
                            && j.CompletedAt != null
                            && j.CompletedAt <= now.Add(-DefaultFailedInputTtl))
                .ToListAsync(cancellationToken);

            foreach (var job in jobsWithInput)
            {
                await DeleteInputAsync(storage, job, cancellationToken);
                inputCleanedCount++;
            }
        }

        if (dbContext.ChangeTracker.HasChanges())
            await dbContext.SaveChangesAsync(cancellationToken);

        await auditService.RecordAuditAsync(new AuditRecord(
            "ArtifactRetention",
            AuditEventTypes.InputCleanupCompleted,
            AuditOutcomes.Success,
            "System",
            Metadata: new Dictionary<string, object?>
            {
                ["InputCleanedCount"] = inputCleanedCount
            }),
            cancellationToken);

        // 2. ReadyForDownload jobs past their ArtifactExpiresAt
        var expiredDownloadableJobs = await dbContext.SigningJobs
            .Include(e => e.Events)
            .Where(j => j.Status == SigningJobStatus.ReadyForDownload
                        && j.ArtifactExpiresAt != null
                        && j.ArtifactExpiresAt <= now)
            .ToListAsync(cancellationToken);

        foreach (var job in expiredDownloadableJobs)
        {
            job.Expire();
            // Explicitly track the new JobEvent for EF InMemory compatibility
            dbContext.Add(job.Events.Last());
            await DeleteOutputAsync(storage, job, cancellationToken);
            expiredCount++;
        }

        if (dbContext.ChangeTracker.HasChanges())
            await dbContext.SaveChangesAsync(cancellationToken);

        // 3. ReadyForDownload jobs WITHOUT ArtifactExpiresAt that have exceeded
        //    the default absolute TTL (never-downloaded expiry)
        var staleDownloadableJobs = await dbContext.SigningJobs
            .Include(e => e.Events)
            .Where(j => j.Status == SigningJobStatus.ReadyForDownload
                        && j.ArtifactExpiresAt == null
                        && j.CompletedAt != null
                        && j.CompletedAt <= now.Add(-DefaultNeverDownloadedTtl))
            .ToListAsync(cancellationToken);

        foreach (var job in staleDownloadableJobs)
        {
            job.SetArtifactExpiry(now);
            job.Expire();
            dbContext.Add(job.Events.Last());
            await DeleteOutputAsync(storage, job, cancellationToken);
            staleCount++;
        }

        if (dbContext.ChangeTracker.HasChanges())
            await dbContext.SaveChangesAsync(cancellationToken);

        await auditService.RecordAuditAsync(new AuditRecord(
            "ArtifactRetention",
            AuditEventTypes.RetentionSweepCompleted,
            AuditOutcomes.Success,
            "System",
            Metadata: new Dictionary<string, object?>
            {
                ["DeletedCount"] = deletedCount,
                ["ExpiredCount"] = expiredCount,
                ["StaleNeverDownloadedCount"] = staleCount,
                ["InputCleanedCount"] = inputCleanedCount
            }),
            cancellationToken);
    }

    private static async Task DeleteOutputAsync(
        IArtifactStorage storage,
        SigningJob job,
        CancellationToken cancellationToken)
    {
        if (job.OutputArtifactReference == null)
            return;

        try
        {
            await storage.DeleteAsync(job.OutputArtifactReference, cancellationToken);
            job.ClearOutputArtifactReference();
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static async Task DeleteInputAsync(
        IArtifactStorage storage,
        SigningJob job,
        CancellationToken cancellationToken)
    {
        if (job.InputArtifactReference == null)
            return;

        try
        {
            await storage.DeleteAsync(job.InputArtifactReference, cancellationToken);
            job.ClearInputArtifactReference();
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static async Task<bool> IsDebugRetentionEnabledAsync(
        SealForgeDbContext dbContext,
        CancellationToken cancellationToken)
    {
        try
        {
            var cfg = await dbContext.RuntimeConfigurations
                .FirstOrDefaultAsync(
                    c => c.Key == "artifacts.debug_retention",
                    cancellationToken);

            return cfg is { Value: "true" };
        }
        catch
        {
            return false;
        }
    }
}
