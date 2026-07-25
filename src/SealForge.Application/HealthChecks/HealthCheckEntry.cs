using System.Text.Json.Serialization;

namespace SealForge.Application.HealthChecks;

/// <summary>
/// Result of a single health check component.
/// </summary>
public class HealthCheckEntry
{
    /// <summary>Component name (e.g. "PostgreSQL", "WorkerLiveness").</summary>
    public string Name { get; init; } = null!;

    /// <summary>Status of this component.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HealthCheckStatus Status { get; init; }

    /// <summary>Check duration in milliseconds.</summary>
    public long DurationMs { get; init; }

    /// <summary>Human-readable description of the check result.</summary>
    public string Description { get; init; } = null!;

    /// <summary>Optional structured data for debugging (never exposed in public endpoint).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, object?>? Data { get; init; }
}
