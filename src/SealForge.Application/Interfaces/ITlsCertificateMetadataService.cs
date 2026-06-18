namespace SealForge.Application.Interfaces;

/// <summary>
/// Service for observing and caching TLS certificate metadata from trusted
/// reverse proxy headers, detecting fingerprint changes, and indicating
/// whether signing job submission should be blocked.
/// </summary>
public interface ITlsCertificateMetadataService
{
    /// <summary>
    /// Observe and cache TLS metadata from the first trusted request.
    /// Subsequent calls with the same fingerprint are harmless; calls with
    /// a different fingerprint set the fingerprint-changed blocker state.
    /// </summary>
    void Observe(TlsCertificateMetadata metadata);

    /// <summary>
    /// Returns the current TLS metadata status including cached metadata,
    /// fingerprint-change state, and blocker message if any.
    /// </summary>
    TlsCertificateMetadataStatus GetStatus();
}
