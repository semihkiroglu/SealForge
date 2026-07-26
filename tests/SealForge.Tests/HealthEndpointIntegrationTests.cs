#pragma warning disable CS8618

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// Health Check Endpoint Integration Tests (WebApplicationFactory)
//
// Starts the full application with stubbed dependencies and
// exercises GET /health to verify:
//   - JSON response format
//   - All four component names appear in entries
//   - Status codes (200 Healthy/Degraded, 503 Unhealthy)
//   - Happy path, degraded, and unhealthy scenarios
// ══════════════════════════════════════════════════════════════

public class HealthEndpointIntegrationTests
{
    // ── Happy path ─────────────────────────────────────────────────

    [Fact]
    public async Task GetAllHealthy_Returns200AndHealthyStatus()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Healthy", json["status"]!.ToString());
        Assert.NotNull(json["totalDuration"]);
        Assert.NotNull(json["entries"]);
    }

    [Fact]
    public async Task GetAllHealthy_EntriesContainAllFourComponents()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        var entries = json["entries"]!.AsObject();

        Assert.Equal(4, entries.Count);

        // Verify all four component names per Program.cs AddHealthChecks
        Assert.True(entries.ContainsKey("postgres"));
        Assert.True(entries.ContainsKey("worker-liveness"));
        Assert.True(entries.ContainsKey("disk-space"));
        Assert.True(entries.ContainsKey("tls-certificate"));

        // Each entry has status/description/duration
        foreach (var (_, entry) in entries)
        {
            Assert.NotNull(entry!["status"]);
            Assert.NotNull(entry!["description"]);
            Assert.NotNull(entry!["duration"]);
        }
    }

    [Fact]
    public async Task GetAllHealthy_AllEntriesHaveHealthyStatus()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;
        var entries = json["entries"]!.AsObject();

        foreach (var (_, entry) in entries)
        {
            Assert.Equal("Healthy", entry!["status"]!.ToString());
        }
    }

    // ── Content type ───────────────────────────────────────────────

    [Fact]
    public async Task ResponseContentType_IsJson()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    // ── Degraded scenarios ─────────────────────────────────────────

    [Fact]
    public async Task SingleDegraded_Returns200AndDegradedOverall()
    {
        // postgres degraded, others healthy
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
        Assert.Equal("Degraded", json["entries"]!["postgres"]!["status"]!.ToString());
        Assert.Equal("Healthy", json["entries"]!["worker-liveness"]!["status"]!.ToString());
        Assert.Equal("Healthy", json["entries"]!["disk-space"]!["status"]!.ToString());
        Assert.Equal("Healthy", json["entries"]!["tls-certificate"]!["status"]!.ToString());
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
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", json["status"]!.ToString());
        Assert.Equal("Degraded", json["entries"]!["disk-space"]!["status"]!.ToString());
    }

    [Fact]
    public async Task TlsCertificateDegraded_Returns200AndDegradedOverall()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["tls-certificate"] = HealthStatus.Degraded,
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", json["status"]!.ToString());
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
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Degraded", json["status"]!.ToString());
    }

    // ── Unhealthy scenarios ────────────────────────────────────────

    [Fact]
    public async Task SingleUnhealthy_Returns503AndUnhealthyOverall()
    {
        // postgres unhealthy, others healthy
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
        Assert.Equal("Unhealthy", json["entries"]!["postgres"]!["status"]!.ToString());
        Assert.Equal("Healthy", json["entries"]!["worker-liveness"]!["status"]!.ToString());
    }

    [Fact]
    public async Task WorkerLivenessUnhealthy_Returns503()
    {
        using var factory = CreateFactory(componentStatuses: new Dictionary<string, HealthStatus>
        {
            ["worker-liveness"] = HealthStatus.Unhealthy,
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
            ["tls-certificate"] = HealthStatus.Unhealthy,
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
            ["worker-liveness"] = HealthStatus.Unhealthy,
            ["disk-space"] = HealthStatus.Unhealthy,
            ["tls-certificate"] = HealthStatus.Unhealthy,
        });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        Assert.Equal("Unhealthy", json["status"]!.ToString());
        foreach (var (_, entry) in json["entries"]!.AsObject())
        {
            Assert.Equal("Unhealthy", entry!["status"]!.ToString());
        }
    }

    // ── Mixed scenarios (degraded + unhealthy) ─────────────────────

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

    // ── Response structure validation ──────────────────────────────

    [Fact]
    public async Task ResponseHasTopLevelFieldsOnly()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        // Top-level: status, totalDuration, entries
        Assert.Equal(3, json.AsObject().Count);
        Assert.NotNull(json["status"]);
        Assert.NotNull(json["totalDuration"]);
        Assert.NotNull(json["entries"]);

        // Must NOT leak legacy fields
        Assert.Null(json["components"]);
        Assert.Null(json["timestamp"]);
        Assert.Null(json["data"]);
    }

    [Fact]
    public async Task TotalDuration_IsPositive()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        var totalDuration = json["totalDuration"]!.ToString();
        Assert.False(string.IsNullOrWhiteSpace(totalDuration));

        // Duration is a TimeSpan string, e.g. "00:00:00.0123456"
        Assert.True(TimeSpan.TryParse(totalDuration, out var ts));
        Assert.True(ts >= TimeSpan.Zero);
    }

    [Fact]
    public async Task EntryDescriptions_AreNotEmpty()
    {
        using var factory = CreateFactory(allHealthy: true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonNode.Parse(body)!;

        foreach (var (name, entry) in json["entries"]!.AsObject())
        {
            Assert.NotNull(entry!["description"]);
            var description = entry!["description"]!.ToString();
            Assert.False(string.IsNullOrWhiteSpace(description),
                $"Component '{name}' has empty description");
        }
    }

    // ── Factory helper ─────────────────────────────────────────────

    /// <summary>
    /// Creates a WebApplicationFactory with all real dependencies replaced by stubs.
    ///
    /// If <paramref name="allHealthy"/> is true, all four components return Healthy.
    /// Otherwise, <paramref name="componentStatuses"/> is a map of component name
    /// → desired status. Any component not in the map defaults to Healthy.
    /// </summary>
    private static WebApplicationFactory<Program> CreateFactory(
        bool allHealthy = false,
        Dictionary<string, HealthStatus>? componentStatuses = null)
    {
        componentStatuses ??= new Dictionary<string, HealthStatus>();

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureServices(services =>
                {
                    // ── Replace PostgreSQL with InMemory ───────────
                    services.RemoveAll<SealForgeDbContext>();
                    services.RemoveAll<DbContextOptions<SealForgeDbContext>>();
                    services.RemoveAll<DbContextOptions>();
                    services.AddDbContext<SealForgeDbContext>(options =>
                        options.UseInMemoryDatabase($"health-ep-{Guid.NewGuid():N}"));

                    // ── Ephemeral DataProtection (avoids /var/lib) ─
                    services.RemoveAll<IDataProtectionProvider>();
                    services.AddSingleton<IDataProtectionProvider>(
                        new EphemeralDataProtectionProvider());

                    // ── Stub TLS metadata service ─────────────────
                    services.RemoveAll<ITlsCertificateMetadataService>();
                    services.AddSingleton<ITlsCertificateMetadataService>(
                        new StubTlsMetadataService());

                    // ── Stub audit service ────────────────────────
                    services.RemoveAll<IAuditService>();
                    services.AddSingleton<IAuditService, StubAuditService>();

                    // ── Replace health checks with stubs ──────────
                    // Program.cs calls AddHealthChecks().AddNpgSql().AddCheck<T>()...  
                    // which registers both IHealthCheck services AND populates
                    // HealthCheckServiceOptions.Registrations. We must clear both
                    // and rebuild to avoid "Duplicate health checks" errors.

                    // 1) Remove all IHealthCheck service registrations
                    services.RemoveAll<IHealthCheck>();

                    // 2) Clear the HealthCheckServiceOptions registrations list
                    //    and re-populate with stubs so DefaultHealthCheckService
                    //    can resolve them by name.
                    services.PostConfigure<HealthCheckServiceOptions>(options =>
                    {
                        options.Registrations.Clear();
                        foreach (var name in new[] { "postgres", "worker-liveness", "disk-space", "tls-certificate" })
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
