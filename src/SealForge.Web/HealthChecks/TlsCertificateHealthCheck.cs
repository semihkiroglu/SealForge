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
                status.BlockerMessage ?? "TLS sertifika parmak izi değişti; Web uygulaması yeniden başlatılmalı.",
                data: data));
        }

        if (notAfter is { } expiredAt && expiredAt <= DateTimeOffset.UtcNow)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                "TLS sertifikasının süresi dolmuş.",
                data: data));
        }

        if (expiryWarning)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                "TLS sertifikasının süresi 30 gün içinde dolacak.",
                data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy(
            status.HasMetadata
                ? "TLS sertifikası sağlıklı."
                : "TLS sertifika metadata bilgisi henüz güvenilir proxy isteğiyle gözlemlenmedi.",
            data: data));
    }
}
