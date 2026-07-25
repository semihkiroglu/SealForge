namespace SealForge.Application.HealthChecks;

/// <summary>
/// A single health check component that evaluates a specific subsystem.
/// </summary>
public interface IHealthCheck
{
    /// <summary>
    /// Unique name identifying this health check (e.g. "PostgreSQL", "WorkerLiveness").
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Execute the health check and return the result.
    /// </summary>
    Task<HealthCheckEntry> CheckAsync(CancellationToken cancellationToken = default);
}
