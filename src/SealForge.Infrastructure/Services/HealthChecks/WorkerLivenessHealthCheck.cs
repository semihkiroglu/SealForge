using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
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

    public WorkerLivenessHealthCheck(SealForgeDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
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

            var data = new Dictionary<string, object>
            {
                ["staleLeases"] = staleLeaseCount,
                ["queuedJobs"] = queuedCount,
                ["activeProcessing"] = processingCount
            };

            if (staleLeaseCount > 0)
            {
                return HealthCheckResult.Degraded(
                    $"Found {staleLeaseCount} job(s) with expired worker lease(s). Worker may be down or unresponsive.",
                    null,
                    data);
            }

            return HealthCheckResult.Healthy(
                processingCount > 0
                    ? $"Workers active: {processingCount} job(s) processing, {queuedCount} queued."
                    : $"No active workers, {queuedCount} queued job(s).",
                data);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return HealthCheckResult.Unhealthy(
                $"Worker liveness check failed: {ex.GetType().Name}",
                ex,
                new Dictionary<string, object> { ["error"] = ex.Message });
        }
    }
}
