using System.Runtime.Versioning;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

/// <summary>Unit tests for the verifier's authorized-leaf boundary, not real signatures.</summary>
[SupportedOSPlatform("linux")]
public sealed class AuthorizedSignerVerificationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sealforge-authorized-signer-" + Guid.NewGuid().ToString("N"));
    private const string Fingerprint = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    public AuthorizedSignerVerificationTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Authenticode_RequiresExactPermissionLeafHash()
    {
        var artifact = Path.Combine(_root, "sample.exe");
        var ca = Path.Combine(_root, "ca.pem");
        var executable = Path.Combine(_root, "verify");
        await File.WriteAllTextAsync(artifact, "unit test artifact");
        await File.WriteAllTextAsync(ca, "unit test trust bundle");
        await File.WriteAllTextAsync(executable, """
            #!/bin/sh
            found=no
            while [ "$#" -gt 0 ]; do
              if [ "$1" = "-require-leaf-hash" ]; then
                shift
                [ "$1" = "sha256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" ] || exit 12
                found=yes
              fi
              shift
            done
            [ "$found" = yes ] || exit 11
            printf 'Signature verification: ok\nTimestamp Server Signature verification: ok\n'
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = executable,
            TrustedCertificateBundlePath = ca
        });
        var result = await tool.VerifyAsync(artifact, ArtifactType.Exe, Fingerprint, CancellationToken.None);
        Assert.True(result.IsSigned, result.Detail ?? result.Message);
    }

    [Fact]
    public async Task Nuget_RequiresExactPermissionCertificateFingerprint()
    {
        var artifact = Path.Combine(_root, "sample.nupkg");
        var ca = Path.Combine(_root, "ca.pem");
        var executable = Path.Combine(_root, "dotnet-verify");
        await File.WriteAllTextAsync(artifact, "unit test package");
        await File.WriteAllTextAsync(ca, "unit test trust bundle");
        await File.WriteAllTextAsync(executable, """
            #!/bin/sh
            found=no
            while [ "$#" -gt 0 ]; do
              if [ "$1" = "--certificate-fingerprint" ]; then
                shift
                [ "$1" = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" ] || exit 12
                found=yes
              fi
              shift
            done
            [ "$found" = yes ] || exit 11
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            DotnetExecutablePath = executable,
            TrustedCertificateBundlePath = ca
        });
        Assert.True((await tool.VerifyAsync(artifact, ArtifactType.Nupkg, Fingerprint, CancellationToken.None)).IsSigned);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA::")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA ")]
    public async Task MalformedExpectedIdentity_IsDeniedBeforeCommand(string expected)
    {
        var artifact = Path.Combine(_root, "sample.exe");
        var marker = Path.Combine(_root, "executed");
        var ca = Path.Combine(_root, "ca.pem");
        var executable = Path.Combine(_root, "verify-malformed");
        await File.WriteAllTextAsync(artifact, "unit test artifact");
        await File.WriteAllTextAsync(ca, "unit test trust bundle");
        await File.WriteAllTextAsync(executable, $"#!/bin/sh\ntouch '{marker}'\nexit 0\n");
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = executable,
            TrustedCertificateBundlePath = ca
        });
        var result = await tool.VerifyAsync(artifact, ArtifactType.Exe, expected, CancellationToken.None);
        Assert.False(result.IsSigned);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task NestedSignerFailureOutput_IsDeniedEvenWhenCommandExitsZero()
    {
        var artifact = Path.Combine(_root, "nested.exe");
        var ca = Path.Combine(_root, "ca.pem");
        var executable = Path.Combine(_root, "verify-nested");
        await File.WriteAllTextAsync(artifact, "unit test artifact");
        await File.WriteAllTextAsync(ca, "unit test trust bundle");
        await File.WriteAllTextAsync(executable, """
            #!/bin/sh
            printf 'Leaf hash match: ok\nSignature verification: ok\nTimestamp Server Signature verification: ok\n'
            printf 'Leaf hash match: failed\nSignature verification: failed\nNumber of verified signatures: 2\n'
            exit 0
            """);
        File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var tool = new AuthenticodeVerificationTool(new AuthenticodeVerificationOptions
        {
            OsslsigncodeExecutablePath = executable,
            TrustedCertificateBundlePath = ca
        });
        var result = await tool.VerifyAsync(artifact, ArtifactType.Exe, Fingerprint, CancellationToken.None);
        Assert.False(result.IsSigned);
        Assert.Equal(SigningErrorCode.CHAIN_BROKEN, result.ErrorCode);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
