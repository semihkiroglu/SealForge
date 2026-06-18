namespace SealForge.Application.Interfaces;

/// <summary>
/// Cached metadata about the TLS certificate presented by the reverse proxy
/// at application startup, captured from trusted forwarded headers.
/// Never contains private key material.
/// </summary>
public class TlsCertificateMetadata
{
    /// <summary>TLS mode string, e.g. "HTTPS" or "TLS".</summary>
    public string Mode { get; init; } = string.Empty;

    /// <summary>Certificate subject distinguished name.</summary>
    public string Subject { get; init; } = string.Empty;

    /// <summary>Certificate issuer distinguished name.</summary>
    public string Issuer { get; init; } = string.Empty;

    /// <summary>Certificate validity start date (ISO 8601).</summary>
    public string NotBefore { get; init; } = string.Empty;

    /// <summary>Certificate validity end date (ISO 8601).</summary>
    public string NotAfter { get; init; } = string.Empty;

    /// <summary>SHA-256 fingerprint of the certificate (hex, colon-separated).</summary>
    public string FingerprintSha256 { get; init; } = string.Empty;

    /// <summary>Whether the certificate SAN matches the configured public URL.</summary>
    public bool SanMatchesPublicUrl { get; init; }

    /// <summary>Whether the certificate is self-signed.</summary>
    public bool SelfSigned { get; init; }
}
