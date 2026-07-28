#pragma warning disable CA1416 // SetUnixFileMode is guarded by [UnixFact]

using System.Diagnostics;
using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Infrastructure.Scanners;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public class NoOpScannerTests
{
    [Fact]
    public async Task NoOpScanner_ScanAsync_ReturnsSkipped()
    {
        var scanner = new NoOpScanner();
        var result = await scanner.ScanAsync("/path/to/file.exe");

        Assert.Equal(ScannerStatus.Skipped, result.Status);
    }

    [Fact]
    public async Task NoOpScanner_ScanAsync_NeverReturnsClean()
    {
        var scanner = new NoOpScanner();
        var result = await scanner.ScanAsync("/path/to/file.dll");

        Assert.NotEqual(ScannerStatus.Clean, result.Status);
    }
}

public class JsignSigningToolTests
{
    private static JsignOptions DefaultOptions => new()
    {
        ExecutablePath = "/usr/local/bin/jsign",
        Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
        CertificateThumbprint = "ABC123DEF456",
        PinSecretFilePath = "/run/secrets/token_pin",
        TimestampUrl = "http://timestamp.digicert.com"
    };

    [Fact]
    public void JsignSigningTool_SupportedArtifacts_IncludesAllV1Capabilities()
    {
        var tool = new JsignSigningTool(DefaultOptions, new JsignCommandBuilder());
        var expected = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;

        Assert.Equal(expected, tool.SupportedArtifacts);
    }

    [Fact]
    public void JsignSigningTool_SupportedArtifacts_DoesNotIncludeExtraTypes()
    {
        var tool = new JsignSigningTool(DefaultOptions, new JsignCommandBuilder());

        // V1 only supports these four artifact types
        var v1Only = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;
        var extra = tool.SupportedArtifacts & ~v1Only;

        Assert.Equal((ArtifactType)0, extra);
    }

    [Fact]
    public async Task JsignSigningTool_PassesArtifactTypeToCommandBuilder()
    {
        // Arrange — use a spy builder that records the artifact type
        var spy = new SpyCommandBuilder();
        // Use an executable path that actually exists so validation passes
        var options = new JsignOptions
        {
            ExecutablePath = "/bin/ls",
            Pkcs11ModulePath = "/usr/lib/pkcs11/libeToken.so",
            CertificateThumbprint = "ABC123DEF456",
            PinSecretFilePath = "/run/secrets/token_pin",
            TimestampUrl = "http://timestamp.digicert.com"
        };
        var tool = new JsignSigningTool(options, spy);

        // Act — sign with a non-Exe artifact type
        // The spy returns a no-op process so the tool won't actually run Jsign
        await tool.SignAsync("test.dll", ArtifactType.Dll, CancellationToken.None);

        // Assert — the spy should have received ArtifactType.Dll, not Exe
        Assert.NotNull(spy.LastArtifactType);
        Assert.Equal(ArtifactType.Dll, spy.LastArtifactType.Value);
    }

    /// <summary>
    /// Spy that records the last artifact type passed to BuildSignProcess.
    /// </summary>
    private class SpyCommandBuilder : JsignCommandBuilder
    {
        public ArtifactType? LastArtifactType { get; private set; }

        public override ProcessStartInfo BuildSignProcess(string filePath, ArtifactType artifactType, JsignOptions options)
        {
            LastArtifactType = artifactType;
            // Return a minimal ProcessStartInfo — the test won't actually run it
            return new ProcessStartInfo
            {
                FileName = "/bin/false",
                Arguments = "",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
    }
}

public class AuthenticodeVerificationToolCapabilityTests
{
    private static AuthenticodeVerificationOptions DefaultOptions => new()
    {
        OsslsigncodeExecutablePath = "/usr/bin/osslsigncode",
        DotnetExecutablePath = "/usr/bin/dotnet",
        TrustedCertificateBundlePath = "/etc/ssl/certs/ca-certificates.crt"
    };

    [Fact]
    public void AuthenticodeVerificationTool_SupportedArtifacts_IncludesAllV1Capabilities()
    {
        var tool = new AuthenticodeVerificationTool(DefaultOptions);
        var expected = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;

        Assert.Equal(expected, tool.SupportedArtifacts);
    }

    [Fact]
    public void AuthenticodeVerificationTool_SupportedArtifacts_DoesNotIncludeExtraTypes()
    {
        var tool = new AuthenticodeVerificationTool(DefaultOptions);

        var v1Only = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;
        var extra = tool.SupportedArtifacts & ~v1Only;

        Assert.Equal((ArtifactType)0, extra);
    }
}

public class PlainFileSecretProviderTests
{
    [Fact]
    public async Task GetSecretAsync_FileNotFound_ReturnsFailure()
    {
        var provider = new PlainFileSecretProvider("/nonexistent");
        var result = await provider.GetSecretAsync("missing.txt");

        Assert.False(result.Success);
        Assert.Contains("not found", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [UnixFact]
    public async Task GetSecretAsync_GroupReadableFile_ReturnsFailure()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "secret.txt");
            await File.WriteAllTextAsync(filePath, "my-secret-pin");

            // Set group-readable permissions (0640-like: owner rw, group r)
            File.SetUnixFileMode(filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);

            var provider = new PlainFileSecretProvider(tempDir);
            var result = await provider.GetSecretAsync("secret.txt");

            Assert.False(result.Success);
            Assert.Contains("permission", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [UnixFact]
    public async Task GetSecretAsync_OtherReadableFile_ReturnsFailure()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "secret.txt");
            await File.WriteAllTextAsync(filePath, "my-secret-pin");

            // Set other-readable permissions (0644-like)
            File.SetUnixFileMode(filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.OtherRead);

            var provider = new PlainFileSecretProvider(tempDir);
            var result = await provider.GetSecretAsync("secret.txt");

            Assert.False(result.Success);
            Assert.Contains("permission", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [UnixFact]
    public async Task GetSecretAsync_StrictOwnerOnlyFile_ReturnsSecret()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "secret.txt");
            await File.WriteAllTextAsync(filePath, "my-secret-pin");

            // Strict owner-only permissions (0600)
            File.SetUnixFileMode(filePath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var provider = new PlainFileSecretProvider(tempDir);
            var result = await provider.GetSecretAsync("secret.txt");

            Assert.True(result.Success);
            Assert.Equal("my-secret-pin", result.Secret);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetSecretAsync_TrimsTrailingNewline()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        try
        {
            var filePath = Path.Combine(tempDir, "secret.txt");
            await File.WriteAllTextAsync(filePath, "my-secret-pin\n");

            // Non-Unix: just read; Unix: set strict perms
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
                RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                File.SetUnixFileMode(filePath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var provider = new PlainFileSecretProvider(tempDir);
            var result = await provider.GetSecretAsync("secret.txt");

            Assert.True(result.Success);
            Assert.Equal("my-secret-pin", result.Secret);
            Assert.DoesNotContain("\n", result.Secret);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}

public class Pkcs11KeyAccessProviderTests
{
    private static Pkcs11KeyAccessProvider CreateProvider(
        string? modulePath = "/missing/pkcs11-module.so",
        string? pinSecretFilePath = "/missing/token-pin") =>
        new(new JsignOptions
        {
            Pkcs11ModulePath = modulePath,
            PinSecretFilePath = pinSecretFilePath
        });

    [Fact]
    public async Task SelectKeyAsync_SubjectContainsSelector_ReturnsFailure()
    {
        var provider = CreateProvider();
        var selector = new KeySelector.SubjectContainsSelector("CN=Test");

        var result = await provider.SelectKeyAsync(selector);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task SelectKeyAsync_SubjectContainsSelector_MessageContainsRejectionReason()
    {
        var provider = CreateProvider();
        var selector = new KeySelector.SubjectContainsSelector("CN=Test");

        var result = await provider.SelectKeyAsync(selector);

        Assert.False(result.Success);
        Assert.Contains("thumbprint", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SelectKeyAsync_ThumbprintSelector_WhenModuleIsUnavailable_ReturnsFailure()
    {
        var provider = CreateProvider();
        var selector = new KeySelector.ThumbprintSelector("ABC123");

        var result = await provider.SelectKeyAsync(selector);

        Assert.False(result.Success);
        Assert.Contains("module", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SelectKeyAsync_ThumbprintSelector_WhenPinFileIsUnavailable_ReturnsFailure()
    {
        var provider = CreateProvider(
            modulePath: typeof(Pkcs11KeyAccessProvider).Assembly.Location,
            pinSecretFilePath: "/missing/token-pin");
        var selector = new KeySelector.ThumbprintSelector("thumbprint-value-42");

        var result = await provider.SelectKeyAsync(selector);

        Assert.False(result.Success);
        Assert.Contains("PIN", result.Message, StringComparison.OrdinalIgnoreCase);
    }
}
