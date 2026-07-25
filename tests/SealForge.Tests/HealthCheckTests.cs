#pragma warning disable CS8618

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services.HealthChecks;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. HealthCheckService — orchestrator tests
// ══════════════════════════════════════════════════════════════

public class HealthCheckServiceTests
{
    [Fact]
    public async Task NoChecks_ReturnsHealthy()
    {
        var service = new HealthCheckService(Array.Empty<IHealthCheck>());
        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Healthy, report.Status);
        Assert.NotNull(report.Components);
        Assert.Empty(report.Components);
        Assert.True(report.TotalDurationMs >= 0);
    }

    [Fact]
    public async Task SingleHealthyCheck_ReturnsHealthy()
    {
        var check = new TestHealthCheck("test", HealthCheckStatus.Healthy, "OK");
        var service = new HealthCheckService(new[] { check });

        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Healthy, report.Status);
        Assert.Single(report.Components!);
        Assert.Equal(HealthCheckStatus.Healthy, report.Components![0].Status);
    }

    [Fact]
    public async Task SingleUnhealthyCheck_ReturnsUnhealthy()
    {
        var check = new TestHealthCheck("db", HealthCheckStatus.Unhealthy, "Down");
        var service = new HealthCheckService(new[] { check });

        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Unhealthy, report.Status);
    }

    [Fact]
    public async Task MixedChecks_WorstWins()
    {
        var checks = new IHealthCheck[]
        {
            new TestHealthCheck("a", HealthCheckStatus.Healthy, "ok"),
            new TestHealthCheck("b", HealthCheckStatus.Degraded, "warn"),
            new TestHealthCheck("c", HealthCheckStatus.Healthy, "ok"),
            new TestHealthCheck("d", HealthCheckStatus.Unhealthy, "down"),
        };
        var service = new HealthCheckService(checks);

        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Unhealthy, report.Status);
        Assert.Equal(4, report.Components!.Count);
    }

    [Fact]
    public async Task DegradedOnly_ReturnsDegraded()
    {
        var checks = new IHealthCheck[]
        {
            new TestHealthCheck("a", HealthCheckStatus.Healthy, "ok"),
            new TestHealthCheck("b", HealthCheckStatus.Degraded, "warn"),
        };
        var service = new HealthCheckService(checks);

        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Degraded, report.Status);
    }

    [Fact]
    public async Task ThrowingCheck_ReturnsUnhealthyWithError()
    {
        var throwingCheck = new ThrowingHealthCheck("fail");
        var healthyCheck = new TestHealthCheck("ok", HealthCheckStatus.Healthy, "ok");
        var service = new HealthCheckService(new IHealthCheck[] { throwingCheck, healthyCheck });

        var report = await service.CheckAllAsync();

        Assert.Equal(HealthCheckStatus.Unhealthy, report.Status);
        Assert.Equal(2, report.Components!.Count);

        var errorEntry = report.Components.First(e => e.Name == "fail");
        Assert.Equal(HealthCheckStatus.Unhealthy, errorEntry.Status);
        Assert.Contains("unhandled exception", errorEntry.Description, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(errorEntry.Data);
        Assert.True(errorEntry.Data.ContainsKey("error"));
    }

    [Fact]
    public async Task Report_HasTimestampAndDuration()
    {
        var service = new HealthCheckService(new[] { new TestHealthCheck("test", HealthCheckStatus.Healthy, "OK") });
        var report = await service.CheckAllAsync();

        Assert.NotEqual(default, report.Timestamp);
        Assert.True(report.TotalDurationMs >= 0);
    }

    [Fact]
    public void NullChecks_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new HealthCheckService(null!));
    }

    // ── Test helpers ──────────────────────────────────────────────

    private sealed class TestHealthCheck : IHealthCheck
    {
        private readonly HealthCheckStatus _status;
        private readonly string _description;

        public string Name { get; }

        public TestHealthCheck(string name, HealthCheckStatus status, string description)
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
                DurationMs = 1,
                Description = _description
            });
        }
    }

    private sealed class ThrowingHealthCheck : IHealthCheck
    {
        public string Name { get; }
        public ThrowingHealthCheck(string name) => Name = name;
        public Task<HealthCheckEntry> CheckAsync(CancellationToken ct = default)
            => throw new InvalidOperationException("Simulated failure");
    }
}

// ══════════════════════════════════════════════════════════════
// 2. DiskSpaceHealthCheck — unit tests (no DI needed)
// ══════════════════════════════════════════════════════════════

public class DiskSpaceHealthCheckTests
{
    [Fact]
    public async Task Check_ReturnsValidEntry()
    {
        var check = new DiskSpaceHealthCheck();
        var entry = await check.CheckAsync();

        Assert.Equal("DiskSpace", entry.Name);
        Assert.NotNull(entry.Description);
        Assert.True(entry.DurationMs >= 0);
        Assert.NotNull(entry.Data);
        Assert.True(entry.Data.ContainsKey("totalGb"));
        Assert.True(entry.Data.ContainsKey("freeGb"));
        Assert.True(entry.Data.ContainsKey("freePercent"));
    }
}

// ══════════════════════════════════════════════════════════════
// 3. TlsCertificateHealthCheck — unit tests (mocked service)
// ══════════════════════════════════════════════════════════════

public class TlsCertificateHealthCheckTests
{
    [Fact]
    public async Task NoMetadata_ReturnsHealthy()
    {
        var tlsService = new StubTlsService(hasMetadata: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal("TlsCertificate", entry.Name);
        Assert.Equal(HealthCheckStatus.Healthy, entry.Status);
        Assert.NotNull(entry.Data);
        Assert.False((bool)entry.Data!["hasMetadata"]!);
    }

    [Fact]
    public async Task ValidProductionCert_ReturnsHealthy()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "HTTPS",
            selfSigned: false,
            expiryWarning: false,
            fingerprintChanged: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal(HealthCheckStatus.Healthy, entry.Status);
    }

    [Fact]
    public async Task SelfSignedCert_ReturnsDegraded()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "local-self-signed",
            selfSigned: true,
            expiryWarning: false,
            fingerprintChanged: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal(HealthCheckStatus.Degraded, entry.Status);
    }

    [Fact]
    public async Task ExpiringCert_ReturnsDegraded()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "HTTPS",
            selfSigned: false,
            expiryWarning: true,
            fingerprintChanged: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal(HealthCheckStatus.Degraded, entry.Status);
    }

    [Fact]
    public async Task FingerprintChanged_ReturnsUnhealthy()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "HTTPS",
            selfSigned: false,
            expiryWarning: false,
            fingerprintChanged: true);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal(HealthCheckStatus.Unhealthy, entry.Status);
        Assert.NotNull(entry.Data);
        Assert.True((bool)entry.Data!["fingerprintChanged"]!);
    }

    [Fact]
    public async Task ReturnsEntryWithData()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "HTTPS",
            selfSigned: false,
            expiryWarning: false,
            fingerprintChanged: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var entry = await check.CheckAsync();

        Assert.Equal("TlsCertificate", entry.Name);
        Assert.True(entry.DurationMs >= 0);
        Assert.NotNull(entry.Data);
        Assert.Equal("HTTPS", entry.Data["mode"]);
    }

    [Fact]
    public void NullTlsService_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new TlsCertificateHealthCheck(null!));
    }

    // ── Stub ──────────────────────────────────────────────────────

    private sealed class StubTlsService : ITlsCertificateMetadataService
    {
        private readonly TlsCertificateMetadataStatus _status;

        public StubTlsService(
            bool hasMetadata,
            string mode = "HTTPS",
            bool selfSigned = false,
            bool expiryWarning = false,
            bool fingerprintChanged = false)
        {
            TlsCertificateMetadata? metadata = null;
            if (hasMetadata)
            {
                metadata = new TlsCertificateMetadata
                {
                    Mode = mode,
                    Subject = "CN=example.com",
                    Issuer = "CN=CA",
                    NotBefore = "2025-01-01T00:00:00Z",
                    NotAfter = "2027-01-01T00:00:00Z",
                    FingerprintSha256 = "AA:BB:CC",
                    SanMatchesPublicUrl = true,
                    SelfSigned = selfSigned
                };
            }

            _status = new TlsCertificateMetadataStatus
            {
                CachedMetadata = metadata,
                FingerprintChanged = fingerprintChanged,
                ExpiryWarning = expiryWarning,
                BlockerMessage = fingerprintChanged ? "TLS fingerprint changed — restart required." : null
            };
        }

        public void Observe(TlsCertificateMetadata metadata) { }
        public TlsCertificateMetadataStatus GetStatus() => _status;
    }
}

// ══════════════════════════════════════════════════════════════
// 4. DI Registration Tests — verify all health checks resolve
// ══════════════════════════════════════════════════════════════

public class HealthCheckDIRegistrationTests
{
    [Fact]
    public void AllHealthChecks_CanBeResolved()
    {
        var services = new ServiceCollection();

        // Use InMemory DB for the DB-dependent checks
        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"HealthCheckDI_{Guid.NewGuid():N}"));

        // Register TLS stub (no real TLS metadata needed in tests)
        services.AddSingleton<ITlsCertificateMetadataService>(new DiStubTlsService());

        // Register DiskSpace check (no DI deps)
        services.AddScoped<IHealthCheck, DiskSpaceHealthCheck>();
        services.AddScoped<IHealthCheck, TlsCertificateHealthCheck>();
        services.AddScoped<IHealthCheck, PostgresHealthCheck>();
        services.AddScoped<IHealthCheck, WorkerLivenessHealthCheck>();
        services.AddScoped<IHealthCheckService, HealthCheckService>();

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var healthChecks = scope.ServiceProvider.GetServices<IHealthCheck>().ToList();
        Assert.Equal(4, healthChecks.Count);

        var names = healthChecks.Select(h => h.Name).ToList();
        Assert.Contains("DiskSpace", names);
        Assert.Contains("TlsCertificate", names);
        Assert.Contains("PostgreSQL", names);
        Assert.Contains("WorkerLiveness", names);
    }

    [Fact]
    public async Task AllChecks_ExecuteWithoutThrowing()
    {
        var services = new ServiceCollection();
        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"HealthCheckExec_{Guid.NewGuid():N}"));

        services.AddSingleton<ITlsCertificateMetadataService>(new DiStubTlsService());

        services.AddScoped<IHealthCheck, DiskSpaceHealthCheck>();
        services.AddScoped<IHealthCheck, TlsCertificateHealthCheck>();
        services.AddScoped<IHealthCheck, PostgresHealthCheck>();
        services.AddScoped<IHealthCheck, WorkerLivenessHealthCheck>();
        services.AddScoped<IHealthCheckService, HealthCheckService>();

        var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IHealthCheckService>();

        var report = await service.CheckAllAsync();

        Assert.NotNull(report);
        Assert.NotNull(report.Components);
        Assert.Equal(4, report.Components!.Count);

        foreach (var entry in report.Components)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.False(string.IsNullOrWhiteSpace(entry.Description));
            Assert.True(entry.DurationMs >= 0);
        }
    }

    // ── DI stub ───────────────────────────────────────────────────

    private sealed class DiStubTlsService : ITlsCertificateMetadataService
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
}

// ══════════════════════════════════════════════════════════════
// 5. HealthCheckEntry model validation
// ══════════════════════════════════════════════════════════════

public class HealthCheckEntryModelTests
{
    [Fact]
    public void HealthCheckEntry_SerializesCorrectly()
    {
        var entry = new HealthCheckEntry
        {
            Name = "TestCheck",
            Status = HealthCheckStatus.Healthy,
            DurationMs = 42,
            Description = "All good",
            Data = new Dictionary<string, object?>
            {
                ["key"] = "value",
                ["number"] = 123
            }
        };

        var json = System.Text.Json.JsonSerializer.Serialize(entry);
        Assert.Contains("\"TestCheck\"", json);
        Assert.Contains("\"Healthy\"", json);
        Assert.Contains("\"All good\"", json);
    }

    [Fact]
    public void HealthCheckReport_SerializesCorrectly()
    {
        var report = new HealthCheckReport
        {
            Status = HealthCheckStatus.Degraded,
            Timestamp = new DateTimeOffset(2026, 7, 25, 12, 0, 0, TimeSpan.Zero),
            TotalDurationMs = 100,
            Components = new[]
            {
                new HealthCheckEntry
                {
                    Name = "DB",
                    Status = HealthCheckStatus.Healthy,
                    DurationMs = 10,
                    Description = "OK"
                }
            }
        };

        var json = System.Text.Json.JsonSerializer.Serialize(report);
        Assert.Contains("\"Degraded\"", json);
        Assert.Contains("\"DB\"", json);
    }
}
