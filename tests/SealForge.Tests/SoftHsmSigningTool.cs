using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

/// <summary>
/// SoftHSM-based ISigningTool implementation — for testing purposes only.
/// NOT for production use.
/// 
/// Performs real code signing via Jsign using SoftHSM's PKCS#11 library
/// (libsofthsm2.so). Enables signing pipeline tests with real PKCS#11
/// calls instead of Mock/FakeSigningTool.
/// 
/// Requirements:
/// - SoftHSM2 installed (apt install softhsm2)
/// - Token initialized (scripts/setup-softhsm.sh)
/// - SOFTHSM2_CONF environment variable set
/// - Jsign installed (in test environment)
/// </summary>
public class SoftHsmSigningTool : ISigningTool
{
    private readonly JsignSigningTool _inner;
    private readonly JsignOptions _options;

    /// <summary>
    /// V1 supported artifact types: .exe, .dll, .msi, .nupkg.
    /// </summary>
    public ArtifactType SupportedArtifacts => _inner.SupportedArtifacts;

    /// <summary>
    /// Creates a new signing tool with SoftHSM configuration.
    /// </summary>
    public SoftHsmSigningTool(
        string jsignExecutablePath,
        string pkcs11ModulePath,
        string certificateThumbprint,
        string pinSecretFilePath,
        string? timestampUrl = null)
    {
        _options = new JsignOptions
        {
            ExecutablePath = jsignExecutablePath,
            Pkcs11ModulePath = pkcs11ModulePath,
            CertificateThumbprint = certificateThumbprint,
            PinSecretFilePath = pinSecretFilePath,
            TimestampUrl = timestampUrl
        };
        _inner = new JsignSigningTool(_options, new JsignCommandBuilder());
    }

    /// <summary>
    /// Creates with default SoftHSM test configuration.
    /// Reads from environment variables, falls back to default values.
    /// </summary>
    public static SoftHsmSigningTool CreateDefault(string? jsignExecutablePath = null)
    {
        var modulePath = Environment.GetEnvironmentVariable("WORKER_PKCS11_MODULE_PATH")
            ?? "/usr/lib/softhsm/libsofthsm2.so";

        var thumbprint = Environment.GetEnvironmentVariable("WORKER_CERT_THUMBPRINT")
            ?? "85AADC6657F7BE59F4462174EF50AAB4A4AE3F54";

        var pin = Environment.GetEnvironmentVariable("WORKER_TOKEN_PIN")
            ?? "1234";

        // Jsign is bundled in the worker image at a pinned path
        // (deploy/docker/worker/Dockerfile); an explicit override is only
        // used by tests that exercise a local Jsign installation.
        var jsignPath = jsignExecutablePath ?? "/usr/local/bin/jsign";

        // Create PIN file
        var pinFile = Path.Combine(Path.GetTempPath(), $"sealforge-softhsm-pin-{Guid.NewGuid():N}");
        File.WriteAllText(pinFile, pin);
#pragma warning disable CA1416 // SetUnixFileMode is Windows-unsupported, but this is Linux-only test infra
        File.SetUnixFileMode(pinFile, UnixFileMode.UserRead);
#pragma warning restore CA1416

        return new SoftHsmSigningTool(jsignPath, modulePath, thumbprint, pinFile);
    }

    /// <summary>
    /// Checks whether SoftHSM and Jsign are usable in the test environment.
    /// </summary>
    public static bool IsAvailable()
    {
        var modulePaths = new[]
        {
            "/usr/lib/softhsm/libsofthsm2.so",
            "/usr/lib64/softhsm/libsofthsm2.so",
            "/usr/lib/x86_64-linux-gnu/softhsm/libsofthsm2.so",
            "/usr/lib/aarch64-linux-gnu/softhsm/libsofthsm2.so"
        };

        var moduleExists = modulePaths.Any(File.Exists);
        if (!moduleExists)
            return false;

        var conf = Environment.GetEnvironmentVariable("SOFTHSM2_CONF");
        if (string.IsNullOrEmpty(conf) || !File.Exists(conf))
            return false;

        return true;
    }

    /// <summary>
    /// Checks whether Jsign is installed.
    /// </summary>
    public static bool IsJsignAvailable(string? jsignPath = null)
    {
        var path = jsignPath ?? "/usr/local/bin/jsign";
        return File.Exists(path);
    }

    /// <summary>
    /// Signs the file. Invokes Jsign with the SoftHSM PKCS#11 module.
    /// </summary>
    public async Task<SigningResult> SignAsync(
        string filePath, ArtifactType artifactType, CancellationToken cancellationToken = default)
    {
        return await _inner.SignAsync(filePath, artifactType, cancellationToken);
    }

    /// <summary>
    /// Adds a timestamp. Jsign adds the timestamp during signing;
    /// this method only returns success if the previous SignAsync succeeded.
    /// </summary>
    public async Task<TimestampResult> TimestampAsync(
        string filePath, CancellationToken cancellationToken = default)
    {
        return await _inner.TimestampAsync(filePath, cancellationToken);
    }

    /// <summary>
    /// Returns the JsignOptions in use (for test verification).
    /// </summary>
    public JsignOptions GetOptions() => _options;
}
