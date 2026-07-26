#pragma warning disable CS8618

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.HealthChecks;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Persistence;
using SealForge.Infrastructure.Services.HealthChecks;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. DiskSpaceHealthCheck — unit tests (no DI needed)
// ══════════════════════════════════════════════════════════════

public class DiskSpaceHealthCheckTests
{
    [Fact]
    public async Task Check_ReturnsHealthyWithData()
    {
        var check = new DiskSpaceHealthCheck();
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.NotNull(result.Description);
        Assert.NotNull(result.Data);
        Assert.True(result.Data.ContainsKey("totalGb"));
        Assert.True(result.Data.ContainsKey("freeGb"));
        Assert.True(result.Data.ContainsKey("freePercent"));
    }
}

// ══════════════════════════════════════════════════════════════
// 2. TlsCertificateHealthCheck — unit tests (mocked service)
// ══════════════════════════════════════════════════════════════

public class TlsCertificateHealthCheckTests
{
    [Fact]
    public async Task NoMetadata_ReturnsHealthy()
    {
        var tlsService = new StubTlsService(hasMetadata: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.NotNull(result.Data);
        Assert.False((bool)result.Data["hasMetadata"]!);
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
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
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
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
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
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Degraded, result.Status);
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
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.NotNull(result.Data);
        Assert.True((bool)result.Data["fingerprintChanged"]!);
    }

    [Fact]
    public async Task ReturnsResultWithData()
    {
        var tlsService = new StubTlsService(
            hasMetadata: true,
            mode: "HTTPS",
            selfSigned: false,
            expiryWarning: false,
            fingerprintChanged: false);
        var check = new TlsCertificateHealthCheck(tlsService);
        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.NotNull(result.Description);
        Assert.NotNull(result.Data);
        Assert.Equal("HTTPS", result.Data["mode"]);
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
// 3. DI Registration Tests — verify all health checks resolve via AddHealthChecks
// ══════════════════════════════════════════════════════════════

public class HealthCheckDIRegistrationTests
{
    [Fact]
    public void AddHealthChecks_ResolvesHealthCheckService()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"HealthCheckDI_{Guid.NewGuid():N}"));

        services.AddSingleton<ITlsCertificateMetadataService>(new DiStubTlsService());

        services.AddHealthChecks()
            .AddCheck<DiskSpaceHealthCheck>("disk-space")
            .AddCheck<TlsCertificateHealthCheck>("tls-certificate")
            .AddCheck<WorkerLivenessHealthCheck>("worker-liveness");

        var provider = services.BuildServiceProvider();

        var checkService = provider.GetRequiredService<HealthCheckService>();
        Assert.NotNull(checkService);
    }

    [Fact]
    public async Task AllChecks_ExecuteWithoutThrowing()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddDbContext<SealForgeDbContext>(options =>
            options.UseInMemoryDatabase($"HealthCheckExec_{Guid.NewGuid():N}"));

        services.AddSingleton<ITlsCertificateMetadataService>(new DiStubTlsService());

        services.AddHealthChecks()
            .AddCheck<DiskSpaceHealthCheck>("disk-space")
            .AddCheck<TlsCertificateHealthCheck>("tls-certificate")
            .AddCheck<WorkerLivenessHealthCheck>("worker-liveness");

        var provider = services.BuildServiceProvider();
        var checkService = provider.GetRequiredService<HealthCheckService>();

        var report = await checkService.CheckHealthAsync();

        Assert.NotNull(report);
        Assert.Equal(3, report.Entries.Count);

        foreach (var entry in report.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Key));
            Assert.False(string.IsNullOrWhiteSpace(entry.Value.Description));
        }

        Assert.Contains(report.Entries, e => e.Key == "disk-space");
        Assert.Contains(report.Entries, e => e.Key == "tls-certificate");
        Assert.Contains(report.Entries, e => e.Key == "worker-liveness");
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
