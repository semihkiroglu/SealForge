using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

/// <summary>
/// SoftHSM tabanli ISigningTool implementasyonu — sadece test amaclidir.
/// Production'da KULLANILMAZ.
/// 
/// SoftHSM'in PKCS#11 kutuphanesi (libsofthsm2.so) uzerinden Jsign ile
/// gercek kod imzalama yapar. Mock/FakeSigningTool yerine gercek PKCS#11
/// cagrilari ile signing pipeline testlerini mumkun kilar.
/// 
/// Gereksinimler:
/// - SoftHSM2 kurulu (apt install softhsm2)
/// - Token baslatilmis (scripts/setup-softhsm.sh)
/// - SOFTHSM2_CONF environment variable set edilmis
/// - Jsign kurulu (test ortaminda)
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
    /// SoftHSM yapilandirmasi ile yeni bir signing tool olusturur.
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
    /// Varsayilan SoftHSM test yapilandirmasi ile olusturur.
    /// Environment variables'tan okur, yoksa default degerleri kullanir.
    /// </summary>
    public static SoftHsmSigningTool CreateDefault(string? jsignExecutablePath = null)
    {
        var modulePath = Environment.GetEnvironmentVariable("WORKER_PKCS11_MODULE_PATH")
            ?? "/usr/lib/softhsm/libsofthsm2.so";

        var thumbprint = Environment.GetEnvironmentVariable("WORKER_CERT_THUMBPRINT")
            ?? "85AADC6657F7BE59F4462174EF50AAB4A4AE3F54";

        var pin = Environment.GetEnvironmentVariable("WORKER_TOKEN_PIN")
            ?? "1234";

        var jsignPath = jsignExecutablePath
            ?? Environment.GetEnvironmentVariable("WORKER_JSIGN_PATH")
            ?? "/usr/local/bin/jsign";

        // PIN dosyasi olustur
        var pinFile = Path.Combine(Path.GetTempPath(), $"sealforge-softhsm-pin-{Guid.NewGuid():N}");
        File.WriteAllText(pinFile, pin);
#pragma warning disable CA1416 // SetUnixFileMode is Windows-unsupported, try-catch handles it
        try { File.SetUnixFileMode(pinFile, UnixFileMode.UserRead); } catch { /* Windows'ta ignore */ }
#pragma warning restore CA1416

        return new SoftHsmSigningTool(jsignPath, modulePath, thumbprint, pinFile);
    }

    /// <summary>
    /// SoftHSM ve Jsign'in test ortaminda kullanilabilir olup olmadigini kontrol eder.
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
    /// Jsign'in kurulu olup olmadigini kontrol eder.
    /// </summary>
    public static bool IsJsignAvailable(string? jsignPath = null)
    {
        var path = jsignPath ?? "/usr/local/bin/jsign";
        return File.Exists(path);
    }

    /// <summary>
    /// Dosyayi imzalar. Jsign'i SoftHSM PKCS#11 modulu ile cagirir.
    /// </summary>
    public async Task<SigningResult> SignAsync(
        string filePath, ArtifactType artifactType, CancellationToken cancellationToken = default)
    {
        return await _inner.SignAsync(filePath, artifactType, cancellationToken);
    }

    /// <summary>
    /// Zaman damgasi ekler. Jsign sign sirasinda timestamp'i ekler,
    /// bu metod sadece onceki SignAsync basariliysa basarili doner.
    /// </summary>
    public async Task<TimestampResult> TimestampAsync(
        string filePath, CancellationToken cancellationToken = default)
    {
        return await _inner.TimestampAsync(filePath, cancellationToken);
    }

    /// <summary>
    /// Kullanilan JsignOptions'i dondurur (test dogrulamasi icin).
    /// </summary>
    public JsignOptions GetOptions() => _options;
}
