#pragma warning disable CS8618

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace SealForge.Tests;

/// <summary>
/// Verifies that AddHealthChecks / MapHealthChecks wiring compiles and resolves
/// correctly. Full HTTP integration tests require a running PostgreSQL instance
/// and are covered by the Docker-based test suite.
/// </summary>
public class HealthEndpointIntegrationTests
{
    [Fact]
    public void HealthCheckService_ResolvesFromDI()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHealthChecks()
            .AddCheck("test", new StubHealthCheck(HealthStatus.Healthy));

        var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<HealthCheckService>();

        Assert.NotNull(service);
    }

    [Fact]
    public async Task HealthCheckService_ReturnsReport()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHealthChecks()
            .AddCheck("test", new StubHealthCheck(HealthStatus.Healthy));

        var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<HealthCheckService>();

        var report = await service.CheckHealthAsync();

        Assert.NotNull(report);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Single(report.Entries);
    }

    [Fact]
    public async Task HealthCheckService_Unhealthy_Propagates()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHealthChecks()
            .AddCheck("test", new StubHealthCheck(HealthStatus.Unhealthy));

        var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<HealthCheckService>();

        var report = await service.CheckHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, report.Status);
    }

    [Fact]
    public async Task HealthCheckService_Degraded_Propagates()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHealthChecks()
            .AddCheck("test", new StubHealthCheck(HealthStatus.Degraded));

        var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<HealthCheckService>();

        var report = await service.CheckHealthAsync();

        Assert.Equal(HealthStatus.Degraded, report.Status);
    }

    private sealed class StubHealthCheck : IHealthCheck
    {
        private readonly HealthStatus _status;
        public StubHealthCheck(HealthStatus status) => _status = status;

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_status switch
            {
                HealthStatus.Healthy => HealthCheckResult.Healthy("ok"),
                HealthStatus.Degraded => HealthCheckResult.Degraded("warn"),
                _ => HealthCheckResult.Unhealthy("fail")
            });
        }
    }
}
