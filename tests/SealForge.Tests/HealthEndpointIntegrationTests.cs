using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

/// <summary>
/// Integration tests for GET /health endpoint. Uses WebApplicationFactory with
/// stubbed dependencies so the endpoint can be exercised without Docker/PostgreSQL.
/// The custom ResponseWriter returns JSON with {status, duration, components[]}
/// where each component has {name, status, duration, description, data}.
/// </summary>
public class HealthEndpointIntegrationTests
{
    [Fact]
    public async Task GetAllHealthy_Returns200AndHealthyStatus()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", json["status"]!.ToString());
        Assert.True(json["duration"]!.GetValue<double>() >= 0);
        Assert.NotNull(json["components"]);
    }

    [Fact]
    public async Task GetAllHealthy_ComponentsContainAllFour()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        var components = json["components"]!.AsArray();

        var names = components.Select(c => c!["name"]!.ToString()).ToHashSet();
        Assert.Equal(4, names.Count);
        Assert.Contains("postgres", names);
        Assert.Contains("worker", names);
        Assert.Contains("disk-space", names);
        Assert.Contains("tls_certificate", names);

        foreach (var component in components)
        {
            Assert.NotNull(component!["status"]);
            Assert.NotNull(component!["description"]);
            Assert.True(component!["duration"]!.GetValue<double>() >= 0);
        }
    }

    [Fact]
    public async Task GetAllHealthy_AllComponentsAreHealthy()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        foreach (var component in json["components"]!.AsArray())
        {
            Assert.Equal("Healthy", component!["status"]!.ToString());
        }
    }

    [Fact]
    public async Task ResponseContentType_IsJson()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task SingleDegraded_Returns200AndDegradedOverall()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Degraded", json["status"]!.ToString());
        var components = json["components"]!.AsArray();
        Assert.Equal("Degraded", components.Single(c => c!["name"]!.ToString() == "postgres")!["status"]!.ToString());
        Assert.Equal("Healthy", components.Single(c => c!["name"]!.ToString() == "worker")!["status"]!.ToString());
        Assert.Equal("Healthy", components.Single(c => c!["name"]!.ToString() == "disk-space")!["status"]!.ToString());
        Assert.Equal("Healthy", components.Single(c => c!["name"]!.ToString() == "tls_certificate")!["status"]!.ToString());
    }

    [Fact]
    public async Task DiskSpaceDegraded_Returns200AndDegradedOverall()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["disk-space"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Degraded", json["status"]!.ToString());
    }

    [Fact]
    public async Task TlsCertificateDegraded_Returns200AndDegradedOverall()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["tls_certificate"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["status"]!.ToString());
    }

    [Fact]
    public async Task MultipleDegraded_WorstWinsDegraded()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Degraded,
            ["disk-space"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["status"]!.ToString());
    }

    [Fact]
    public async Task SingleUnhealthy_Returns503AndUnhealthyOverall()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Unhealthy", json["status"]!.ToString());
        var components = json["components"]!.AsArray();
        Assert.Equal("Unhealthy", components.Single(c => c!["name"]!.ToString() == "postgres")!["status"]!.ToString());
        Assert.Equal("Healthy", components.Single(c => c!["name"]!.ToString() == "worker")!["status"]!.ToString());
    }

    [Fact]
    public async Task WorkerLivenessUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["worker"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task DiskSpaceUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["disk-space"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task TlsCertificateUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["tls_certificate"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task AllUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Unhealthy,
            ["worker"] = HealthStatus.Unhealthy,
            ["disk-space"] = HealthStatus.Unhealthy,
            ["tls_certificate"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Unhealthy", json["status"]!.ToString());
        foreach (var component in json["components"]!.AsArray())
        {
            Assert.Equal("Unhealthy", component!["status"]!.ToString());
        }
    }

    [Fact]
    public async Task MixedDegradedAndUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["postgres"] = HealthStatus.Degraded,
            ["disk-space"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("Unhealthy", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["status"]!.ToString());
    }

    [Fact]
    public async Task ResponseHasTopLevelFieldsOnly()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        // Top-level: status, duration, components
        Assert.NotNull(json["status"]);
        Assert.NotNull(json["duration"]);
        Assert.NotNull(json["components"]);

        // Must NOT leak legacy fields
        Assert.Null(json["entries"]);
        Assert.Null(json["totalDuration"]);
        Assert.Null(json["timestamp"]);
        Assert.Null(json["data"]);
    }

    [Fact]
    public async Task Duration_IsPositive()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        var duration = json["duration"]!.GetValue<double>();
        Assert.True(duration >= 0);
    }

    [Fact]
    public async Task ComponentData_IsPresent()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        foreach (var component in json["components"]!.AsArray())
        {
            Assert.NotNull(component!["description"]);
            var description = component!["description"]!.ToString();
            Assert.False(string.IsNullOrWhiteSpace(description),
                $"Component '{component["name"]}' has empty description");
            Assert.NotNull(component!["data"]);
        }
    }

    // ── Factory helper ─────────────────────────────────────────────

    private static WebApplicationFactory<Program> CreateFactory(
        bool allHealthy = false,
        Dictionary<string, HealthStatus>? componentStatuses = null)
    {
        componentStatuses ??= new Dictionary<string, HealthStatus>();

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("environment", "IntegrationTest");

                var tempDpPath = Path.Combine(Path.GetTempPath(), "sf-health-dp-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDpPath);
                builder.UseSetting("HealthChecks:DataProtectionKeysPath", tempDpPath);

                builder.ConfigureServices(services =>
                {
                    // ── Stub TLS metadata service ─────────────────
                    services.RemoveAll<ITlsCertificateMetadataService>();
                    services.AddSingleton<ITlsCertificateMetadataService>(
                        new StubTlsMetadataService());

                    // ── Stub audit service ────────────────────────
                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, StubAuditService>();

                    // ── Replace health checks with stubs ──────────
                    services.RemoveAll<IHealthCheck>();
                    services.PostConfigure<HealthCheckServiceOptions>(options =>
                    {
                        options.Registrations.Clear();
                        foreach (var name in new[] { "postgres", "worker", "disk-space", "tls_certificate" })
                        {
                            var status = allHealthy
                                ? HealthStatus.Healthy
                                : componentStatuses.GetValueOrDefault(name, HealthStatus.Healthy);
                            var description = allHealthy
                                ? $"{name} OK"
                                : $"Simulated {status} for {name}";

                            options.Registrations.Add(new HealthCheckRegistration(
                                name,
                                sp => new StubHealthCheck(name, status, description),
                                failureStatus: null,
                                tags: null));
                        }
                    });
                });
            });
    }

    // ── Stub implementations ──────────────────────────────────────

    private sealed class StubHealthCheck : IHealthCheck
    {
        private readonly HealthStatus _status;
        private readonly string _description;

        public StubHealthCheck(string name, HealthStatus status, string description)
        {
            _status = status;
            _description = description;
        }

        public Task<HealthCheckResult> CheckHealthAsync(
            HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new HealthCheckResult(
                _status,
                _description,
                data: new Dictionary<string, object>
                {
                    ["stub"] = true
                }));
        }
    }

    private sealed class StubTlsMetadataService : ITlsCertificateMetadataService
    {
        public void Observe(TlsCertificateMetadata metadata) { }
        public TlsCertificateMetadataStatus GetStatus() => new()
        {
            CachedMetadata = new TlsCertificateMetadata
            {
                Mode = "HTTPS",
                Subject = "CN=test",
                Issuer = "CN=CA",
                NotBefore = "2025-01-01T00:00:00Z",
                NotAfter = "2027-01-01T00:00:00Z",
                FingerprintSha256 = "AA:BB",
                SanMatchesPublicUrl = true,
                SelfSigned = false
            },
            FingerprintChanged = false,
            ExpiryWarning = false
        };
    }

    private sealed class StubAuditService : IAuditService
    {
        public Task RecordAuditAsync(AuditRecord record, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordAccessAsync(AccessRecord record, CancellationToken ct = default) => Task.CompletedTask;
    }
}
