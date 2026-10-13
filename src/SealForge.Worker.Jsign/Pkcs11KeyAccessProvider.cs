using Net.Pkcs11Interop.Common;
using Net.Pkcs11Interop.HighLevelAPI;
using SealForge.Application.Interfaces;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Opens an authenticated PKCS#11 session before allowing a configured key to
/// be selected. The PIN is obtained only through the shared secret-file lease
/// provider and remains in memory for the minimum session scope.
/// </summary>
public sealed class Pkcs11KeyAccessProvider : IKeyAccessProvider
{
    private readonly JsignOptions _options;
    private readonly ISecretFileLeaseProvider _secretFileLeaseProvider;
    private readonly WorkerTokenConfigurationResolver? _configurationResolver;

    public Pkcs11KeyAccessProvider(
        JsignOptions options,
        ISecretFileLeaseProvider secretFileLeaseProvider,
        WorkerTokenConfigurationResolver? configurationResolver = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _secretFileLeaseProvider = secretFileLeaseProvider
            ?? throw new ArgumentNullException(nameof(secretFileLeaseProvider));
        _configurationResolver = configurationResolver;
    }

    internal static string? ResolveEffectiveThumbprint(
        KeySelector selector,
        string? configuredThumbprint)
    {
        if (selector is not KeySelector.ThumbprintSelector thumbprintSelector)
            return null;

        var value = string.IsNullOrWhiteSpace(configuredThumbprint)
            ? thumbprintSelector.Thumbprint
            : configuredThumbprint;
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public async Task<KeyAccessResult> SelectKeyAsync(
        KeySelector selector,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_configurationResolver is not null)
            await _configurationResolver.RefreshAsync(cancellationToken);

        // SigningJobProcessor receives its KeySelector at worker startup, before
        // Admin -> Tokens can save a selection. RefreshAsync above loads that
        // selection into _options; use its thumbprint instead of a stale startup
        // selector. Keep the selector fallback for callers without runtime config.
        var effectiveThumbprint = ResolveEffectiveThumbprint(
            selector, _options.CertificateThumbprint);
        if (effectiveThumbprint is null)
        {
            return new KeyAccessResult(
                false,
                null,
                "Subject-based key selection is not allowed. Use an explicit thumbprint selector.");
        }

        if (string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath))
        {
            _options.Pkcs11ModulePath = Pkcs11TokenSlotScanner.ResolveConfiguredModulePath(null);
        }

        if (string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath) ||
            !File.Exists(_options.Pkcs11ModulePath))
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 module is unavailable (no OpenSC library found in the worker image).");
        }

        await using var pinLease = await _secretFileLeaseProvider.AcquireLeaseAsync(
            "token_pin",
            cancellationToken);
        if (pinLease is null)
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 PIN secret provider is unavailable.");
        }

        string? pin = null;
        try
        {
            pin = (await File.ReadAllTextAsync(pinLease.FilePath, cancellationToken))
                .TrimEnd('\r', '\n');
            if (string.IsNullOrWhiteSpace(pin))
            {
                return new KeyAccessResult(
                    false,
                    null,
                    "PKCS#11 PIN secret provider returned an empty lease.");
            }

            Pkcs11NativeLibraryResolver.EnsureRegistered();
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
                return new KeyAccessResult(
                    false,
                    null,
                    "PKCS#11 token is unavailable.");
            }

            using var session = slot.OpenSession(SessionType.ReadOnly);
            session.Login(CKU.CKU_USER, pin);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new KeyAccessResult(
                    true,
                    effectiveThumbprint,
                    "PKCS#11 token session authenticated for explicit key selection.");
            }
            finally
            {
                try
                {
                    session.Logout();
                }
                catch (Pkcs11Exception)
                {
                    // Session disposal still closes the token session; never
                    // surface raw token details.
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Pkcs11Exception)
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 token access or authentication failed.");
        }
        catch (UnauthorizedAccessException)
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 PIN secret lease could not be read.");
        }
        catch (IOException)
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 PIN secret lease could not be read.");
        }
        catch (Exception)
        {
            return new KeyAccessResult(
                false,
                null,
                "PKCS#11 token session could not be established.");
        }
        finally
        {
            // The provider owns the lease file cleanup. This reference is
            // dropped immediately after the PKCS#11 session closes.
            pin = null;
        }
    }
}
