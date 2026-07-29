using System.Security.Cryptography;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using SealForge.Application.Dtos;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Reads non-secret PKCS#11 token metadata for the worker status endpoint.
/// The probe never logs or returns the PIN value.
/// </summary>
public sealed class HardwareTokenStatusProbe
{
    private readonly JsignOptions _options;

    public HardwareTokenStatusProbe(JsignOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public Task<HardwareTokenStatusResponse> GetStatusAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var moduleConfigured = !string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath);
        var configuredThumbprint = NormalizeThumbprint(_options.CertificateThumbprint);
        var pinStatus = InspectPinSecretFile(_options.PinSecretFilePath);

        if (!moduleConfigured)
        {
            return Task.FromResult(CreateStatus(
                moduleConfigured: false,
                moduleAvailable: false,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                message: "PKCS#11 module path is not configured."));
        }

        if (!TryOpenReadableFile(_options.Pkcs11ModulePath!, out _))
        {
            return Task.FromResult(CreateStatus(
                moduleConfigured: true,
                moduleAvailable: false,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                message: "PKCS#11 module is not available."));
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
                return Task.FromResult(CreateStatus(
                    moduleConfigured: true,
                    moduleAvailable: true,
                    tokenDetected: false,
                    configuredThumbprint,
                    pinStatus,
                    message: "No token is present in the configured PKCS#11 module."));
            }

            var tokenInfo = slot.GetTokenInfo();
            List<string> certificateThumbprints;
            try
            {
                certificateThumbprints = ReadCertificateThumbprints(slot, factories, cancellationToken);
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

            return Task.FromResult(CreateStatus(
                moduleConfigured: true,
                moduleAvailable: true,
                tokenDetected: true,
                configuredThumbprint,
                pinStatus,
                tokenLabel: NullIfEmpty(tokenInfo.Label),
                tokenSerialNumber: NullIfEmpty(tokenInfo.SerialNumber),
                certificateThumbprints,
                selectedCertificateThumbprint,
                matches,
                message: configuredThumbprint is null
                    ? "Token detected, but certificate thumbprint is not configured."
                    : "PKCS#11 token detected."));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Task.FromResult(CreateStatus(
                moduleConfigured: true,
                moduleAvailable: true,
                tokenDetected: false,
                configuredThumbprint,
                pinStatus,
                message: "PKCS#11 token status could not be queried."));
        }
    }

    private static HardwareTokenStatusResponse CreateStatus(
        bool moduleConfigured,
        bool moduleAvailable,
        bool tokenDetected,
        string? configuredThumbprint,
        PinSecretStatus pinStatus,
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
            ? HardwareTokenStatusResponse.NotConfiguredStatus
            : tokenDetected
                ? HardwareTokenStatusResponse.DetectedStatus
                : HardwareTokenStatusResponse.NotDetectedStatus;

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
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private static List<string> ReadCertificateThumbprints(
        ISlot slot,
        Pkcs11InteropFactories factories,
        CancellationToken cancellationToken)
    {
        using var session = slot.OpenSession(SessionType.ReadOnly);
        var objects = FindCertificateObjects(session, factories);
        var thumbprints = new List<string>();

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

        return thumbprints;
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
