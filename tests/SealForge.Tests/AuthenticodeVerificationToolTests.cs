#pragma warning disable CA1416 // The test is guarded by UnixFact.

using Microsoft.Extensions.Logging.Abstractions;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class AuthenticodeVerificationToolTests : IDisposable
{
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(),
        $"sealforge-authenticode-verifier-{Guid.NewGuid():N}");

    public AuthenticodeVerificationToolTests()
    {
        Directory.CreateDirectory(_tempDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory))
            Directory.Delete(_tempDirectory, recursive: true);
    }

    [UnixFact]
    public async Task VerifyAsync_AuthenticodeSignatureWithTrustedChainAndTimestamp_ReturnsSuccess()
    {
        var artifactPath = await WriteFileAsync("signed.exe", "fixture");
        var trustStorePath = await WriteFileAsync("trusted-ca.pem", "fixture-ca");
        var verifierPath = await WriteExecutableAsync(
            "osslsigncode-success.sh",
            """
            #!/bin/sh
            printf '%s\n' 'Signature verification: ok'
            printf '%s\n' 'Timestamp Server Signature verification: ok'
            """);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = verifierPath,
            DotnetExecutablePath = "/unused/dotnet",
            TrustedCertificateBundlePath = trustStorePath
        }, NullLogger<AuthenticodeVerificationTool>.Instance);

        var result = await tool.VerifyAsync(artifactPath, ArtifactType.Exe, CancellationToken.None);

        Assert.True(result.IsSigned);
    }

    [UnixFact]
    public async Task VerifyAsync_AuthenticodeSignatureWithoutValidTimestamp_ReturnsFailure()
    {
        var artifactPath = await WriteFileAsync("signed.dll", "fixture");
        var trustStorePath = await WriteFileAsync("trusted-ca.pem", "fixture-ca");
        var verifierPath = await WriteExecutableAsync(
            "osslsigncode-missing-timestamp.sh",
            """
            #!/bin/sh
            printf '%s\n' 'Signature verification: ok'
            printf '%s\n' 'Timestamp Server Signature verification: failed'
            """);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = verifierPath,
            DotnetExecutablePath = "/unused/dotnet",
            TrustedCertificateBundlePath = trustStorePath
        }, NullLogger<AuthenticodeVerificationTool>.Instance);

        var result = await tool.VerifyAsync(artifactPath, ArtifactType.Dll, CancellationToken.None);

        Assert.False(result.IsSigned);
        Assert.Contains("timestamp", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task VerifyAsync_AuthenticodeSignatureWithRejectedChain_ReturnsFailure()
    {
        var artifactPath = await WriteFileAsync("signed.msi", "fixture");
        var trustStorePath = await WriteFileAsync("trusted-ca.pem", "fixture-ca");
        var verifierPath = await WriteExecutableAsync(
            "osslsigncode-rejected-chain.sh",
            """
            #!/bin/sh
            printf '%s\n' 'Signature verification: failed'
            printf '%s\n' 'Timestamp Server Signature verification: ok'
            """);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = verifierPath,
            DotnetExecutablePath = "/unused/dotnet",
            TrustedCertificateBundlePath = trustStorePath
        }, NullLogger<AuthenticodeVerificationTool>.Instance);

        var result = await tool.VerifyAsync(artifactPath, ArtifactType.Msi, CancellationToken.None);

        Assert.False(result.IsSigned);
        Assert.Contains("chain", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task VerifyAsync_AuthenticodePassesConfiguredTrustBundleForSignerAndTimestampAuthority()
    {
        var artifactPath = await WriteFileAsync("signed.exe", "fixture");
        var trustStorePath = await WriteFileAsync("trusted-ca.pem", "fixture-ca");
        var argumentsPath = Path.Combine(_tempDirectory, "osslsigncode-arguments.txt");
        var verifierPath = await WriteExecutableAsync(
            "osslsigncode-arguments.sh",
            $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{argumentsPath}"
            printf '%s\n' 'Signature verification: ok'
            printf '%s\n' 'Timestamp Server Signature verification: ok'
            """);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = verifierPath,
            DotnetExecutablePath = "/unused/dotnet",
            TrustedCertificateBundlePath = trustStorePath
        }, NullLogger<AuthenticodeVerificationTool>.Instance);

        var result = await tool.VerifyAsync(artifactPath, ArtifactType.Exe, CancellationToken.None);
        var arguments = await File.ReadAllLinesAsync(argumentsPath);

        Assert.True(result.IsSigned);
        Assert.Equal(
            ["verify", "-in", artifactPath, "-CAfile", trustStorePath, "-TSA-CAfile", trustStorePath],
            arguments);
        Assert.DoesNotContain(arguments, argument =>
            argument.Contains("ignore-timestamp", StringComparison.OrdinalIgnoreCase));
    }

    [UnixFact]
    public async Task VerifyAsync_NuGetPackageUsesDotnetNugetVerifyAll()
    {
        var packagePath = await WriteFileAsync("signed.nupkg", "fixture");
        var trustStorePath = await WriteFileAsync("trusted-ca.pem", "fixture-ca");
        var argumentsPath = Path.Combine(_tempDirectory, "dotnet-arguments.txt");
        var dotnetPath = await WriteExecutableAsync(
            "dotnet-arguments.sh",
            $"""
            #!/bin/sh
            printf '%s\n' "$@" > "{argumentsPath}"
            """);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = "/unused/osslsigncode",
            DotnetExecutablePath = dotnetPath,
            TrustedCertificateBundlePath = trustStorePath
        }, NullLogger<AuthenticodeVerificationTool>.Instance);

        var result = await tool.VerifyAsync(packagePath, ArtifactType.Nupkg, CancellationToken.None);
        var arguments = await File.ReadAllLinesAsync(argumentsPath);

        Assert.True(result.IsSigned);
        Assert.Equal(["nuget", "verify", packagePath, "--all"], arguments);
    }

    private async Task<string> WriteFileAsync(string fileName, string content)
    {
        var path = Path.Combine(_tempDirectory, fileName);
        await File.WriteAllTextAsync(path, content);
        return path;
    }

    private async Task<string> WriteExecutableAsync(string fileName, string content)
    {
        var path = await WriteFileAsync(fileName, content);
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
