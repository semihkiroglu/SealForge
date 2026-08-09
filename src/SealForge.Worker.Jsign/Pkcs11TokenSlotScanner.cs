using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SealForge.Application.Dtos;
using SealForge.Infrastructure.Persistence;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Runs one PKCS#11 module scan in a process that is isolated from the worker.
/// </summary>
public interface IPkcs11TokenSlotChildProcess
{
    Task<Pkcs11ChildScanResponse> ScanAsync(
        string modulePath,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Scans the default OpenSC module and configured vendor modules, then applies
/// the V2 priority rule (extra modules before OpenSC) while de-duplicating tokens.
/// </summary>
public sealed class Pkcs11TokenSlotScanner
{
    public const string DefaultOpenScModulePath = "/usr/lib/x86_64-linux-gnu/opensc-pkcs11.so";
    public const string DefaultPcscSocketPath = "/run/pcscd/pcscd.comm";

    private static readonly string[] DefaultOpenScCandidates =
    [
        DefaultOpenScModulePath,
        "/usr/lib/aarch64-linux-gnu/opensc-pkcs11.so",
        "/usr/lib/opensc-pkcs11.so",
        "/usr/local/lib/opensc-pkcs11.so",
        "/usr/lib64/opensc-pkcs11.so"
    ];

    /// <summary>
    /// Resolves the PKCS#11 module path to use: the explicitly configured path
    /// when set, otherwise the OpenSC module bundled in the worker image
    /// (searched across supported library layouts). Returns null only when no
    /// candidate exists on the host.
    /// </summary>
    public static string? ResolveConfiguredModulePath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return configuredPath.Trim();

        foreach (var candidate in DefaultOpenScCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Resolves the PC/SC client socket using the explicit worker option, the
    /// native PCSCLITE_CSOCK_NAME contract, and finally the standard pcscd path.
    /// The returned path is used only for a local existence check and is never
    /// copied into the token-slots response.
    /// </summary>
    public static string ResolveConfiguredPcscSocketPath(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return configuredPath.Trim();

        var environmentPath = Environment.GetEnvironmentVariable("PCSCLITE_CSOCK_NAME");
        return string.IsNullOrWhiteSpace(environmentPath)
            ? DefaultPcscSocketPath
            : environmentPath.Trim();
    }

    private static bool HasExplicitPcscSocketConfiguration(string? configuredPath)
        => !string.IsNullOrWhiteSpace(configuredPath) ||
           !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PCSCLITE_CSOCK_NAME"));

    private static readonly string[] RuntimeConfigurationKeys =
    [
        "PKCS11_EXTRA_LIBS",
        "pkcs11.extra_libs",
        "worker.pkcs11_extra_libs",
        "Worker:Pkcs11ExtraLibs"
    ];

    private readonly JsignOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IPkcs11TokenSlotChildProcess _childProcess;
    private readonly IPcscReachabilityProbe _pcscReachabilityProbe;
    private readonly string _defaultModulePath;
    private readonly SemaphoreSlim _scanGate = new(1, 1);

    public Pkcs11TokenSlotScanner(
        JsignOptions options,
        IServiceScopeFactory scopeFactory,
        IPkcs11TokenSlotChildProcess childProcess,
        string? defaultModulePath = null,
        IPcscReachabilityProbe? pcscReachabilityProbe = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _childProcess = childProcess ?? throw new ArgumentNullException(nameof(childProcess));
        _pcscReachabilityProbe = pcscReachabilityProbe ?? new LibPcscReachabilityProbe();
        _defaultModulePath = string.IsNullOrWhiteSpace(defaultModulePath)
            ? ResolveConfiguredModulePath(null) ?? DefaultOpenScModulePath
            : defaultModulePath;
    }

    public async Task<TokenSlotsResponse> ScanAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Serialize scans: the Admin UI polls every 3 seconds and a busy token
        // (signing job, pcscd restart) must not stack concurrent child scans.
        await _scanGate.WaitAsync(cancellationToken);
        try
        {
            var modulePaths = await ResolveModulePathsAsync(cancellationToken);
            var inventories = new List<Pkcs11LibraryInventory>(modulePaths.Count);
            var discoveredTokens = new List<TokenSlotInfo>();

            foreach (var modulePath in modulePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scan = await ScanModuleAsync(modulePath, cancellationToken);
                inventories.Add(scan.Inventory);
                discoveredTokens.AddRange(scan.Tokens);
            }

            var pcscDiagnostic = await DeterminePcscDiagnosticAsync(
                modulePaths,
                inventories,
                cancellationToken);
            return new TokenSlotsResponse(
                Tokens: DeduplicateTokens(discoveredTokens),
                LoadedLibraries: inventories,
                CheckedAtUtc: DateTimeOffset.UtcNow,
                PcscDiagnostic: pcscDiagnostic);
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private async Task<PcscDiagnosticStatus> DeterminePcscDiagnosticAsync(
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<Pkcs11LibraryInventory> inventories,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsLinux())
            return PcscDiagnosticStatus.NotApplicable;

        var socketPath = ResolveConfiguredPcscSocketPath(_options.PcscSocketPath);
        var hasExplicitSocketContract = HasExplicitPcscSocketConfiguration(_options.PcscSocketPath);
        if (!hasExplicitSocketContract && !File.Exists(DefaultPcscSocketPath))
            return PcscDiagnosticStatus.NotConfigured;

        if (!File.Exists(socketPath))
            return PcscDiagnosticStatus.SocketMissing;

        if (modulePaths.Count == 0)
            return PcscDiagnosticStatus.NotApplicable;

        var openScInventory = inventories.FirstOrDefault(inventory =>
            string.Equals(inventory.SourceLib, _defaultModulePath, StringComparison.OrdinalIgnoreCase));
        if (openScInventory is null)
            return PcscDiagnosticStatus.Unknown;

        // Module load status is not PC/SC daemon reachability evidence. A module
        // can load successfully while its client socket is stale or has no
        // listener, so establish an independent system PC/SC context instead.
        if (_pcscReachabilityProbe is IConfiguredPcscReachabilityProbe configuredProbe)
            return await configuredProbe.ProbeAsync(socketPath, cancellationToken);

        return await _pcscReachabilityProbe.ProbeAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<string>> ResolveModulePathsAsync(
        CancellationToken cancellationToken)
    {
        // Explicit options and environment variables override runtime_config.
        var rawExtraLibraries = _options.Pkcs11ExtraLibs;
        if (string.IsNullOrWhiteSpace(rawExtraLibraries))
        {
            rawExtraLibraries = Environment.GetEnvironmentVariable("PKCS11_EXTRA_LIBS");
            if (string.IsNullOrWhiteSpace(rawExtraLibraries))
            {
                rawExtraLibraries = Environment.GetEnvironmentVariable("Worker__Pkcs11ExtraLibs");
            }
        }

        if (string.IsNullOrWhiteSpace(rawExtraLibraries))
            rawExtraLibraries = await ReadRuntimeExtraLibrariesAsync(cancellationToken);

        var paths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configuredModules = ParseModuleList(rawExtraLibraries).ToList();
        if (!string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath))
            configuredModules.Add(_options.Pkcs11ModulePath);
        configuredModules.Add(_defaultModulePath);

        foreach (var path in configuredModules)
        {
            var normalizedPath = NormalizeModulePath(path);
            if (seen.Add(normalizedPath))
                paths.Add(normalizedPath);
        }

        return paths;
    }

    private async Task<string?> ReadRuntimeExtraLibrariesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<SealForgeDbContext>();
            if (db is null)
                return null;

            var configurations = await db.RuntimeConfigurations
                .AsNoTracking()
                .Select(configuration => new { configuration.Key, configuration.Value })
                .ToListAsync(cancellationToken);

            return configurations
                .FirstOrDefault(configuration => RuntimeConfigurationKeys.Contains(
                    configuration.Key,
                    StringComparer.OrdinalIgnoreCase))
                ?.Value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // The endpoint must still expose the default module when the optional
            // runtime configuration database is unavailable.
            return null;
        }
    }

    private static IEnumerable<string> ParseModuleList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return Array.Empty<string>();

        var trimmed = value.Trim();
        if (trimmed.StartsWith("[", StringComparison.Ordinal))
        {
            try
            {
                var jsonPaths = JsonSerializer.Deserialize<string[]>(trimmed);
                if (jsonPaths is not null)
                    return jsonPaths.Where(path => !string.IsNullOrWhiteSpace(path));
            }
            catch (JsonException)
            {
                // Fall back to the delimiter-based format below.
            }
        }

        var separators = new[] { ',', ';', '|', '\r', '\n' };
        var paths = trimmed.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (paths.Length == 1 && OperatingSystem.IsLinux() && paths[0].Contains(':'))
        {
            paths = paths[0].Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return paths.Select(path => path.Trim().Trim('"', '\''));
    }

    private static string NormalizeModulePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception) when (path is not null)
        {
            return path.Trim();
        }
    }

    private async Task<ModuleScan> ScanModuleAsync(
        string modulePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(modulePath))
        {
            return new ModuleScan(
                new Pkcs11LibraryInventory(
                    modulePath,
                    Pkcs11LibraryLoadStatus.Missing,
                    Pkcs11ModuleFailureCode.FileNotFound,
                    "Configured PKCS#11 module file was not found."),
                Array.Empty<TokenSlotInfo>());
        }

        if (TryDetectArchitectureMismatch(modulePath))
        {
            return new ModuleScan(
                new Pkcs11LibraryInventory(
                    modulePath,
                    Pkcs11LibraryLoadStatus.ArchitectureMismatch,
                    Pkcs11ModuleFailureCode.ArchitectureMismatch,
                    "PKCS#11 module architecture does not match worker architecture."),
                Array.Empty<TokenSlotInfo>());
        }

        Pkcs11ChildScanResponse childResult;
        try
        {
            childResult = await _childProcess.ScanAsync(modulePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            childResult = new Pkcs11ChildScanResponse(
                Loaded: false,
                FailureCode: Pkcs11ModuleFailureCode.UnknownLoadFailure,
                Message: "Isolated PKCS#11 child process failed.",
                Tokens: Array.Empty<TokenSlotInfo>());
        }

        var failureCode = childResult.FailureCode;
        var inventoryStatus = childResult.Loaded
            ? Pkcs11LibraryLoadStatus.Loaded
            : failureCode == Pkcs11ModuleFailureCode.ArchitectureMismatch
                ? Pkcs11LibraryLoadStatus.ArchitectureMismatch
                : Pkcs11LibraryLoadStatus.LoadFailed;

        var tokens = childResult.Loaded
            ? childResult.Tokens
                .Select(token => token with { SourceLib = modulePath })
                .ToList()
            : new List<TokenSlotInfo>();

        return new ModuleScan(
            new Pkcs11LibraryInventory(
                modulePath,
                inventoryStatus,
                failureCode,
                childResult.Message),
            tokens);
    }

    private static IReadOnlyList<TokenSlotInfo> DeduplicateTokens(
        IReadOnlyList<TokenSlotInfo> tokens)
    {
        var result = new List<TokenSlotInfo>(tokens.Count);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var token in tokens)
        {
            var identity = BuildTokenIdentity(token);
            if (identity is not null && !identities.Add(identity))
                continue;

            result.Add(token);
        }

        return result;
    }

    private static string? BuildTokenIdentity(TokenSlotInfo token)
    {
        var serial = NormalizeIdentityPart(token.Serial);
        var label = NormalizeIdentityPart(token.Label);
        var manufacturer = NormalizeIdentityPart(token.Manufacturer);

        if (!string.IsNullOrEmpty(serial))
            return $"serial|{manufacturer}|{serial}";

        if (!string.IsNullOrEmpty(label))
            return $"label|{manufacturer}|{label}";

        return null;
    }

    private static string NormalizeIdentityPart(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .ToUpperInvariant();

    private static bool TryDetectArchitectureMismatch(string modulePath)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        try
        {
            using var stream = new FileStream(modulePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[20];
            if (stream.Read(header) < header.Length ||
                header[0] != 0x7f || header[1] != (byte)'E' ||
                header[2] != (byte)'L' || header[3] != (byte)'F')
            {
                return false;
            }

            var elfClass = header[4];
            var dataEncoding = header[5];
            if (elfClass is not (1 or 2) || dataEncoding is not (1 or 2))
                return false;

            var machine = dataEncoding == 1
                ? (ushort)(header[18] | (header[19] << 8))
                : (ushort)((header[18] << 8) | header[19]);

            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X64 => elfClass == 2 && machine != 62,
                Architecture.X86 => elfClass == 1 && machine != 3,
                Architecture.Arm64 => elfClass == 2 && machine != 183,
                Architecture.Arm => elfClass == 1 && machine != 40,
                _ => false
            };
        }
        catch
        {
            return false;
        }
    }

    private sealed record ModuleScan(
        Pkcs11LibraryInventory Inventory,
        IReadOnlyList<TokenSlotInfo> Tokens);
}

/// <summary>
/// Production child-process runner used by the worker endpoint.
/// </summary>
public sealed class IsolatedPkcs11TokenSlotChildProcess : IPkcs11TokenSlotChildProcess
{
    public const string ChildArgument = "--pkcs11-token-slots-child";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    public async Task<Pkcs11ChildScanResponse> ScanAsync(
        string modulePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var process = StartChildProcess(modulePath);
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var stdout = await stdoutTask;
            _ = await stderrTask;

            if (process.ExitCode != 0)
            {
                return Failed(Pkcs11ModuleFailureCode.UnknownLoadFailure);
            }

            var response = JsonSerializer.Deserialize<Pkcs11ChildScanResponse>(stdout, JsonOptions);
            return response ?? Failed(Pkcs11ModuleFailureCode.UnknownLoadFailure);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            return Failed(Pkcs11ModuleFailureCode.UnknownLoadFailure, "PKCS#11 module probe timed out.");
        }
        catch
        {
            TryKill(process);
            return Failed(Pkcs11ModuleFailureCode.UnknownLoadFailure);
        }
    }

    private static Process StartChildProcess(string modulePath)
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
            throw new InvalidOperationException("Worker process path is unavailable.");

        var isDotnetHost = string.Equals(
            Path.GetFileNameWithoutExtension(processPath),
            "dotnet",
            StringComparison.OrdinalIgnoreCase);

        var startInfo = new ProcessStartInfo
        {
            FileName = processPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (isDotnetHost)
        {
            var assemblyPath = typeof(WorkerProgram).Assembly.Location;
            if (string.IsNullOrWhiteSpace(assemblyPath))
                throw new InvalidOperationException("Worker assembly path is unavailable.");
            startInfo.ArgumentList.Add(assemblyPath);
        }

        startInfo.ArgumentList.Add(ChildArgument);
        startInfo.ArgumentList.Add(modulePath);
        return Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to start isolated PKCS#11 child process.");
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // The process may have exited between HasExited and Kill.
        }
    }

    private static Pkcs11ChildScanResponse Failed(
        Pkcs11ModuleFailureCode failureCode,
        string? message = null)
        => new(
            Loaded: false,
            FailureCode: failureCode,
            Message: message ?? "PKCS#11 module could not be loaded.",
            Tokens: Array.Empty<TokenSlotInfo>());

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
