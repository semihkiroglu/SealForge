using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.HealthChecks;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services.HealthChecks;

/// <summary>
/// Checks worker liveness by verifying there are no stale (expired) leases
/// on queued jobs that would indicate a crashed or unresponsive worker.
/// </summary>
public class WorkerLivenessHealthCheck : IHealthCheck
{
    private readonly SealForgeDbContext _db;

    public string Name => "WorkerLiveness";

    public WorkerLivenessHealthCheck(SealForgeDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<HealthCheckEntry> CheckAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var now = DateTimeOffset.UtcNow;

            // Count jobs that are Processing with expired leases (stale)
            var staleLeaseCount = await _db.SigningJobs
                .CountAsync(j => j.Status == SigningJobStatus.Processing
                    && j.LeaseExpiresAt != null
                    && j.LeaseExpiresAt <= now,
                    cancellationToken);

            // Count total queued jobs (to measure backlog)
            var queuedCount = await _db.SigningJobs
                .CountAsync(j => j.Status == SigningJobStatus.Queued,
                    cancellationToken);

            // Count currently processing jobs (active workers)
            var processingCount = await _db.SigningJobs
                .CountAsync(j => j.Status == SigningJobStatus.Processing
                    && (j.LeaseExpiresAt == null || j.LeaseExpiresAt > now),
                    cancellationToken);

            sw.Stop();

            var data = new Dictionary<string, object?>
            {
                ["staleLeases"] = staleLeaseCount,
                ["queuedJobs"] = queuedCount,
                ["activeProcessing"] = processingCount
            };

            if (staleLeaseCount > 0)
            {
                return new HealthCheckEntry
                {
                    Name = Name,
                    Status = HealthCheckStatus.Degraded,
                    DurationMs = sw.ElapsedMilliseconds,
                    Description = $"Found {staleLeaseCount} job(s) with expired worker lease(s). Worker may be down or unresponsive.",
                    Data = data
                };
            }

            return new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Healthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = processingCount > 0
                    ? $"Workers active: {processingCount} job(s) processing, {queuedCount} queued."
                    : $"No active workers, {queuedCount} queued job(s).",
                Data = data
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Unhealthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = $"Worker liveness check failed: {ex.GetType().Name}",
                Data = new Dictionary<string, object?> { ["error"] = ex.Message }
            };
        }
    }
}
