namespace SealForge.Application.HealthChecks;

/// <summary>
/// Service that orchestrates all registered health checks and produces a combined report.
/// </summary>
public interface IHealthCheckService
{
    /// <summary>
    /// Run all registered health checks and return the combined report.
    /// </summary>
    Task<HealthCheckReport> CheckAllAsync(CancellationToken cancellationToken = default);
}
