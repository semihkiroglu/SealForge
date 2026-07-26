using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using SealForge.Application.Interfaces;

namespace SealForge.Application.HealthChecks;

/// <summary>
/// Checks TLS certificate health from the cached metadata service.
/// Reports unhealthy if fingerprint has changed (new signing blocked),
/// degraded if certificate is expiring soon or is self-signed.
/// </summary>
public class TlsCertificateHealthCheck : IHealthCheck
{
    private readonly ITlsCertificateMetadataService _tlsMetadata;

    public TlsCertificateHealthCheck(ITlsCertificateMetadataService tlsMetadata)
    {
        _tlsMetadata = tlsMetadata ?? throw new ArgumentNullException(nameof(tlsMetadata));
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var status = _tlsMetadata.GetStatus();
            sw.Stop();

            var data = new Dictionary<string, object>();

            if (status.HasMetadata)
            {
                var meta = status.CachedMetadata!;
                data["mode"] = meta.Mode;
                data["subject"] = meta.Subject;
                data["notAfter"] = meta.NotAfter;
                data["selfSigned"] = meta.SelfSigned;
                data["fingerprintChanged"] = status.FingerprintChanged;
            }
            else
            {
                data["hasMetadata"] = false;
            }

            if (status.FingerprintChanged)
            {
                return Task.FromResult(HealthCheckResult.Unhealthy(
                    status.BlockerMessage ?? "TLS certificate fingerprint changed — restart required.",
                    null,
                    data));
            }

            if (status.HasMetadata && string.Equals(status.CachedMetadata!.Mode, "local-self-signed", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(HealthCheckResult.Degraded(
                    "TLS is running with a locally generated self-signed certificate. Not suitable for production.",
                    null,
                    data));
            }

            if (status.ExpiryWarning)
            {
                return Task.FromResult(HealthCheckResult.Degraded(
                    "TLS certificate will expire within 30 days. Renew soon to avoid service disruption.",
                    null,
                    data));
            }

            return Task.FromResult(HealthCheckResult.Healthy(
                "TLS certificate is valid and not expiring soon.",
                data));
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Task.FromResult(HealthCheckResult.Unhealthy(
                $"TLS certificate check failed: {ex.GetType().Name}",
                ex,
                new Dictionary<string, object> { ["error"] = ex.Message }));
        }
    }
}
