using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.Interfaces;

namespace SealForge.Web.HealthChecks;

/// <summary>Reports TLS certificate expiry and proxy fingerprint blocker state.</summary>
public sealed class TlsCertificateHealthCheck : IHealthCheck
{
    private readonly ITlsCertificateMetadataService _tlsMetadataService;

    public TlsCertificateHealthCheck(ITlsCertificateMetadataService tlsMetadataService)
    {
        _tlsMetadataService = tlsMetadataService;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var status = _tlsMetadataService.GetStatus();
        var metadata = status.CachedMetadata;
        DateTimeOffset? notAfter = null;
        if (metadata is not null && DateTimeOffset.TryParse(metadata.NotAfter, out var parsedNotAfter))
            notAfter = parsedNotAfter;

        var expiryWarning = status.ExpiryWarning ||
            (notAfter.HasValue && notAfter.Value <= DateTimeOffset.UtcNow.AddDays(30));
        var data = new Dictionary<string, object>
        {
            ["observed"] = status.HasMetadata,
            ["fingerprintChanged"] = status.FingerprintChanged,
            ["expiryWarning"] = expiryWarning,
            ["notAfter"] = metadata?.NotAfter ?? string.Empty,
            ["mode"] = metadata?.Mode ?? string.Empty
        };

        if (status.FingerprintChanged)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                status.BlockerMessage ?? "TLS certificate fingerprint changed; Web application must be restarted.",
                data: data));
        }

        if (notAfter is { } expiredAt && expiredAt <= DateTimeOffset.UtcNow)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                "TLS certificate has expired.",
                data: data));
        }

        if (expiryWarning)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                "TLS certificate will expire within 30 days.",
                data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy(
            status.HasMetadata
                ? "TLS certificate is healthy."
                : "TLS certificate metadata has not yet been observed via a trusted proxy request.",
            data: data));
    }
}
