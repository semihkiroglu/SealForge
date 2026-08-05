using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Domain.Security;

namespace SealForge.Worker.Jsign;

/// <summary>
/// Fail-closed verification for the artifact formats supported by the signing
/// pipeline. EXE, DLL, and MSI use osslsigncode to validate the Authenticode
/// signature, signer chain, and timestamp-authority chain. NUPKG uses
/// <c>dotnet nuget verify --all</c> to validate the package signature and its
/// certificate chain using the operating-system trust store.
/// </summary>
public sealed class AuthenticodeVerificationTool : IVerificationTool
{
    private static readonly ArtifactType SupportedArtifactTypes =
        ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;

    private readonly AuthenticodeVerificationOptions _options;
    private readonly ILogger<AuthenticodeVerificationTool> _logger;

    public AuthenticodeVerificationTool(
        AuthenticodeVerificationOptions options,
        ILogger<AuthenticodeVerificationTool> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ArtifactType SupportedArtifacts => SupportedArtifactTypes;

    public async Task<VerificationResult> VerifyAsync(
        string filePath,
        ArtifactType artifactType,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new VerificationResult(filePath, false, "Artifact verification input file was not found.");
        }

        if ((SupportedArtifacts & artifactType) != artifactType || !IsSingleArtifactType(artifactType))
        {
            return new VerificationResult(filePath, false, "Artifact type is not supported for signature verification.");
        }

        if (string.IsNullOrWhiteSpace(_options.TrustedCertificateBundlePath) ||
            !File.Exists(_options.TrustedCertificateBundlePath))
        {
            return new VerificationResult(
                filePath,
                false,
                "Artifact verification trust bundle is not configured or is unavailable.");
        }

        try
        {
            return artifactType switch
            {
                ArtifactType.Exe or ArtifactType.Dll or ArtifactType.Msi =>
                    await VerifyAuthenticodeAsync(filePath, cancellationToken),
                ArtifactType.Nupkg =>
                    await VerifyNuGetPackageAsync(filePath, cancellationToken),
                _ => new VerificationResult(filePath, false, "Artifact type is not supported for signature verification.")
            };
        }
        catch (OperationCanceledException)
        {
            return new VerificationResult(filePath, false, "Artifact verification was cancelled.");
        }
        catch (Exception ex)
        {
            return new VerificationResult(
                filePath,
                false,
                $"Artifact verification command failed: {SanitizeProcessOutput(ex.Message)}");
        }
    }

    private async Task<VerificationResult> VerifyAuthenticodeAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.OsslsigncodeExecutablePath) ||
            !File.Exists(_options.OsslsigncodeExecutablePath))
        {
            return new VerificationResult(
                filePath,
                false,
                "Authenticode verification tool is not configured or is unavailable.");
        }

        var startInfo = CreateProcessStartInfo(_options.OsslsigncodeExecutablePath);
        startInfo.ArgumentList.Add("verify");
        startInfo.ArgumentList.Add("-in");
        startInfo.ArgumentList.Add(filePath);
        startInfo.ArgumentList.Add("-CAfile");
        startInfo.ArgumentList.Add(_options.TrustedCertificateBundlePath!);
        startInfo.ArgumentList.Add("-TSA-CAfile");
        startInfo.ArgumentList.Add(_options.TrustedCertificateBundlePath!);

        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (!result.Success)
        {
            _logger.LogWarning(
                "Authenticode verification command failed (exit code non-zero) for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
            return new VerificationResult(
                filePath,
                false,
                $"Authenticode verification command failed: {SanitizeProcessOutput(result.CombinedOutput)}");
        }

        if (HasVerificationStatus(result.CombinedOutput, "Signature verification", "failed"))
        {
            _logger.LogWarning(
                "Authenticode signer certificate-chain verification failed for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
            return new VerificationResult(filePath, false, "Authenticode signer certificate-chain verification failed.");
        }

        if (!HasVerificationStatus(result.CombinedOutput, "Signature verification", "ok"))
        {
            _logger.LogWarning(
                "Authenticode signer certificate-chain verification did not succeed for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
            return new VerificationResult(
                filePath,
                false,
                "Authenticode signer certificate-chain verification did not succeed.");
        }

        if (HasVerificationStatus(
                result.CombinedOutput,
                "Timestamp Server Signature verification",
                "failed"))
        {
            _logger.LogWarning(
                "Authenticode timestamp verification failed for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
            return new VerificationResult(filePath, false, "Authenticode timestamp verification failed.");
        }

        if (!HasVerificationStatus(
                result.CombinedOutput,
                "Timestamp Server Signature verification",
                "ok"))
        {
            _logger.LogWarning(
                "Authenticode timestamp verification did not succeed for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
            return new VerificationResult(
                filePath,
                false,
                "Authenticode timestamp verification did not succeed.");
        }

        return new VerificationResult(
            filePath,
            true,
            "Authenticode signer certificate-chain and timestamp verification succeeded.");
    }

    private async Task<VerificationResult> VerifyNuGetPackageAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.DotnetExecutablePath) ||
            !File.Exists(_options.DotnetExecutablePath))
        {
            return new VerificationResult(
                filePath,
                false,
                "NuGet package verification tool is not configured or is unavailable.");
        }

        var startInfo = CreateProcessStartInfo(_options.DotnetExecutablePath);
        startInfo.ArgumentList.Add("nuget");
        startInfo.ArgumentList.Add("verify");
        startInfo.ArgumentList.Add(filePath);
        startInfo.ArgumentList.Add("--all");

        var result = await RunProcessAsync(startInfo, cancellationToken);
        if (!result.Success)
        {
            _logger.LogWarning(
                "NuGet package verification command failed for {FilePath}: {Detail}",
                filePath,
                SanitizeProcessOutputForLogging(result.CombinedOutput));
        }
        return result.Success
            ? new VerificationResult(
                filePath,
                true,
                "NuGet package signature and certificate-chain verification succeeded.")
            : new VerificationResult(
                filePath,
                false,
                $"NuGet package verification command failed: {SanitizeProcessOutput(result.CombinedOutput)}");
    }

    private static ProcessStartInfo CreateProcessStartInfo(string executablePath) => new()
    {
        FileName = executablePath,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true
    };

    private static async Task<ProcessResult> RunProcessAsync(
        ProcessStartInfo startInfo,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        return new ProcessResult(
            process.ExitCode == 0,
            await standardOutputTask,
            await standardErrorTask);
    }

    private static bool IsSingleArtifactType(ArtifactType artifactType) =>
        artifactType is ArtifactType.Exe or ArtifactType.Dll or ArtifactType.Msi or ArtifactType.Nupkg;

    private static bool HasVerificationStatus(string output, string verificationName, string status)
    {
        var expected = $"{verificationName}: {status}";
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase));
    }

    private static string SanitizeProcessOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return "No diagnostic output was provided.";

        var firstLine = output.Trim();
        var lineBreak = firstLine.IndexOfAny(['\r', '\n']);
        if (lineBreak >= 0)
            firstLine = firstLine[..lineBreak];

        firstLine = SensitiveDataSanitizer.Sanitize(firstLine);
        const int maxLength = 240;
        return firstLine.Length > maxLength
            ? firstLine[..maxLength] + "..."
            : firstLine;
    }

    /// <summary>
    /// Sanitizes the full process output for structured L3 worker logging.
    /// Unlike <see cref="SanitizeProcessOutput"/> (which returns only the first
    /// line for the public API), this preserves all lines so operators can
    /// diagnose verification failures without exposing sensitive data.
    /// </summary>
    private static string SanitizeProcessOutputForLogging(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return "No diagnostic output was provided.";

        var sanitized = SensitiveDataSanitizer.Sanitize(output.Trim());
        const int maxLength = 2000;
        return sanitized.Length > maxLength
            ? sanitized[..maxLength] + "..."
            : sanitized;
    }

    private readonly record struct ProcessResult(bool Success, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => $"{StandardOutput}\n{StandardError}";
    }
}
