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
        if (string.IsNullOrEmpty(_options.ExecutablePath))
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing is not configured: ExecutablePath is not set.");
        }

        if (!File.Exists(_options.ExecutablePath))
        {
            return new SigningResult(
                filePath,
                false,
                $"Jsign executable not found at configured path: {_options.ExecutablePath}.");
        }

        if (string.IsNullOrEmpty(_options.Pkcs11ModulePath) &&
            string.IsNullOrEmpty(_options.Pkcs11ConfigPath))
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing requires a PKCS#11 module path (Pkcs11ModulePath) or " +
                "SunPKCS11 configuration path (Pkcs11ConfigPath) to be configured.");
        }

        if (!string.IsNullOrEmpty(_options.Pkcs11ConfigPath) &&
            !File.Exists(_options.Pkcs11ConfigPath))
        {
            return new SigningResult(
                filePath,
                false,
                $"SunPKCS11 configuration file not found at configured path: {_options.Pkcs11ConfigPath}.");
        }

        if (string.IsNullOrEmpty(_options.CertificateThumbprint))
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing requires certificate thumbprint (CertificateThumbprint) to be configured.");
        }

        if (_secretFileLeaseProvider is null && string.IsNullOrEmpty(_options.PinSecretFilePath))
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing requires a configured secret-file lease provider.");
        }

        if (string.IsNullOrEmpty(_options.TimestampUrl))
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing requires timestamp URL (TimestampUrl) to be configured. Timestamping is mandatory.");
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
                    return new SigningResult(
                        filePath,
                        false,
                        "PIN secret provider could not materialize a usable secret-file lease.");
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
                return new SigningResult(
                    filePath,
                    false,
                    SanitizeProcessOutput(result.CombinedOutput));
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
            return new SigningResult(
                filePath,
                false,
                "Jsign signing was cancelled.");
        }
        catch (CryptographicException)
        {
            return new SigningResult(
                filePath,
                false,
                "Jsign signing could not decrypt the configured PIN secret blob.");
        }
        catch (Exception ex)
        {
            return new SigningResult(
                filePath,
                false,
                $"Jsign signing failed: {SanitizeProcessOutput(ex.Message)}");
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

    /// <summary>
    /// Sanitize process output to remove potentially sensitive information
    /// before returning to callers, audit, or logs.
    /// </summary>
    private static string SanitizeProcessOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return string.Empty;

        // Keep the first line and redact secrets before it can be persisted
        // by any caller as a signing failure or token soft-lock reason.
        var firstLine = output.Trim();
        var idx = firstLine.IndexOfAny(['\r', '\n']);
        if (idx >= 0)
            firstLine = firstLine[..idx];

        firstLine = SensitiveDataSanitizer.Sanitize(firstLine);

        // Limit length to avoid leaking large error dumps
        const int maxLength = 500;
        if (firstLine.Length > maxLength)
            firstLine = firstLine[..maxLength] + "...";

        return firstLine;
    }

    private readonly record struct ProcessResult(bool Success, string StdOut, string StdErr)
    {
        public string CombinedOutput => string.IsNullOrWhiteSpace(StdErr)
            ? StdOut
            : $"{StdErr}\n{StdOut}";
    }
}
