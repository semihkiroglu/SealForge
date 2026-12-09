using System.IO.Compression;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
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
            TrustedCertificateBundlePath = ca,
            TimestampCertificateBundlePath = ca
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
        await WriteTimestampedPackageAsync(artifact);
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
            TrustedCertificateBundlePath = ca,
            TimestampCertificateBundlePath = ca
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
            TrustedCertificateBundlePath = ca,
            TimestampCertificateBundlePath = ca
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
            TrustedCertificateBundlePath = ca,
            TimestampCertificateBundlePath = ca
        });
        var result = await tool.VerifyAsync(artifact, ArtifactType.Exe, Fingerprint, CancellationToken.None);
        Assert.False(result.IsSigned);
        Assert.Equal(SigningErrorCode.CHAIN_BROKEN, result.ErrorCode);
    }

    private static async Task WriteTimestampedPackageAsync(string path)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=SealForge Test Signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
        var cms = new SignedCms(new ContentInfo(new byte[] { 0x01 }));
        var signer = new CmsSigner(certificate);
        signer.UnsignedAttributes.Add(new AsnEncodedData(
            new Oid("1.2.840.113549.1.9.16.2.14", "RFC 3161 timestamp"),
            new byte[] { 0x05, 0x00 }));
        cms.ComputeSignature(signer);

        await using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = archive.CreateEntry(".signature.p7s");
        await using var entryStream = entry.Open();
        await entryStream.WriteAsync(cms.Encode());
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
