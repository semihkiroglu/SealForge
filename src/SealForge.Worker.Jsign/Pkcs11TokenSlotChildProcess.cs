using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using SealForge.Application.Dtos;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Entry point for the hidden worker child mode. The parent starts one process
/// for each module so native PKCS#11 global state and crashes cannot affect the
/// worker process or another module scan.
/// </summary>
internal static class Pkcs11TokenSlotChildProcess
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public static int Run(string modulePath)
    {
        var response = Scan(modulePath);
        Console.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
        return 0;
    }

    public static int RunPcscReachability(string? socketPath = null)
        => PcscReachabilityChildProcess.Run(socketPath);

    private static Pkcs11ChildScanResponse Scan(string modulePath)
    {
        if (Directory.Exists(modulePath))
        {
            return Failed(
                Pkcs11ModuleFailureCode.InvalidBinary,
                "Configured PKCS#11 module path is a directory.");
        }

        if (!File.Exists(modulePath))
        {
            return Failed(
                Pkcs11ModuleFailureCode.FileNotFound,
                "Configured PKCS#11 module file was not found.");
        }

        try
        {
            Pkcs11NativeLibraryResolver.EnsureRegistered();
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories,
                modulePath,
                AppType.SingleThreaded);

            IReadOnlyList<ISlot> slots;
            try
            {
                slots = library.GetSlotList(SlotsType.WithTokenPresent);
            }
            catch (Exception)
            {
                return Failed(
                    Pkcs11ModuleFailureCode.SlotQueryFailed,
                    "PKCS#11 module slot information could not be queried.");
            }

            var tokens = new List<TokenSlotInfo>(slots.Count);
            foreach (var slot in slots)
            {
                tokens.Add(ReadSlot(slot, factories, modulePath));
            }

            return new Pkcs11ChildScanResponse(
                Loaded: true,
                FailureCode: null,
                Message: null,
                Tokens: tokens);
        }
        catch (Exception exception)
        {
            var failureCode = ClassifyLoadFailure(exception);
            return Failed(failureCode, GetFailureMessage(failureCode));
        }
    }

    private static TokenSlotInfo ReadSlot(
        ISlot slot,
        Pkcs11InteropFactories factories,
        string modulePath)
    {
        ITokenInfo tokenInfo;
        try
        {
            tokenInfo = slot.GetTokenInfo();
        }
        catch (Pkcs11Exception)
        {
            return new TokenSlotInfo(
                slot.SlotId,
                Label: null,
                Serial: null,
                Manufacturer: null,
                SourceLib: modulePath,
                CertificateThumbprint: null,
                CertificateLabel: null,
                Status: TokenSlotStatus.Error,
                ErrorCode: "TOKEN_INFO_UNAVAILABLE",
                Message: "PKCS#11 token information could not be queried.");
        }
        catch (Exception)
        {
            return new TokenSlotInfo(
                slot.SlotId,
                Label: null,
                Serial: null,
                Manufacturer: null,
                SourceLib: modulePath,
                CertificateThumbprint: null,
                CertificateLabel: null,
                Status: TokenSlotStatus.Error,
                ErrorCode: "TOKEN_INFO_UNAVAILABLE",
                Message: "PKCS#11 token information could not be queried.");
        }

        var label = NullIfEmpty(tokenInfo.Label);
        var serial = NullIfEmpty(tokenInfo.SerialNumber);
        var manufacturer = NullIfEmpty(tokenInfo.ManufacturerId);

        if (!tokenInfo.TokenFlags.TokenInitialized)
        {
            return new TokenSlotInfo(
                slot.SlotId,
                label,
                serial,
                manufacturer,
                modulePath,
                CertificateThumbprint: null,
                CertificateLabel: null,
                Status: TokenSlotStatus.Error,
                ErrorCode: "TOKEN_UNINITIALIZED",
                Message: "PKCS#11 token is not initialized.");
        }

        try
        {
            var certificates = ReadCertificates(slot, factories);
            var firstCertificate = certificates.FirstOrDefault();
            return new TokenSlotInfo(
                slot.SlotId,
                label,
                serial,
                manufacturer,
                modulePath,
                firstCertificate?.Thumbprint,
                firstCertificate?.Label,
                TokenSlotStatus.Operable,
                Certificates: certificates);
        }
        catch (Pkcs11Exception)
        {
            var pinRequired = tokenInfo.TokenFlags.LoginRequired;
            return new TokenSlotInfo(
                slot.SlotId,
                label,
                serial,
                manufacturer,
                modulePath,
                CertificateThumbprint: null,
                CertificateLabel: null,
                Status: pinRequired ? TokenSlotStatus.PinRequired : TokenSlotStatus.Error,
                ErrorCode: pinRequired ? "PIN_REQUIRED" : "CERTIFICATE_METADATA_UNAVAILABLE",
                Message: pinRequired
                    ? "PKCS#11 token requires PIN authentication for certificate metadata."
                    : "PKCS#11 certificate metadata could not be queried.");
        }
        catch (CryptographicException)
        {
            return new TokenSlotInfo(
                slot.SlotId,
                label,
                serial,
                manufacturer,
                modulePath,
                CertificateThumbprint: null,
                CertificateLabel: null,
                Status: TokenSlotStatus.Error,
                ErrorCode: "CERTIFICATE_METADATA_UNAVAILABLE",
                Message: "PKCS#11 certificate metadata could not be read.");
        }
    }

    private static IReadOnlyList<TokenCertificateInfo> ReadCertificates(
        ISlot slot,
        Pkcs11InteropFactories factories)
    {
        using var session = slot.OpenSession(SessionType.ReadOnly);
        var certificateHandles = FindCertificateObjects(session, factories);
        var certificates = new List<TokenCertificateInfo>();

        foreach (var certificateHandle in certificateHandles)
        {
            try
            {
                var attributes = session.GetAttributeValue(
                    certificateHandle,
                    new List<CKA> { CKA.CKA_LABEL, CKA.CKA_VALUE });
                if (attributes.Count < 2)
                    continue;

                var label = ReadLabel(attributes[0]);
                var value = attributes[1].GetValueAsByteArray();
                if (value is not { Length: > 0 })
                    continue;

                var thumbprint = Convert.ToHexString(SHA1.HashData(value));
                if (certificates.Any(existing =>
                        string.Equals(existing.Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.Label, label, StringComparison.Ordinal)))
                {
                    continue;
                }

                certificates.Add(new TokenCertificateInfo(thumbprint, label));
            }
            catch (Pkcs11Exception)
            {
                // A native metadata failure is surfaced so the caller can
                // distinguish PIN-required tokens from empty certificate stores.
                throw;
            }
            catch (CryptographicException)
            {
                // Continue with other certificate objects when one value is malformed.
            }
        }

        return certificates;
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
            return session.FindAllObjects(certificateClass);
        }
    }

    private static string? ReadLabel(IObjectAttribute attribute)
    {
        var bytes = attribute.GetValueAsByteArray();
        if (bytes is not { Length: > 0 })
            return null;

        return Encoding.UTF8.GetString(bytes).TrimEnd('\0', ' ');
    }

    private static Pkcs11ChildScanResponse Failed(
        Pkcs11ModuleFailureCode failureCode,
        string message)
        => new(
            Loaded: false,
            FailureCode: failureCode,
            Message: message,
            Tokens: Array.Empty<TokenSlotInfo>());

    private static Pkcs11ModuleFailureCode ClassifyLoadFailure(Exception exception)
    {
        if (exception is EntryPointNotFoundException ||
            ExceptionChainContains(exception, "C_GetFunctionList"))
        {
            return Pkcs11ModuleFailureCode.MissingPkcs11EntryPoint;
        }

        if (exception is BadImageFormatException ||
            ExceptionChainContains(exception, "invalid ELF") ||
            ExceptionChainContains(exception, "invalid native library"))
        {
            return Pkcs11ModuleFailureCode.InvalidBinary;
        }

        if (ExceptionChainContains(exception, "wrong ELF class") ||
            ExceptionChainContains(exception, "ELFCLASS"))
        {
            return Pkcs11ModuleFailureCode.ArchitectureMismatch;
        }

        if (exception is UnauthorizedAccessException ||
            ExceptionChainContains(exception, "permission denied"))
        {
            return Pkcs11ModuleFailureCode.PermissionDenied;
        }

        if (exception is DllNotFoundException ||
            ExceptionChainContains(exception, "cannot open shared object file") ||
            ExceptionChainContains(exception, "no such file or directory"))
        {
            return Pkcs11ModuleFailureCode.DependencyMissing;
        }

        if (exception is Pkcs11Exception)
            return Pkcs11ModuleFailureCode.InitializationFailed;

        return Pkcs11ModuleFailureCode.UnknownLoadFailure;
    }

    private static bool ExceptionChainContains(Exception exception, string value)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains(value, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string GetFailureMessage(Pkcs11ModuleFailureCode failureCode)
        => failureCode switch
        {
            Pkcs11ModuleFailureCode.FileNotFound
                => "Configured PKCS#11 module file was not found.",
            Pkcs11ModuleFailureCode.InvalidBinary
                => "Configured PKCS#11 module is not a valid native library.",
            Pkcs11ModuleFailureCode.ArchitectureMismatch
                => "PKCS#11 module architecture does not match worker architecture.",
            Pkcs11ModuleFailureCode.PermissionDenied
                => "Permission to load the PKCS#11 module was denied.",
            Pkcs11ModuleFailureCode.DependencyMissing
                => "A required PKCS#11 module dependency is unavailable.",
            Pkcs11ModuleFailureCode.MissingPkcs11EntryPoint
                => "Configured PKCS#11 module does not expose the required PKCS#11 entry point.",
            Pkcs11ModuleFailureCode.InitializationFailed
                => "PKCS#11 module initialization failed.",
            Pkcs11ModuleFailureCode.SlotQueryFailed
                => "PKCS#11 module slot information could not be queried.",
            _ => "PKCS#11 module could not be loaded."
        };

    private static string? NullIfEmpty(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
