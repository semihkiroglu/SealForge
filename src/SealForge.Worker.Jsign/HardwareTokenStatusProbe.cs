using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using SealForge.Application.Dtos;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Reads non-secret PKCS#11 token metadata for the worker status endpoint.
/// The probe never logs or returns the PIN value.
/// </summary>
public sealed class HardwareTokenStatusProbe
{
    private readonly JsignOptions _options;
    private readonly AuthenticodeVerificationOptions _verificationOptions;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServiceScopeFactory _scopeFactory;

    public HardwareTokenStatusProbe(
        JsignOptions options,
        AuthenticodeVerificationOptions verificationOptions,
        IHttpClientFactory httpClientFactory,
        IServiceScopeFactory scopeFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _verificationOptions = verificationOptions ?? throw new ArgumentNullException(nameof(verificationOptions));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
    }

    public async Task<HardwareTokenStatusResponse> GetStatusAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var moduleConfigured = !string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath);
        var configuredThumbprint = NormalizeThumbprint(_options.CertificateThumbprint);
        var pinStatus = InspectPinSecretFile(_options.PinSecretFilePath);
        var pinConfigured = pinStatus.Configured && pinStatus.Exists && pinStatus.Readable;

        // Tools readiness (independent of token)
        var toolsReady = CheckToolsReady();
        var tools = new ToolsStatus(
            JsignAvailable: CheckJsignAvailable(),
            VerificationAvailable: CheckVerificationAvailable());

        // TSA reachability (cheap probe)
        var timestampUrl = _options.TimestampUrl;
        var timestampReachable = !string.IsNullOrWhiteSpace(timestampUrl) &&
            await ProbeTimestampAuthorityAsync(timestampUrl!, cancellationToken);

        // Locked instances (from DB)
        var lockedInstances = await GetLockedInstancesAsync(cancellationToken);

        if (!moduleConfigured)
        {
            return CreateStatus(
                moduleConfigured: false,
                moduleAvailable: false,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate: null,
                lockedInstances,
                message: "PKCS#11 module path is not configured.");
        }

        if (!TryOpenReadableFile(_options.Pkcs11ModulePath!, out _))
        {
            return CreateStatus(
                moduleConfigured: true,
                moduleAvailable: false,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate: null,
                lockedInstances,
                message: "PKCS#11 module is not available.");
        }

        try
        {
            Pkcs11NativeLibraryResolver.EnsureRegistered();
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories,
                _options.Pkcs11ModulePath,
                AppType.SingleThreaded);

            var slot = library.GetSlotList(SlotsType.WithTokenPresent).FirstOrDefault();
            if (slot is null)
            {
                return CreateStatus(
                    moduleConfigured: true,
                    moduleAvailable: true,
                    tokenDetected: false,
                    configuredThumbprint,
                    pinStatus,
                    pinConfigured,
                    toolsReady,
                    tools,
                    timestampReachable,
                    timestampUrl,
                    signingCertificate: null,
                    lockedInstances,
                    message: "No token is present in the configured PKCS#11 module.");
            }

            var tokenInfo = slot.GetTokenInfo();
            List<string> certificateThumbprints;
            SigningCertificateStatus? signingCertificate = null;
            try
            {
                (certificateThumbprints, signingCertificate) = ReadCertificateMetadata(
                    slot, factories, configuredThumbprint, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // Token metadata remains useful when a module hides certificate values.
                certificateThumbprints = new List<string>();
            }
            var selectedCertificateThumbprint = SelectCertificateThumbprint(
                certificateThumbprints,
                configuredThumbprint);
            bool? matches = configuredThumbprint is null || certificateThumbprints.Count == 0
                ? null
                : certificateThumbprints.Any(
                    thumbprint => string.Equals(
                        NormalizeThumbprint(thumbprint),
                        configuredThumbprint,
                        StringComparison.OrdinalIgnoreCase));

            return CreateStatus(
                moduleConfigured: true,
                moduleAvailable: true,
                tokenDetected: true,
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate,
                lockedInstances,
                tokenLabel: NullIfEmpty(tokenInfo.Label),
                tokenSerialNumber: NullIfEmpty(tokenInfo.SerialNumber),
                certificateThumbprints,
                selectedCertificateThumbprint,
                matches,
                message: configuredThumbprint is null
                    ? "Token detected, but certificate thumbprint is not configured."
                    : "PKCS#11 token detected.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return CreateStatus(
                moduleConfigured: true,
                moduleAvailable: true,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate: null,
                lockedInstances,
                message: "PKCS#11 token status could not be queried.");
        }
    }

    private bool CheckToolsReady() =>
        CheckJsignAvailable() && CheckVerificationAvailable();

    private bool CheckJsignAvailable()
    {
        if (string.IsNullOrWhiteSpace(_options.ExecutablePath))
            return false;
        return File.Exists(_options.ExecutablePath);
    }

    private bool CheckVerificationAvailable()
    {
        var osslAvailable = !string.IsNullOrWhiteSpace(_verificationOptions.OsslsigncodeExecutablePath)
            && File.Exists(_verificationOptions.OsslsigncodeExecutablePath);
        var dotnetAvailable = !string.IsNullOrWhiteSpace(_verificationOptions.DotnetExecutablePath)
            && File.Exists(_verificationOptions.DotnetExecutablePath);
        return osslAvailable || dotnetAvailable;
    }

    private async Task<bool> ProbeTimestampAuthorityAsync(
        string url,
        CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpClientFactory.CreateClient("TimestampProbe");
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var response = await client.SendAsync(request, cts.Token);
            // Any response (even 4xx) means the endpoint is reachable
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<LockedInstanceEntry>> GetLockedInstancesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SealForgeDbContext>();
            var locked = await db.KeyAccessStates
                .AsNoTracking()
                .Where(k => k.IsLocked)
                .OrderBy(k => k.LockedAt)
                .Select(k => new LockedInstanceEntry(
                    k.KeyInstanceId,
                    k.DisplayName,
                    k.LockedAt))
                .ToListAsync(cancellationToken);
            return locked;
        }
        catch
        {
            return Array.Empty<LockedInstanceEntry>();
        }
    }

    private static HardwareTokenStatusResponse CreateStatus(
        bool moduleConfigured,
        bool moduleAvailable,
        bool tokenDetected,
        string? configuredThumbprint,
        PinSecretStatus pinStatus,
        bool pinConfigured,
        bool toolsReady,
        ToolsStatus tools,
        bool timestampReachable,
        string? timestampUrl,
        SigningCertificateStatus? signingCertificate,
        IReadOnlyList<LockedInstanceEntry> lockedInstances,
        string? tokenLabel = null,
        string? tokenSerialNumber = null,
        IReadOnlyList<string>? certificateThumbprints = null,
        string? selectedCertificateThumbprint = null,
        bool? matches = null,
        string? message = null)
    {
        var normalizedCertificates = certificateThumbprints ?? Array.Empty<string>();
        var configurationComplete = moduleConfigured && configuredThumbprint is not null;
        var status = !configurationComplete
            ? HardwareTokenStatus.NotConfigured
            : tokenDetected
                ? HardwareTokenStatus.Detected
                : HardwareTokenStatus.NotDetected;

        return new HardwareTokenStatusResponse(
            status,
            ModuleConfigured: moduleConfigured,
            ModuleAvailable: moduleAvailable,
            ConfigurationComplete: configurationComplete,
            TokenDetected: tokenDetected,
            TokenLabel: tokenLabel,
            TokenSerialNumber: tokenSerialNumber,
            TokenCertificateThumbprints: normalizedCertificates,
            TokenCertificateThumbprint: selectedCertificateThumbprint,
            ConfiguredCertificateThumbprint: configuredThumbprint,
            CertificateThumbprintMatches: matches,
            PinSecretFileConfigured: pinStatus.Configured,
            PinSecretFileExists: pinStatus.Exists,
            PinSecretFileReadable: pinStatus.Readable,
            PinSecretFileOwnerOnly: pinStatus.OwnerOnly,
            PinSecretFileHasContent: pinStatus.HasContent,
            Message: message,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            PinConfigured: pinConfigured,
            ToolsReady: toolsReady,
            Tools: tools,
            TimestampReachable: timestampReachable,
            TimestampUrl: timestampUrl,
            SigningCertificate: signingCertificate,
            LockedInstances: lockedInstances);
    }

    private static (List<string> Thumbprints, SigningCertificateStatus? CertStatus) ReadCertificateMetadata(
        ISlot slot,
        Pkcs11InteropFactories factories,
        string? configuredThumbprint,
        CancellationToken cancellationToken)
    {
        using var session = slot.OpenSession(SessionType.ReadOnly);
        var objects = FindCertificateObjects(session, factories);
        var thumbprints = new List<string>();
        SigningCertificateStatus? certStatus = null;

        foreach (var objectHandle in objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var attributes = session.GetAttributeValue(
                    objectHandle,
                    new List<CKA> { CKA.CKA_VALUE });
                var value = attributes.FirstOrDefault()?.GetValueAsByteArray();
                if (value is not { Length: > 0 })
                    continue;

                var thumbprint = Convert.ToHexString(SHA1.HashData(value));
                if (!thumbprints.Contains(thumbprint, StringComparer.OrdinalIgnoreCase))
                    thumbprints.Add(thumbprint);

                // Try to parse X.509 certificate for expiry (first match wins)
                if (certStatus is null)
                {
                    certStatus = ParseCertificateStatus(value, configuredThumbprint, thumbprint);
                }
            }
            catch (Pkcs11Exception)
            {
                // A token may expose a certificate object without readable value.
            }
            catch (CryptographicException)
            {
                // Keep the rest of the token status available if certificate parsing is unsupported.
            }
        }

        return (thumbprints, certStatus);
    }

    private static SigningCertificateStatus? ParseCertificateStatus(
        byte[] derBytes,
        string? configuredThumbprint,
        string actualThumbprint)
    {
        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(derBytes);
            var now = DateTimeOffset.UtcNow;
            var notAfter = cert.NotAfter.ToUniversalTime();
            var valid = now < notAfter;
            var daysRemaining = (int)(notAfter - now).TotalDays;
            var thumbprintMatch = configuredThumbprint is not null
                && string.Equals(
                    NormalizeThumbprint(actualThumbprint),
                    configuredThumbprint,
                    StringComparison.OrdinalIgnoreCase);

            return new SigningCertificateStatus(
                Valid: valid,
                NotAfter: notAfter.ToString("O"),
                DaysRemaining: daysRemaining,
                ThumbprintMatch: thumbprintMatch);
        }
        catch
        {
            return null;
        }
    }

    private static List<IObjectHandle> FindCertificateObjects(
        Net.Pkcs11Interop.HighLevelAPI.ISession session,
        Pkcs11InteropFactories factories)
    {
        var certificateClass = new List<IObjectAttribute>
        {
            factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_CERTIFICATE)
        };

        try
        {
            return session.FindAllObjects(new List<IObjectAttribute>
            {
                factories.ObjectAttributeFactory.Create(CKA.CKA_CLASS, CKO.CKO_CERTIFICATE),
                factories.ObjectAttributeFactory.Create(CKA.CKA_CERTIFICATE_TYPE, CKC.CKC_X_509)
            });
        }
        catch (Pkcs11Exception)
        {
            // Some older modules reject CKA_CERTIFICATE_TYPE in a search template.
            return session.FindAllObjects(certificateClass);
        }
    }

    private static string? SelectCertificateThumbprint(
        IReadOnlyList<string> certificateThumbprints,
        string? configuredThumbprint)
    {
        if (certificateThumbprints.Count == 0)
            return null;

        if (configuredThumbprint is not null)
        {
            var match = certificateThumbprints.FirstOrDefault(thumbprint =>
                string.Equals(
                    NormalizeThumbprint(thumbprint),
                    configuredThumbprint,
                    StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        return certificateThumbprints[0];
    }

    private static PinSecretStatus InspectPinSecretFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new PinSecretStatus(false, false, false, false, false);

        if (!File.Exists(path))
            return new PinSecretStatus(true, false, false, false, false);

        var ownerOnly = true;
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var mode = new FileInfo(path).UnixFileMode;
                ownerOnly = (mode & (UnixFileMode.GroupRead |
                    UnixFileMode.GroupWrite |
                    UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead |
                    UnixFileMode.OtherWrite |
                    UnixFileMode.OtherExecute)) == 0;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hasContent = stream.Length > 0;
            return new PinSecretStatus(true, true, true, ownerOnly, hasContent);
        }
        catch (Exception)
        {
            return new PinSecretStatus(true, true, false, ownerOnly, false);
        }
    }

    private static bool TryOpenReadableFile(string path, out FileStream? stream)
    {
        stream = null;
        if (!File.Exists(path))
            return false;

        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            stream.Dispose();
            stream = null;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? NormalizeThumbprint(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim()
            .ToUpperInvariant();
    }

    private static string? NullIfEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private sealed record PinSecretStatus(
        bool Configured,
        bool Exists,
        bool Readable,
        bool OwnerOnly,
        bool HasContent);
}
