using System.Diagnostics;
using System.Security.Cryptography;
using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Domain.Security;

namespace SealForge.Worker.Jsign;

/// <summary>
/// V1 signing tool using Jsign with PKCS#11-backed private key access.
///
/// This tool invokes Jsign as a subprocess. It does NOT bundle, embed,
/// or distribute Jsign — the deployer provides Jsign in the worker image.
///
/// Security:
/// - Commands are built by <see cref="JsignCommandBuilder"/> which never
///   passes a raw PIN value on the command line.
/// - The PIN is referenced via --storepass file:/path/to/pin syntax.
///
/// If Jsign executable is missing or not configured, all operations
/// return failure/unavailable results. This tool does NOT fake success.
/// </summary>
public class JsignSigningTool : ISigningTool
{
    private readonly JsignOptions _options;
    private readonly JsignCommandBuilder _commandBuilder;
    private readonly ISecretFileLeaseProvider? _secretFileLeaseProvider;

    /// <summary>
    /// Tracks whether a successful sign command (with timestamp URL)
    /// was executed in the current process session.
    /// TimestampAsync succeeds ONLY if a sign was previously run
    /// with a configured timestamp URL.
    /// </summary>
    private bool _lastSignSucceededWithTimestampUrl;

    public JsignSigningTool(
        JsignOptions options,
        JsignCommandBuilder commandBuilder,
        ISecretFileLeaseProvider? secretFileLeaseProvider = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _commandBuilder = commandBuilder ?? throw new ArgumentNullException(nameof(commandBuilder));
        _secretFileLeaseProvider = secretFileLeaseProvider;
    }

    /// <summary>
    /// V1 supported artifact types: .exe, .dll, .msi, .nupkg.
    /// </summary>
    public ArtifactType SupportedArtifacts =>
        ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;

    /// <summary>
    /// Sign a file using Jsign.
    /// Returns failure if Jsign executable is missing or not configured.
    /// Returns failure if required PKCS#11 settings are missing.
    /// Does NOT fake success when Jsign is unavailable.
    /// </summary>
    public async Task<SigningResult> SignAsync(string filePath, ArtifactType artifactType, CancellationToken cancellationToken = default)
    {
        // Reset previous sign state
        _lastSignSucceededWithTimestampUrl = false;

        // Validate configuration
        if (string.IsNullOrWhiteSpace(_options.ExecutablePath))
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CONFIGURATION_INVALID,
                "Jsign signing is not configured.",
                "The Jsign executable path is not configured.");
        }

        if (!File.Exists(_options.ExecutablePath))
        {
            return Failure(
                filePath,
                SigningErrorCode.TOOL_UNAVAILABLE,
                "Jsign signing tool is unavailable.",
                $"The configured Jsign executable is unavailable: {_options.ExecutablePath}.");
        }

        if (string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath))
        {
            _options.Pkcs11ModulePath = Pkcs11TokenSlotScanner.ResolveConfiguredModulePath(null);
        }

        if (string.IsNullOrWhiteSpace(_options.Pkcs11ModulePath) &&
            string.IsNullOrWhiteSpace(_options.Pkcs11ConfigPath))
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CONFIGURATION_INVALID,
                "Jsign signing configuration is incomplete.",
                "A PKCS#11 module path (OpenSC default) or SunPKCS11 configuration path is required.");
        }

        if (!string.IsNullOrWhiteSpace(_options.Pkcs11ConfigPath) &&
            !File.Exists(_options.Pkcs11ConfigPath))
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CONFIGURATION_INVALID,
                "Jsign signing configuration is unavailable.",
                $"The configured SunPKCS11 configuration file is unavailable: {_options.Pkcs11ConfigPath}.");
        }

        if (string.IsNullOrWhiteSpace(_options.CertificateThumbprint))
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CONFIGURATION_INVALID,
                "Jsign signing configuration is incomplete.",
                "The signing certificate thumbprint is not configured.");
        }

        if (_secretFileLeaseProvider is null)
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CREDENTIAL_UNAVAILABLE,
                "Signing credential provider is unavailable.",
                "No secret-file lease provider is registered.");
        }

        if (string.IsNullOrWhiteSpace(_options.TimestampUrl))
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CONFIGURATION_INVALID,
                "Timestamp URL is not configured.",
                "Timestamping is mandatory and requires a configured timestamp URL.");
        }

        string? temporaryConfigPath = null;
        SecretFileLease? pinLease = null;
        try
        {
            var commandOptions = _options;
            if (_secretFileLeaseProvider is not null)
            {
                pinLease = await _secretFileLeaseProvider.AcquireLeaseAsync(
                    "token_pin", cancellationToken);
                if (pinLease is null)
                {
                    return Failure(
                        filePath,
                        SigningErrorCode.SIGNING_CREDENTIAL_UNAVAILABLE,
                        "PIN secret provider could not materialize a usable secret-file lease.",
                        "The PIN secret provider did not materialize a usable lease.");
                }

                commandOptions = commandOptions.WithPinSecretFilePath(pinLease.FilePath);
            }

            if (string.IsNullOrWhiteSpace(_options.Pkcs11ConfigPath))
            {
                temporaryConfigPath = Pkcs11JsignConfigurationResolver
                    .CreateTemporaryConfigurationFile(_options);
                commandOptions = commandOptions.WithPkcs11ConfigPath(temporaryConfigPath);
            }

            var processInfo = _commandBuilder.BuildSignProcess(filePath, artifactType, commandOptions);
            var result = await RunProcessAsync(processInfo, cancellationToken);

            if (!result.Success)
            {
                var errorCode = ClassifySigningFailure(result.CombinedOutput);
                return Failure(
                    filePath,
                    errorCode,
                    GetSigningFailureMessage(errorCode),
                    result.CombinedOutput);
            }

            // Sign succeeded with timestamp URL configured
            _lastSignSucceededWithTimestampUrl = !string.IsNullOrEmpty(_options.TimestampUrl);

            return new SigningResult(
                filePath,
                true,
                CertificateThumbprint: _options.CertificateThumbprint,
                TimestampUrl: _options.TimestampUrl);
        }
        catch (OperationCanceledException)
        {
            return Failure(
                filePath,
                SigningErrorCode.OPERATION_CANCELLED,
                "Jsign signing was cancelled.",
                "The signing operation was cancelled.");
        }
        catch (CryptographicException ex)
        {
            return Failure(
                filePath,
                SigningErrorCode.SIGNING_CREDENTIAL_UNAVAILABLE,
                "Signing credential could not be accessed.",
                ex.Message);
        }
        catch (Exception ex)
        {
            return Failure(
                filePath,
                SigningErrorCode.TOOL_EXECUTION_FAILED,
                "Jsign signing command could not be executed.",
                ex.Message);
        }
        finally
        {
            if (pinLease is not null)
            {
                await pinLease.DisposeAsync();
            }

            if (temporaryConfigPath is not null)
            {
                try
                {
                    File.Delete(temporaryConfigPath);
                }
                catch (IOException)
                {
                    // Best-effort cleanup; the file contains no secret material.
                }
                catch (UnauthorizedAccessException)
                {
                    // Best-effort cleanup; do not replace the signing result.
                }
            }
        }
    }

    /// <summary>
    /// Timestamp a previously signed file.
    /// 
    /// Jsign performs timestamping as part of the signing command
    /// (via --tsaurl flag). This method succeeds ONLY if the prior
    /// SignAsync call completed successfully with a timestamp URL
    /// configured. It does NOT fake success — if no prior sign was
    /// executed, it returns an explicit failure.
    /// </summary>
    public Task<TimestampResult> TimestampAsync(string filePath, CancellationToken cancellationToken = default)
    {
        // TimestampAsync can only succeed if a prior SignAsync succeeded
        // with a timestamp URL. If no sign ran, return explicit failure.
        if (!_lastSignSucceededWithTimestampUrl)
        {
            return Task.FromResult(new TimestampResult(
                filePath,
                false,
                "Timestamping was not performed: no prior successful sign command " +
                "with timestamp URL was executed in this process. " +
                "Jsign embeds the timestamp during signing (--tsaurl), so a " +
                "separate timestamp step is not needed when sign succeeds with --tsaurl."));
        }

        // Jsign embeds the timestamp during signing (--tsaurl flag).
        // If the sign command succeeded with --tsaurl, the timestamp
        // is already embedded in the signature. No separate command needed.
        return Task.FromResult(new TimestampResult(filePath, true));
    }

    private static async Task<ProcessResult> RunProcessAsync(
        ProcessStartInfo startInfo, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdErrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;

        return new ProcessResult(
            process.ExitCode == 0,
            stdOut ?? string.Empty,
            stdErr ?? string.Empty);
    }

    private static SigningResult Failure(
        string filePath,
        SigningErrorCode errorCode,
        string message,
        string? detail)
    {
        return new SigningResult(
            filePath,
            false,
            message,
            ErrorCode: errorCode,
            Detail: SensitiveDataSanitizer.SanitizeDiagnosticOutput(detail));
    }

    private static SigningErrorCode ClassifySigningFailure(string output)
    {
        return IsTokenAccessFailure(output)
            ? SigningErrorCode.SIGNING_CREDENTIAL_UNAVAILABLE
            : SigningErrorCode.SIGNING_COMMAND_FAILED;
    }

    private static string GetSigningFailureMessage(SigningErrorCode errorCode) =>
        errorCode == SigningErrorCode.SIGNING_CREDENTIAL_UNAVAILABLE
            ? "Signing credential is unavailable."
            : "Jsign signing command failed.";

    private static bool IsTokenAccessFailure(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;

        return output.Contains("PKCS#11", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("PKCS11", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("CKR_", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("SunPKCS11", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("ProviderException", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("tokenPin", StringComparison.OrdinalIgnoreCase) ||
               output.Contains("--storepass", StringComparison.OrdinalIgnoreCase) ||
               ContainsStandaloneTerm(output, "PIN") ||
               ContainsStandaloneTerm(output, "password");
    }

    private static bool ContainsStandaloneTerm(string value, string term)
    {
        var startIndex = 0;

        while (true)
        {
            var index = value.IndexOf(term, startIndex, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
                return false;

            var isPrefixedByWordCharacter = index > 0 && char.IsLetterOrDigit(value[index - 1]);
            var nextIndex = index + term.Length;
            var isFollowedByWordCharacter = nextIndex < value.Length && char.IsLetterOrDigit(value[nextIndex]);
            if (!isPrefixedByWordCharacter && !isFollowedByWordCharacter)
                return true;

            startIndex = nextIndex;
        }
    }

    private readonly record struct ProcessResult(bool Success, string StdOut, string StdErr)
    {
        public string CombinedOutput => string.IsNullOrWhiteSpace(StdErr)
            ? StdOut
            : $"{StdErr}\n{StdOut}";
    }
}
