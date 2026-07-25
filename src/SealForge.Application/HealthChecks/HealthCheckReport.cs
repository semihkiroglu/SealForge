using System.Text.Json.Serialization;

namespace SealForge.Application.HealthChecks;

/// <summary>
/// Full health check report containing overall status and individual component results.
/// </summary>
public class HealthCheckReport
{
    /// <summary>Overall system health status (worst of all component statuses).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HealthCheckStatus Status { get; init; }

    /// <summary>UTC timestamp of when this report was generated.</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Total time to run all checks in milliseconds.</summary>
    public long TotalDurationMs { get; init; }

    /// <summary>
    /// Individual component results. Only included in admin-facing responses.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<HealthCheckEntry>? Components { get; init; }
}
