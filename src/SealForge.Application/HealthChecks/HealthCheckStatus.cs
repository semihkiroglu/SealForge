namespace SealForge.Application.HealthChecks;

/// <summary>
/// Overall health status for the system or an individual health check component.
/// </summary>
public enum HealthCheckStatus
{
    /// <summary>All checks passed, system is operational.</summary>
    Healthy,

    /// <summary>One or more checks have warnings — system is operational but degraded.</summary>
    Degraded,

    /// <summary>One or more checks have failures — system may be unavailable.</summary>
    Unhealthy
}
