using SealForge.Application.Interfaces;

namespace SealForge.Application.Services;

/// <summary>
/// Singleton service that caches TLS certificate metadata from the first
/// trusted request and compares later observations to detect fingerprint
/// changes. Does not access private key material, does not validate
/// CA/browser trust, and does not treat private/internal CA certificates
/// as Critical solely because they are not globally trusted.
/// </summary>
public class TlsCertificateMetadataService : ITlsCertificateMetadataService
{
    private readonly object _lock = new();
    private TlsCertificateMetadata? _cached;
    private bool _fingerprintChanged;
    private string? _blockerMessage;

    /// <summary>
    /// Exact blocker message shown when the TLS fingerprint changes
    /// after SealForge Web startup.
    /// </summary>
    public const string BlockerMessageText =
        "TLS certificate changed after SealForge Web startup. " +
        "Restart sealforge-web so the application can re-validate and cache " +
        "the active TLS certificate before signing resumes.";

    public void Observe(TlsCertificateMetadata metadata)
    {
        lock (_lock)
        {
            if (_cached is null)
            {
                // First observation — cache it
                _cached = metadata;
                _fingerprintChanged = false;
                _blockerMessage = null;
                return;
            }

            // Subsequent observation — compare fingerprints
            if (_fingerprintChanged)
            {
                // Already in blocker state; no further updates needed
                return;
            }

            var currentFingerprint = NormalizeFingerprint(_cached.FingerprintSha256);
            var observedFingerprint = NormalizeFingerprint(metadata.FingerprintSha256);

            if (!string.Equals(currentFingerprint, observedFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                _fingerprintChanged = true;
                _blockerMessage = BlockerMessageText;
            }
        }
    }

    public TlsCertificateMetadataStatus GetStatus()
    {
        lock (_lock)
        {
            var expiryWarning = false;
            if (_cached is not null && !string.IsNullOrEmpty(_cached.NotAfter))
            {
                if (DateTimeOffset.TryParse(_cached.NotAfter, out var notAfter))
                {
                    expiryWarning = notAfter <= DateTimeOffset.UtcNow.AddDays(30);
                }
            }

            return new TlsCertificateMetadataStatus
            {
                CachedMetadata = _cached,
                FingerprintChanged = _fingerprintChanged,
                BlockerMessage = _blockerMessage,
                ExpiryWarning = expiryWarning
            };
        }
    }

    /// <summary>
    /// Normalizes a fingerprint string for comparison: removes colons, dashes, spaces,
    /// and converts to uppercase invariant.
    /// </summary>
    private static string NormalizeFingerprint(string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(fingerprint))
            return string.Empty;

        return fingerprint
            .Replace(":", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal)
            .ToUpperInvariant();
    }
}
