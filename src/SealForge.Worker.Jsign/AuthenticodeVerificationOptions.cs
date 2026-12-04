namespace SealForge.Worker.Jsign;

/// <summary>
/// Configuration for fail-closed artifact signature verification.
///
/// The configured trust bundle is the CA material imported by the worker
/// entrypoint. It is used explicitly by osslsigncode for Authenticode signer
/// and timestamp-authority chain verification. NuGet verification uses the
/// operating-system trust store populated from the same mounted certificates.
/// </summary>
public sealed class AuthenticodeVerificationOptions
{
    /// <summary>
    /// Path to the osslsigncode executable used for EXE, DLL, and MSI verification.
    /// </summary>
    public string? OsslsigncodeExecutablePath { get; set; }

    /// <summary>
    /// Path to the dotnet CLI used for NuGet package signature verification.
    /// </summary>
    public string? DotnetExecutablePath { get; set; }

    /// <summary>
    /// PEM bundle of trusted certificate authorities. The worker entrypoint
    /// rebuilds this bundle after importing reviewed mounted certificates.
    /// </summary>
    public string? TrustedCertificateBundlePath { get; set; }

    /// <summary>
    /// Hard upper bound for one osslsigncode/dotnet verification process.
    /// </summary>
    public TimeSpan ProcessTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
