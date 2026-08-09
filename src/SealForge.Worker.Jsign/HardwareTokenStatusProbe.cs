using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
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
    private readonly ISecretFileLeaseProvider _secretFileLeaseProvider;
    private readonly ISwapDetector _swapDetector;
    private readonly WorkerTokenConfigurationResolver _configurationResolver;
    private readonly IPkcs11StatusChildProcess _statusChildProcess;
    private readonly SemaphoreSlim _probeGate = new(1, 1);

    public HardwareTokenStatusProbe(
        JsignOptions options,
        AuthenticodeVerificationOptions verificationOptions,
        IHttpClientFactory httpClientFactory,
        IServiceScopeFactory scopeFactory,
        ISecretFileLeaseProvider secretFileLeaseProvider,
        WorkerTokenConfigurationResolver configurationResolver,
        ISwapDetector? swapDetector = null,
        IPkcs11StatusChildProcess? statusChildProcess = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _verificationOptions = verificationOptions ?? throw new ArgumentNullException(nameof(verificationOptions));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _secretFileLeaseProvider = secretFileLeaseProvider
            ?? throw new ArgumentNullException(nameof(secretFileLeaseProvider));
        _configurationResolver = configurationResolver
            ?? throw new ArgumentNullException(nameof(configurationResolver));
        _swapDetector = swapDetector ?? new ProcSwapsDetector();
        _statusChildProcess = statusChildProcess ?? new IsolatedPkcs11StatusChildProcess();
    }

    public async Task<HardwareTokenStatusResponse> GetStatusAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Refresh the runtime token selection (env/DB) before evaluating the
        // module path — the Admin UI persists the selection to the DB and the
        // status probe must observe it without a worker restart. A DB outage
        // must not kill the status endpoint: fall back to the last known
        // configuration.
        try
        {
            await _configurationResolver.RefreshAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keep the current options; status still reports module/PIN state.
        }

        var resolvedModulePath = Pkcs11TokenSlotScanner.ResolveConfiguredModulePath(_options.Pkcs11ModulePath);
        var configuredThumbprint = NormalizeThumbprint(_options.CertificateThumbprint);
        var pinStatus = await _secretFileLeaseProvider.GetStatusAsync(
            "token_pin",
            cancellationToken);
        var pinConfigured = pinStatus.Available;

        // Tools readiness (independent of token)
        var toolsReady = CheckToolsReady();
        var tools = new ToolsStatus(
            JsignAvailable: CheckJsignAvailable(),
            VerificationAvailable: CheckVerificationAvailable());

        // TSA reachability (cheap probe)
        var timestampUrl = _options.TimestampUrl;
        var timestampReachable = !string.IsNullOrWhiteSpace(timestampUrl) &&
            await ProbeTimestampAuthorityAsync(timestampUrl!, cancellationToken);

        // Host swap detection (cheap — reads /proc/swaps once per status poll)
        var swapActive = _swapDetector.HasActiveSwap();

        // Locked instances (from DB)
        var lockedInstances = await GetLockedInstancesAsync(cancellationToken);

        if (resolvedModulePath is null)
        {
            const string reason = "PKCS#11 module is unavailable. No OpenSC library was found in the worker image.";
            return CreateStatus(
                new Pkcs11ModuleStatus(
                    Pkcs11ModuleState.NotConfigured,
                    FailureCode: null,
                    Reason: reason),
                new HardwareTokenDetails(
                    HardwareTokenState.NotQueried,
                    Label: null,
                    SerialNumber: null,
                    Reason: reason),
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate: null,
                lockedInstances,
                swapActive,
                pkcs11ModulePath: resolvedModulePath);
        }

        if (!TryInspectPkcs11ModuleFile(
                resolvedModulePath,
                out var fileFailureCode,
                out var fileFailureReason))
        {
            return CreateStatus(
                new Pkcs11ModuleStatus(
                    fileFailureCode == Pkcs11ModuleFailureCode.FileNotFound
                        ? Pkcs11ModuleState.Missing
                        : Pkcs11ModuleState.PresentButNotLoadable,
                    fileFailureCode,
                    fileFailureReason),
                new HardwareTokenDetails(
                    HardwareTokenState.NotQueried,
                    Label: null,
                    SerialNumber: null,
                    Reason: fileFailureReason),
                configuredThumbprint,
                pinStatus,
                pinConfigured,
                toolsReady,
                tools,
                timestampReachable,
                timestampUrl,
                signingCertificate: null,
                lockedInstances,
                swapActive,
                pkcs11ModulePath: resolvedModulePath);
        }

        // Isolated child probe: native PKCS#11 calls stay out of the worker
        // process (bounded budget, killable child). A gate serializes probes so
        // a busy token (signing job, pcscd restart) cannot pile up blocking
        // requests under the Admin UI's 3-second polling.
        Pkcs11StatusChildResponse childResponse;
        await _probeGate.WaitAsync(cancellationToken);
        try
        {
            childResponse = await _statusChildProcess.ProbeAsync(resolvedModulePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            childResponse = new Pkcs11StatusChildResponse(
                Pkcs11ModuleState.PresentButNotLoadable,
                Pkcs11ModuleFailureCode.UnknownLoadFailure,
                "PKCS#11 module status probe failed.",
                HardwareTokenState.NotQueried,
                TokenReason: null,
                Label: null,
                Serial: null,
                CertificateThumbprints: Array.Empty<string>(),
                SigningCertificate: null);
        }
        finally
        {
            _probeGate.Release();
        }

        var certificateThumbprints = childResponse.CertificateThumbprints is null
            ? new List<string>()
            : childResponse.CertificateThumbprints.ToList();
        bool? matches = configuredThumbprint is null || certificateThumbprints.Count == 0
            ? null
            : certificateThumbprints.Any(
                thumbprint => string.Equals(
                    NormalizeThumbprint(thumbprint),
                    configuredThumbprint,
                    StringComparison.OrdinalIgnoreCase));
        var signingCertificate = childResponse.SigningCertificate is null
            ? null
            : childResponse.SigningCertificate with { ThumbprintMatch = matches };

        return CreateStatus(
            new Pkcs11ModuleStatus(
                childResponse.ModuleState,
                childResponse.FailureCode,
                childResponse.ModuleReason),
            new HardwareTokenDetails(
                childResponse.TokenState,
                childResponse.Label,
                childResponse.Serial,
                childResponse.TokenReason),
            configuredThumbprint,
            pinStatus,
            pinConfigured,
            toolsReady,
            tools,
            timestampReachable,
            timestampUrl,
            signingCertificate,
            lockedInstances,
            swapActive,
            certificateThumbprints,
            SelectCertificateThumbprint(certificateThumbprints, configuredThumbprint),
            matches,
            resolvedModulePath);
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
        Pkcs11ModuleStatus pkcs11Module,
        HardwareTokenDetails token,
        string? configuredThumbprint,
        SecretFileLeaseStatus pinStatus,
        bool pinConfigured,
        bool toolsReady,
        ToolsStatus tools,
        bool timestampReachable,
        string? timestampUrl,
        SigningCertificateStatus? signingCertificate,
        IReadOnlyList<LockedInstanceEntry> lockedInstances,
        bool swapActive,
        IReadOnlyList<string>? certificateThumbprints = null,
        string? selectedCertificateThumbprint = null,
        bool? matches = null,
        string? pkcs11ModulePath = null)
    {
        var normalizedCertificates = certificateThumbprints ?? Array.Empty<string>();
        var certificateThumbprintConfigured = configuredThumbprint is not null;
        var moduleConfigured = pkcs11Module.State != Pkcs11ModuleState.NotConfigured;
        var configurationComplete = moduleConfigured && certificateThumbprintConfigured;
        var signingReadiness = DeriveSigningReadiness(
            pkcs11Module,
            token,
            certificateThumbprintConfigured,
            matches,
            pinStatus,
            tools,
            timestampReachable,
            signingCertificate,
            lockedInstances);
        var status = DeriveLegacyStatus(
            pkcs11Module.State,
            token.State,
            certificateThumbprintConfigured);

        return new HardwareTokenStatusResponse(
            status,
            ModuleConfigured: moduleConfigured,
            ModuleAvailable: pkcs11Module.State == Pkcs11ModuleState.Loaded,
            ConfigurationComplete: configurationComplete,
            TokenDetected: token.State == HardwareTokenState.TokenPresent,
            TokenLabel: token.Label,
            TokenSerialNumber: token.SerialNumber,
            TokenCertificateThumbprints: normalizedCertificates,
            TokenCertificateThumbprint: selectedCertificateThumbprint,
            ConfiguredCertificateThumbprint: configuredThumbprint,
            CertificateThumbprintMatches: matches,
            PinSecretFileConfigured: pinStatus.Configured,
            PinSecretFileExists: pinStatus.Exists,
            PinSecretFileReadable: pinStatus.Readable,
            PinSecretFileOwnerOnly: pinStatus.OwnerOnly,
            PinSecretFileHasContent: pinStatus.HasContent,
            PinStorageMode: pinStatus.IsEncryptedStore ? pinStatus.Source : null,
            EncryptedPinBlobPresent: pinStatus.IsEncryptedStore && pinStatus.Exists && pinStatus.HasContent,
            PinZeroized: pinStatus.IsZeroized,
            Message: signingReadiness.Reason ?? pkcs11Module.Reason ?? token.Reason,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            PinConfigured: pinConfigured,
            ToolsReady: toolsReady,
            Tools: tools,
            TimestampReachable: timestampReachable,
            TimestampUrl: timestampUrl,
            SigningCertificate: signingCertificate,
            LockedInstances: lockedInstances,
            Pkcs11Module: pkcs11Module,
            Token: token,
            CertificateThumbprintConfigured: certificateThumbprintConfigured,
            SigningReadiness: signingReadiness,
            Pkcs11ModulePath: pkcs11ModulePath,
            SwapActive: swapActive,
            PinPersistenceEnabled: pinStatus.IsPersistent,
            PinLifecycleReason: GetPinLifecycleReason(pinStatus));
    }

    private static HardwareTokenStatus DeriveLegacyStatus(
        Pkcs11ModuleState moduleState,
        HardwareTokenState tokenState,
        bool certificateThumbprintConfigured)
    {
        if (moduleState == Pkcs11ModuleState.NotConfigured || !certificateThumbprintConfigured)
            return HardwareTokenStatus.NotConfigured;

        if (moduleState is Pkcs11ModuleState.Missing or Pkcs11ModuleState.PresentButNotLoadable ||
            tokenState == HardwareTokenState.TokenQueryFailed)
        {
            return HardwareTokenStatus.Unavailable;
        }

        return tokenState switch
        {
            HardwareTokenState.NoTokenPresent or HardwareTokenState.TokenUninitialized
                => HardwareTokenStatus.NotDetected,
            HardwareTokenState.TokenPresent => HardwareTokenStatus.Detected,
            _ => HardwareTokenStatus.Unavailable
        };
    }

    private static SigningReadinessStatus DeriveSigningReadiness(
        Pkcs11ModuleStatus pkcs11Module,
        HardwareTokenDetails token,
        bool certificateThumbprintConfigured,
        bool? certificateThumbprintMatches,
        SecretFileLeaseStatus pinStatus,
        ToolsStatus tools,
        bool timestampReachable,
        SigningCertificateStatus? signingCertificate,
        IReadOnlyList<LockedInstanceEntry> lockedInstances)
    {
        if (pkcs11Module.State == Pkcs11ModuleState.NotConfigured)
        {
            return Blocked(
                "TOKEN_NOT_CONFIGURED",
                pkcs11Module.Reason ?? "PKCS#11 module is unavailable. No OpenSC library was found in the worker image.");
        }

        if (pkcs11Module.State is Pkcs11ModuleState.Missing or Pkcs11ModuleState.PresentButNotLoadable)
        {
            return Blocked(
                "PKCS11_MODULE_MISSING_UNLOADABLE",
                pkcs11Module.Reason ?? "PKCS#11 module is unavailable.");
        }

        switch (token.State)
        {
            case HardwareTokenState.NoTokenPresent:
                return Blocked(
                    "TOKEN_NOT_DETECTED",
                    token.Reason ?? "No PKCS#11 token is present in the configured module.");
            case HardwareTokenState.TokenUninitialized:
                return Blocked(
                    "TOKEN_NOT_DETECTED",
                    token.Reason ?? "No initialized PKCS#11 token is present.");
            case HardwareTokenState.TokenQueryFailed:
                return Blocked(
                    "TOKEN_STATUS_UNAVAILABLE",
                    token.Reason ?? "PKCS#11 token information could not be queried.");
            case HardwareTokenState.NotQueried:
                return Blocked(
                    "TOKEN_STATUS_UNAVAILABLE",
                    token.Reason ?? "PKCS#11 token state was not queried.");
        }

        if (!certificateThumbprintConfigured)
        {
            return Blocked(
                "TOKEN_NOT_CONFIGURED",
                "Certificate thumbprint is not configured.");
        }

        if (certificateThumbprintMatches == false)
        {
            return Blocked(
                "CERT_THUMBPRINT_MISMATCH",
                "Token certificate thumbprint does not match the configured signing certificate.");
        }

        if (certificateThumbprintMatches is null)
        {
            return Blocked(
                "CERTIFICATE_MATCH_UNVERIFIED",
                "Configured certificate thumbprint could not be verified on the PKCS#11 token.");
        }

        if (pinStatus.Exists && !pinStatus.OwnerOnly)
        {
            return Blocked(
                "PIN_PERMISSIONS_TOO_BROAD",
                "PIN secret file permissions are too broad.");
        }

        if (!pinStatus.Configured || !pinStatus.Exists || !pinStatus.Readable ||
            !pinStatus.HasContent || !pinStatus.Available)
        {
            var encryptedBlobNeedsReentry = pinStatus.IsEncryptedStore &&
                pinStatus.Exists && pinStatus.HasContent && !pinStatus.Available;
            var reasonCode = pinStatus.IsZeroized || encryptedBlobNeedsReentry
                ? "PIN_REQUIRED_REENTRY"
                : "PIN_SECRET_MISSING";
            var reason = pinStatus.IsZeroized
                ? "PIN zeroized — re-enter it in the token review panel."
                : encryptedBlobNeedsReentry && !pinStatus.IsPersistent
                    ? "PIN required — worker restarted with an ephemeral RSA key; re-enter it in the token review panel."
                    : encryptedBlobNeedsReentry
                        ? "PIN required — persisted PIN key/blob could not be opened; re-enter it in the token review panel."
                : "PIN secret provider is not configured or the secret file is inaccessible.";
            return Blocked(reasonCode, reason);
        }

        if (!tools.JsignAvailable)
        {
            return Blocked(
                "JSIGN_UNAVAILABLE",
                "Jsign signing tool is not available on the worker.");
        }

        if (!tools.VerificationAvailable)
        {
            return Blocked(
                "VERIFICATION_UNAVAILABLE",
                "Verification tool is not available on the worker.");
        }

        if (!timestampReachable)
        {
            return Blocked(
                "TIMESTAMP_UNAVAILABLE",
                "Timestamp authority is unreachable or not configured.");
        }

        if (signingCertificate is { Valid: false })
        {
            return Blocked(
                "SIGNING_CERTIFICATE_INVALID",
                "Signing certificate is expired or invalid.");
        }

        if (lockedInstances.Count > 0)
        {
            return Blocked(
                "TOKEN_SOFT_LOCK_ADMIN_REVIEW",
                "One or more signing token key access instances are soft-locked.");
        }

        return new SigningReadinessStatus(
            SigningReadinessState.Ready,
            ReasonCode: null,
            Reason: null);
    }

    private static SigningReadinessStatus Blocked(string reasonCode, string reason)
        => new(SigningReadinessState.Blocked, reasonCode, reason);

    private static string? GetPinLifecycleReason(SecretFileLeaseStatus pinStatus)
    {
        if (!pinStatus.IsEncryptedStore)
            return null;

        if (pinStatus.IsZeroized)
            return "PIN zeroized — re-enter required.";

        if (pinStatus.Exists && pinStatus.HasContent && !pinStatus.Available)
        {
            return pinStatus.IsPersistent
                ? "PIN re-entry required — persisted key/blob is unavailable."
                : "PIN re-entry required after worker restart — key persistence is disabled.";
        }

        return pinStatus.Available
            ? pinStatus.IsPersistent
                ? "PIN stored (persist)."
                : "PIN stored for this worker session."
            : "PIN required — re-enter.";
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

    private static bool TryInspectPkcs11ModuleFile(
        string path,
        out Pkcs11ModuleFailureCode failureCode,
        out string failureReason)
    {
        failureCode = Pkcs11ModuleFailureCode.UnknownLoadFailure;
        failureReason = GetModuleFailureReason(failureCode);

        if (Directory.Exists(path))
        {
            failureCode = Pkcs11ModuleFailureCode.InvalidBinary;
            failureReason = GetModuleFailureReason(failureCode);
            return false;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!OperatingSystem.IsLinux())
                return true;

            return TryValidateLinuxElf(stream, out failureCode, out failureReason);
        }
        catch (FileNotFoundException)
        {
            failureCode = Pkcs11ModuleFailureCode.FileNotFound;
        }
        catch (DirectoryNotFoundException)
        {
            failureCode = Pkcs11ModuleFailureCode.FileNotFound;
        }
        catch (UnauthorizedAccessException)
        {
            failureCode = Pkcs11ModuleFailureCode.PermissionDenied;
        }
        catch (IOException)
        {
            failureCode = File.Exists(path)
                ? Pkcs11ModuleFailureCode.UnknownLoadFailure
                : Pkcs11ModuleFailureCode.FileNotFound;
        }
        catch (ArgumentException)
        {
            failureCode = Pkcs11ModuleFailureCode.FileNotFound;
        }

        failureReason = GetModuleFailureReason(failureCode);
        return false;
    }

    private static bool TryValidateLinuxElf(
        FileStream stream,
        out Pkcs11ModuleFailureCode failureCode,
        out string failureReason)
    {
        Span<byte> header = stackalloc byte[20];
        var bytesRead = stream.Read(header);

        if (bytesRead < header.Length ||
            header[0] != 0x7f ||
            header[1] != (byte)'E' ||
            header[2] != (byte)'L' ||
            header[3] != (byte)'F')
        {
            failureCode = Pkcs11ModuleFailureCode.InvalidBinary;
            failureReason = GetModuleFailureReason(failureCode);
            return false;
        }

        var elfClass = header[4];
        var dataEncoding = header[5];
        if (elfClass is not (1 or 2) || dataEncoding is not (1 or 2))
        {
            failureCode = Pkcs11ModuleFailureCode.InvalidBinary;
            failureReason = GetModuleFailureReason(failureCode);
            return false;
        }

        var machine = dataEncoding == 1
            ? (ushort)(header[18] | (header[19] << 8))
            : (ushort)((header[18] << 8) | header[19]);
        if (!MatchesWorkerArchitecture(elfClass, machine))
        {
            failureCode = Pkcs11ModuleFailureCode.ArchitectureMismatch;
            failureReason = GetModuleFailureReason(failureCode);
            return false;
        }

        failureCode = Pkcs11ModuleFailureCode.UnknownLoadFailure;
        failureReason = string.Empty;
        return true;
    }

    private static bool MatchesWorkerArchitecture(byte elfClass, ushort machine)
    {
        return RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => elfClass == 2 && machine == 62,
            Architecture.X86 => elfClass == 1 && machine == 3,
            Architecture.Arm64 => elfClass == 2 && machine == 183,
            Architecture.Arm => elfClass == 1 && machine == 40,
            _ => true
        };
    }

    private static string GetModuleFailureReason(Pkcs11ModuleFailureCode failureCode)
    {
        return failureCode switch
        {
            Pkcs11ModuleFailureCode.FileNotFound
                => "Configured PKCS#11 module file was not found.",
            Pkcs11ModuleFailureCode.PermissionDenied
                => "Configured PKCS#11 module file cannot be read.",
            Pkcs11ModuleFailureCode.InvalidBinary
                => "Configured PKCS#11 module is not a valid native library.",
            Pkcs11ModuleFailureCode.ArchitectureMismatch
                => "PKCS#11 module architecture does not match worker architecture.",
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

}
