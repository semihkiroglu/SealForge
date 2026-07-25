using System.Diagnostics;

namespace SealForge.Application.HealthChecks;

/// <summary>
/// Checks available disk space on the application's storage volume.
/// Degraded if less than 10% free, unhealthy if less than 2%.
/// </summary>
public class DiskSpaceHealthCheck : IHealthCheck
{
    private readonly string _path;

    public string Name => "DiskSpace";

    /// <summary>
    /// Creates a disk space health check for the specified root path.
    /// Defaults to the current directory.
    /// </summary>
    public DiskSpaceHealthCheck(string? path = null)
    {
        _path = path ?? Directory.GetCurrentDirectory();
    }

    public Task<HealthCheckEntry> CheckAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(_path) ?? _path);
            var totalGb = drive.TotalSize / (1024.0 * 1024 * 1024);
            var freeGb = drive.AvailableFreeSpace / (1024.0 * 1024 * 1024);
            var usedGb = totalGb - freeGb;
            var freePercent = drive.TotalSize > 0
                ? (drive.AvailableFreeSpace * 100.0) / drive.TotalSize
                : 100.0;

            sw.Stop();

            var data = new Dictionary<string, object?>
            {
                ["totalGb"] = Math.Round(totalGb, 2),
                ["freeGb"] = Math.Round(freeGb, 2),
                ["usedGb"] = Math.Round(usedGb, 2),
                ["freePercent"] = Math.Round(freePercent, 1),
                ["drive"] = drive.Name
            };

            HealthCheckStatus status;
            string description;

            if (freePercent < 2.0)
            {
                status = HealthCheckStatus.Unhealthy;
                description = $"Disk critically low: {freePercent:F1}% free ({freeGb:F1} GB / {totalGb:F1} GB). Immediate cleanup required.";
            }
            else if (freePercent < 10.0)
            {
                status = HealthCheckStatus.Degraded;
                description = $"Disk space low: {freePercent:F1}% free ({freeGb:F1} GB / {totalGb:F1} GB).";
            }
            else
            {
                status = HealthCheckStatus.Healthy;
                description = $"Disk space OK: {freePercent:F1}% free ({freeGb:F1} GB / {totalGb:F1} GB).";
            }

            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = status,
                DurationMs = sw.ElapsedMilliseconds,
                Description = description,
                Data = data
            });
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Unhealthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = $"Disk space check failed: {ex.GetType().Name}",
                Data = new Dictionary<string, object?> { ["error"] = ex.Message }
            });
        }
    }
}
