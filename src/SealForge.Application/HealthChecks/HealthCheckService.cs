using System.Diagnostics;

namespace SealForge.Application.HealthChecks;

/// <summary>
/// Orchestrates all registered health checks, runs them concurrently,
/// and computes the overall system health status.
/// </summary>
public class HealthCheckService : IHealthCheckService
{
    private readonly IEnumerable<IHealthCheck> _healthChecks;

    public HealthCheckService(IEnumerable<IHealthCheck> healthChecks)
    {
        _healthChecks = healthChecks ?? throw new ArgumentNullException(nameof(healthChecks));
    }

    /// <summary>
    /// Run all registered health checks. Components are run in parallel.
    /// </summary>
    public async Task<HealthCheckReport> CheckAllAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var checks = _healthChecks.ToList();

        HealthCheckEntry[] entries;
        if (checks.Count == 0)
        {
            entries = Array.Empty<HealthCheckEntry>();
        }
        else
        {
            var tasks = checks.Select(async hc =>
            {
                try
                {
                    return await hc.CheckAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return new HealthCheckEntry
                    {
                        Name = hc.Name,
                        Status = HealthCheckStatus.Unhealthy,
                        DurationMs = 0,
                        Description = $"Health check threw an unhandled exception: {ex.GetType().Name}",
                        Data = new Dictionary<string, object?> { ["error"] = ex.Message }
                    };
                }
            });

            entries = await Task.WhenAll(tasks);
        }

        sw.Stop();

        var overallStatus = ComputeOverallStatus(entries);

        return new HealthCheckReport
        {
            Status = overallStatus,
            Timestamp = DateTimeOffset.UtcNow,
            TotalDurationMs = sw.ElapsedMilliseconds,
            Components = entries
        };
    }

    private static HealthCheckStatus ComputeOverallStatus(IReadOnlyList<HealthCheckEntry> entries)
    {
        if (entries.Count == 0)
            return HealthCheckStatus.Healthy;

        var hasUnhealthy = false;
        var hasDegraded = false;

        foreach (var entry in entries)
        {
            switch (entry.Status)
            {
                case HealthCheckStatus.Unhealthy:
                    hasUnhealthy = true;
                    break;
                case HealthCheckStatus.Degraded:
                    hasDegraded = true;
                    break;
            }
        }

        if (hasUnhealthy)
            return HealthCheckStatus.Unhealthy;
        if (hasDegraded)
            return HealthCheckStatus.Degraded;
        return HealthCheckStatus.Healthy;
    }
}
