namespace SealForge.Application.Interfaces;

/// <summary>
/// Status report from the TLS certificate metadata service,
/// indicating whether metadata has been cached, whether the
/// fingerprint has changed, and whether signing should be blocked.
/// </summary>
public class TlsCertificateMetadataStatus
{
    /// <summary>Cached TLS metadata, if available.</summary>
    public TlsCertificateMetadata? CachedMetadata { get; init; }

    /// <summary>Whether metadata has been observed and cached from a trusted request.</summary>
    public bool HasMetadata => CachedMetadata is not null;

    /// <summary>Whether the current certificate fingerprint differs from the cached one.</summary>
    public bool FingerprintChanged { get; init; }

    /// <summary>
    /// If <see cref="FingerprintChanged"/> is true, contains the blocker message
    /// advising the admin to restart the Web application.
    /// </summary>
    public string? BlockerMessage { get; init; }

    /// <summary>
    /// Whether the cached certificate is close to expiration
    /// (within 30 days of NotAfter).
    /// </summary>
    public bool ExpiryWarning { get; init; }
}
