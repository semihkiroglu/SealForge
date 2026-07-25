using System.Diagnostics;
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

    public string Name => "TlsCertificate";

    public TlsCertificateHealthCheck(ITlsCertificateMetadataService tlsMetadata)
    {
        _tlsMetadata = tlsMetadata ?? throw new ArgumentNullException(nameof(tlsMetadata));
    }

    public Task<HealthCheckEntry> CheckAsync(CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var status = _tlsMetadata.GetStatus();
            sw.Stop();

            var data = new Dictionary<string, object?>();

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
                return Task.FromResult(new HealthCheckEntry
                {
                    Name = Name,
                    Status = HealthCheckStatus.Unhealthy,
                    DurationMs = sw.ElapsedMilliseconds,
                    Description = status.BlockerMessage ?? "TLS certificate fingerprint changed — restart required.",
                    Data = data
                });
            }

            if (status.HasMetadata && string.Equals(status.CachedMetadata!.Mode, "local-self-signed", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HealthCheckEntry
                {
                    Name = Name,
                    Status = HealthCheckStatus.Degraded,
                    DurationMs = sw.ElapsedMilliseconds,
                    Description = "TLS is running with a locally generated self-signed certificate. Not suitable for production.",
                    Data = data
                });
            }

            if (status.ExpiryWarning)
            {
                return Task.FromResult(new HealthCheckEntry
                {
                    Name = Name,
                    Status = HealthCheckStatus.Degraded,
                    DurationMs = sw.ElapsedMilliseconds,
                    Description = "TLS certificate will expire within 30 days. Renew soon to avoid service disruption.",
                    Data = data
                });
            }

            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Healthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = "TLS certificate is valid and not expiring soon.",
                Data = data
            });
        }
        catch (Exception ex)
        {
            sw.Stop();
            return Task.FromResult(new HealthCheckEntry
            {
                Name = Name,
                Status = HealthCheckStatus.Unhealthy,
                DurationMs = sw.ElapsedMilliseconds,
                Description = $"TLS certificate check failed: {ex.GetType().Name}",
                Data = new Dictionary<string, object?> { ["error"] = ex.Message }
            });
        }
    }
}
