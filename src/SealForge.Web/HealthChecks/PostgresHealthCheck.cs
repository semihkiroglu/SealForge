using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Web.HealthChecks;

/// <summary>
/// Verifies that the Web process can connect to PostgreSQL through the
/// configured Npgsql-backed EF Core context.
/// </summary>
public sealed class NpgsqlHealthCheck : IHealthCheck
{
    private readonly IServiceScopeFactory _scopeFactory;

    public NpgsqlHealthCheck(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var canConnect = await db.Database.CanConnectAsync(cancellationToken);

            if (!canConnect)
            {
                return HealthCheckResult.Unhealthy(
                    "PostgreSQL connection could not be established.",
                    data: new Dictionary<string, object>
                    {
                        ["provider"] = "Npgsql"
                    });
            }

            return HealthCheckResult.Healthy(
                "PostgreSQL connection is healthy.",
                data: new Dictionary<string, object>
                {
                    ["provider"] = "Npgsql"
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy(
                "PostgreSQL connection could not be checked.",
                exception: exception,
                data: new Dictionary<string, object>
                {
                    ["provider"] = "Npgsql",
                    ["errorType"] = exception.GetType().Name
                });
        }
    }
}
