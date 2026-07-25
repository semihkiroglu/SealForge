using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using SealForge.Application.HealthChecks;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Infrastructure.Services.HealthChecks;

/// <summary>
/// Checks PostgreSQL database connectivity by executing a simple query.
/// </summary>
public class PostgresHealthCheck : IHealthCheck
{
    private readonly SealForgeDbContext _db;

    public string Name => "PostgreSQL";

    public PostgresHealthCheck(SealForgeDbContext db)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
    }

    public async Task<HealthCheckEntry> CheckAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var canConnect = await _db.Database.CanConnectAsync(cancellationToken);
            sw.Stop();

            if (canConnect)
            {
                return new HealthCheckEntry
                {
                    Name = Name,
                    Status = HealthCheckStatus.Healthy,
                    DurationMs = sw.ElapsedMilliseconds,
                    Description = "PostgreSQL connection successful.",
                    Data = new Dictionary<string, object?>
                    {
                        ["provider"] = _db.Database.ProviderName ?? "Npgsql"
                    }
                };
            }

            return new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Unhealthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = "PostgreSQL connection failed — database unreachable."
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
                Description = $"PostgreSQL connection error: {ex.GetType().Name}",
                Data = new Dictionary<string, object?> { ["error"] = ex.Message }
            };
        }
    }
}
