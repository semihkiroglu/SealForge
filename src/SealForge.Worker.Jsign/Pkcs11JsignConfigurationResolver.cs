using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Resolves the SunPKCS11 configuration and certificate label required by Jsign.
///
/// Jsign 7.x does not accept the raw PKCS#11 module path as a PKCS11 keystore.
/// It expects a SunPKCS11 configuration file, an inline configuration, or a
/// configured provider name. The worker uses a short-lived configuration file
/// by default because it is compatible with the Jsign 7.5 runtime shipped in
/// the worker image.
/// A configured certificate thumbprint is used only to find the token certificate;
/// Jsign receives the certificate's CKA_LABEL as its alias.
/// </summary>
internal static class Pkcs11JsignConfigurationResolver
{
    private const string ProviderName = "SealForge";

    public static string BuildInlineConfiguration(JsignOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Pkcs11ModulePath))
            throw new InvalidOperationException(
                "PKCS#11 module path is required to build the SunPKCS11 configuration.");

        var slot = ResolveSlot(options);

        var configuration = new StringBuilder()
            .Append("--name=")
            .Append(ProviderName)
            .Append("\\n")
            .Append("library=")
            .Append(options.Pkcs11ModulePath);

        if (!string.IsNullOrWhiteSpace(slot))
        {
            configuration
                .Append("\\n")
                .Append("slot=")
                .Append(slot.Trim());
        }

        return configuration.ToString();
    }

    /// <summary>
    /// Writes a SunPKCS11 configuration file for Jsign. Jsign 7.5 accepts
    /// this file through --keystore; the file is intentionally free of PIN
    /// and private-key material.
    /// </summary>
    public static string CreateTemporaryConfigurationFile(JsignOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Pkcs11ModulePath))
            throw new InvalidOperationException(
                "PKCS#11 module path is required to create the SunPKCS11 configuration file.");

        var path = Path.Combine(
            Path.GetTempPath(),
            $"sealforge-pkcs11-{Guid.NewGuid():N}.cfg");

        try
        {
            File.WriteAllText(
                path,
                BuildFileConfiguration(options),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return path;
        }
        catch
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Preserve the original configuration-file creation error.
            }

            throw;
        }
    }

    private static string BuildFileConfiguration(JsignOptions options)
    {
        var slot = ResolveSlot(options);
        var configuration = new StringBuilder()
            .Append("name = ")
            .Append(ProviderName)
            .AppendLine()
            .Append("library = ")
            .Append(options.Pkcs11ModulePath);

        if (!string.IsNullOrWhiteSpace(slot))
        {
            configuration
                .AppendLine()
                .Append("slot = ")
                .Append(slot.Trim());
        }

        return configuration.ToString();
    }

    private static string? ResolveSlot(JsignOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Pkcs11Slot))
            return TryFindFirstTokenSlot(options.Pkcs11ModulePath!);

        var configuredSlot = options.Pkcs11Slot.Trim();
        return TryParseSlotId(configuredSlot, out var slotId)
            ? slotId.ToString(CultureInfo.InvariantCulture)
            : configuredSlot;
    }

    public static string? ResolveCertificateLabel(JsignOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.CertificateLabel))
            return options.CertificateLabel.Trim();

        if (string.IsNullOrWhiteSpace(options.CertificateThumbprint))
            return null;

        if (string.IsNullOrWhiteSpace(options.Pkcs11ModulePath))
            throw new InvalidOperationException(
                "PKCS#11 module path is required to resolve the certificate label.");

        var configuredThumbprint = NormalizeThumbprint(options.CertificateThumbprint);
        try
        {
            Pkcs11NativeLibraryResolver.EnsureRegistered();
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories,
                options.Pkcs11ModulePath,
                AppType.SingleThreaded);

            foreach (var slot in GetCandidateSlots(library, options.Pkcs11Slot))
            {
                try
                {
                    using var session = slot.OpenSession(SessionType.ReadOnly);
                    foreach (var certificateHandle in FindCertificateObjects(session, factories))
                    {
                        try
                        {
                            var attributes = session.GetAttributeValue(
                                certificateHandle,
                                new List<CKA> { CKA.CKA_LABEL, CKA.CKA_VALUE });
                            var label = ReadLabel(attributes[0]);
                            var value = attributes[1].GetValueAsByteArray();
                            if (string.IsNullOrWhiteSpace(label) || value is not { Length: > 0 })
                                continue;

                            var thumbprint = NormalizeThumbprint(
                                Convert.ToHexString(SHA1.HashData(value)));
                            if (string.Equals(
                                    thumbprint,
                                    configuredThumbprint,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                return label;
                            }
                        }
                        catch (Pkcs11Exception)
                        {
                            // Continue with other public certificate objects.
                        }
                        catch (CryptographicException)
                        {
                            // A malformed certificate must not prevent other objects from being checked.
                        }
                    }
                }
                catch (Pkcs11Exception)
                {
                    // Continue with another token-present slot when a driver rejects this slot.
                }
            }
        }
        catch (Pkcs11Exception)
        {
            // Convert provider failures into a safe, actionable signing error below.
        }
        catch (Exception)
        {
            // A missing/unloadable module is reported by the signing tool without exposing driver details.
        }

        throw new InvalidOperationException(
            "The configured certificate thumbprint could not be mapped to a PKCS#11 certificate label. " +
            "Configure CertificateLabel with the token certificate label or verify the thumbprint.");
    }

    private static IEnumerable<ISlot> GetCandidateSlots(
        IPkcs11Library library,
        string? configuredSlot)
    {
        var slots = library.GetSlotList(SlotsType.WithTokenPresent);
        if (slots.Count == 0)
            return Array.Empty<ISlot>();

        if (!string.IsNullOrWhiteSpace(configuredSlot) &&
            TryParseSlotId(configuredSlot, out var requestedSlot))
        {
            var selected = slots.FirstOrDefault(slot => slot.SlotId == requestedSlot);
            return selected is null ? Array.Empty<ISlot>() : new[] { selected };
        }

        return slots;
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

    private static string? ReadLabel(IObjectAttribute attribute)
    {
        var bytes = attribute.GetValueAsByteArray();
        if (bytes is not { Length: > 0 })
            return null;

        return Encoding.UTF8.GetString(bytes).TrimEnd('\0', ' ');
    }

    private static string? TryFindFirstTokenSlot(string modulePath)
    {
        try
        {
            Pkcs11NativeLibraryResolver.EnsureRegistered();
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories,
                modulePath,
                AppType.SingleThreaded);
            return library.GetSlotList(SlotsType.WithTokenPresent)
                .FirstOrDefault()?.SlotId
                .ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            // Slot selection is an optimization. SunPKCS11 can select the first slot
            // when no slot is included; Jsign will report token access errors if needed.
            return null;
        }
    }

    private static bool TryParseSlotId(string value, out ulong slot)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(
                normalized[2..],
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out slot);
        }

        return ulong.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out slot);
    }

    private static string NormalizeThumbprint(string value)
        => new string(value.Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
}
