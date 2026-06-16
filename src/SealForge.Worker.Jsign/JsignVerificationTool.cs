using System.Diagnostics;
using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;

namespace SealForge.Worker.Jsign;

/// <summary>
/// V1 verification tool using Jsign.
///
/// Invokes `jsign --verify {file}` and returns the actual process result.
/// Does NOT fake success when Jsign is unavailable or verification fails.
/// Process stdout/stderr is sanitized before returning messages.
/// </summary>
public class JsignVerificationTool : IVerificationTool
{
    private readonly JsignOptions _options;
    private readonly JsignCommandBuilder _commandBuilder;

    public JsignVerificationTool(JsignOptions options, JsignCommandBuilder commandBuilder)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _commandBuilder = commandBuilder ?? throw new ArgumentNullException(nameof(commandBuilder));
    }

    /// <summary>
    /// V1 supported artifact types: .exe, .dll, .msi, .nupkg.
    /// </summary>
    public ArtifactType SupportedArtifacts =>
        ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;

    /// <summary>
    /// Verify a file's digital signature using Jsign.
    /// Returns failure if Jsign executable is missing or not configured.
    /// Returns failure if the Jsign verify command fails (non-zero exit code).
    /// Does NOT fake success.
    /// </summary>
    public async Task<VerificationResult> VerifyAsync(string filePath, CancellationToken cancellationToken = default)
    {
        // Validate configuration
        if (string.IsNullOrEmpty(_options.ExecutablePath))
        {
            return new VerificationResult(
                filePath,
                false,
                "Jsign verification is not configured: ExecutablePath is not set.");
        }

        if (!File.Exists(_options.ExecutablePath))
        {
            return new VerificationResult(
                filePath,
                false,
                $"Jsign executable not found at configured path: {_options.ExecutablePath}.");
        }

        try
        {
            var processInfo = _commandBuilder.BuildVerifyProcess(filePath, _options);
            var result = await RunProcessAsync(processInfo, cancellationToken);

            if (!result.Success)
            {
                return new VerificationResult(
                    filePath,
                    false,
                    SanitizeProcessOutput(result.StdErr));
            }

            return new VerificationResult(filePath, true, SanitizeProcessOutput(result.StdOut));
        }
        catch (OperationCanceledException)
        {
            return new VerificationResult(
                filePath,
                false,
                "Jsign verification was cancelled.");
        }
        catch (Exception ex)
        {
            return new VerificationResult(
                filePath,
                false,
                $"Jsign verification failed: {SanitizeProcessOutput(ex.Message)}");
        }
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

        var firstLine = output.Trim();
        var idx = firstLine.IndexOfAny(['\r', '\n']);
        if (idx >= 0)
            firstLine = firstLine[..idx];

        const int maxLength = 500;
        if (firstLine.Length > maxLength)
            firstLine = firstLine[..maxLength] + "...";

        return firstLine;
    }

    private readonly record struct ProcessResult(bool Success, string StdOut, string StdErr);
}
