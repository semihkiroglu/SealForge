#pragma warning disable CS8618

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SealForge.Application.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// Health Check Endpoint Integration Tests
// ══════════════════════════════════════════════════════════════

public class HealthEndpointIntegrationTests
{
    [Fact]
    public async Task PublicHealthEndpoint_ReturnsHealthyStatus()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.NotNull(json["status"]);
        Assert.NotNull(json["timestamp"]);

        // MUST NOT leak component details
        Assert.Null(json["components"]);
        Assert.Null(json["totalDurationMs"]);
        Assert.Null(json["data"]);
    }

    [Fact]
    public async Task PublicHealthEndpoint_WhenUnhealthy_Returns503()
    {
        using var factory = CreateFactory(overallStatus: HealthCheckStatus.Unhealthy);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("unhealthy", json["status"]!.ToString());
        Assert.NotNull(json["timestamp"]);
        Assert.Null(json["components"]); // MUST NOT leak
    }

    [Fact]
    public async Task PublicHealthEndpoint_WhenDegraded_Returns200()
    {
        using var factory = CreateFactory(overallStatus: HealthCheckStatus.Degraded);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("degraded", json["status"]!.ToString());
    }

    [Fact]
    public async Task PublicHealthEndpoint_ResponseContentType_IsJson()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    // ── Factory helpers ───────────────────────────────────────────

    private static WebApplicationFactory<Program> CreateFactory(
        HealthCheckStatus overallStatus = HealthCheckStatus.Healthy)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // Remove PostgreSQL — use InMemory
                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();
                    services.AddDbContext<SealForgeDbContext>(options =>
                        options.UseInMemoryDatabase($"health-ep-{Guid.NewGuid():N}"));

                    // Remove real health checks, register stubs
                    services.RemoveAll<IHealthCheck>();
                    services.RemoveAll<IHealthCheckService>();

                    services.AddScoped<IHealthCheck>(_ =>
                        new StubHealthCheck("TestComponent", overallStatus, "Test check result"));

                    services.AddScoped<IHealthCheckService, HealthCheckService>();

                    // Stub TLS metadata (needed for DI in some components)
                    services.RemoveAll<ITlsCertificateMetadataService>();
                    services.AddSingleton<ITlsCertificateMetadataService>(new StubTlsMetadataService());

                    // Stub audit service (avoids DB write dependency)
                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, StubAuditService>();
                });
            });
    }

    // ── Stub implementations ──────────────────────────────────────

    private sealed class StubHealthCheck : IHealthCheck
    {
        private readonly HealthCheckStatus _status;
        private readonly string _description;

        public string Name { get; }

        public StubHealthCheck(string name, HealthCheckStatus status, string description)
        {
            Name = name;
            _status = status;
            _description = description;
        }

        public Task<HealthCheckEntry> CheckAsync(CancellationToken ct = default)
        {
            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = _status,
                DurationMs = 5,
                Description = _description,
                Data = new Dictionary<string, object?>
                {
                    ["sample"] = "data"
                }
            });
        }
    }

    private sealed class StubTlsMetadataService : ITlsCertificateMetadataService
    {
        public void Observe(TlsCertificateMetadata metadata) { }
        public TlsCertificateMetadataStatus GetStatus() => new() { };
    }

    private sealed class StubAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordAccessAsync(AccessRecord record, CancellationToken ct = default) => Task.CompletedTask;
    }
}
