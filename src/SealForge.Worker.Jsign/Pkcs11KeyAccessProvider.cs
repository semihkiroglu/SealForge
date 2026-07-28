using System.Runtime.InteropServices;
using System.Reflection;
using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Opens an authenticated PKCS#11 session before allowing a configured key to
/// be selected. A failed module load, missing token, or failed authentication
/// returns a fail-closed result; <see cref="SealForge.Application.Services.SigningJobProcessor"/> turns that
/// result into the persistent administrative soft-lock.
/// </summary>
public sealed class Pkcs11KeyAccessProvider : IKeyAccessProvider
{
    // Pkcs11Interop v5 imports the unversioned libdl name. Slim Debian images
    // generally ship only libdl.so.2, so resolve that explicitly before the
    // first PKCS#11 native call without adding a build-time libc-dev dependency.
    private static readonly Lazy<bool> NativeLibraryResolverRegistered = new(RegisterNativeLibraryResolver);

    private readonly JsignOptions _options;

    public Pkcs11KeyAccessProvider(JsignOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public Task<KeyAccessResult> SelectKeyAsync(
        KeySelector selector,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (selector is not KeySelector.ThumbprintSelector thumbprintSelector ||
            string.IsNullOrWhiteSpace(thumbprintSelector.Thumbprint))
        {
            return Task.FromResult(new KeyAccessResult(
                false,
                null,
                "Subject-based key selection is not allowed. Use an explicit thumbprint selector."));
        }

        if (string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath) ||
            !File.Exists(_options.Pkcs11ModulePath))
        {
            return Task.FromResult(new KeyAccessResult(
                false,
                null,
                "PKCS#11 module is not configured or is unavailable."));
        }

        if (!TryReadPin(out var pin, out var pinError))
            return Task.FromResult(new KeyAccessResult(false, null, pinError));

        try
        {
            _ = NativeLibraryResolverRegistered.Value;
            var factories = new Pkcs11InteropFactories();
            using var library = factories.Pkcs11LibraryFactory.LoadPkcs11Library(
                factories,
                _options.Pkcs11ModulePath,
                // The worker has concurrency one; single-threaded initialization
                // is also compatible with PKCS#11 modules that reject OS-locking.
                AppType.SingleThreaded);

            var slot = library.GetSlotList(SlotsType.WithTokenPresent).FirstOrDefault();
            if (slot is null)
            {
                return Task.FromResult(new KeyAccessResult(
                    false,
                    null,
                    "PKCS#11 token is unavailable."));
            }

            using var session = slot.OpenSession(SessionType.ReadOnly);
            session.Login(CKU.CKU_USER, pin!);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new KeyAccessResult(
                    true,
                    thumbprintSelector.Thumbprint,
                    "PKCS#11 token session authenticated for explicit key selection."));
            }
            finally
            {
                try
                {
                    session.Logout();
                }
                catch (Pkcs11Exception)
                {
                    // Session disposal still closes the token session; never surface raw token details.
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Pkcs11Exception)
        {
            return Task.FromResult(new KeyAccessResult(
                false,
                null,
                "PKCS#11 token access or authentication failed."));
        }
        catch (Exception)
        {
            return Task.FromResult(new KeyAccessResult(
                false,
                null,
                "PKCS#11 token session could not be established."));
        }
        finally
        {
            pin = null;
        }
    }

    private bool TryReadPin(out string? pin, out string? error)
    {
        pin = null;
        error = null;

        if (string.IsNullOrWhiteSpace(_options.PinSecretFilePath) ||
            !File.Exists(_options.PinSecretFilePath))
        {
            error = "PKCS#11 PIN secret file is not configured or is unavailable.";
            return false;
        }

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                var mode = new FileInfo(_options.PinSecretFilePath).UnixFileMode;
                if ((mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0)
                {
                    error = "PKCS#11 PIN secret file permissions are not owner-only.";
                    return false;
                }
            }

            pin = File.ReadAllText(_options.PinSecretFilePath).TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(pin))
            {
                pin = null;
                error = "PKCS#11 PIN secret file is empty.";
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            pin = null;
            error = "PKCS#11 PIN secret file could not be read.";
            return false;
        }
    }

    private static bool RegisterNativeLibraryResolver()
    {
        try
        {
            NativeLibrary.SetDllImportResolver(
                typeof(Pkcs11InteropFactories).Assembly,
                ResolvePkcs11InteropNativeLibrary);
        }
        catch (InvalidOperationException)
        {
            // A host may have registered a resolver already. Let that resolver
            // handle native loading rather than replacing it.
        }

        return true;
    }

    private static IntPtr ResolvePkcs11InteropNativeLibrary(
        string libraryName,
        Assembly assembly,
        DllImportSearchPath? searchPath)
    {
        if (OperatingSystem.IsLinux() &&
            string.Equals(libraryName, "libdl", StringComparison.Ordinal) &&
            NativeLibrary.TryLoad("libdl.so.2", out var handle))
        {
            return handle;
        }

        return IntPtr.Zero;
    }
}
