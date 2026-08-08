using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SealForge.Application.Dtos;
using SealForge.Application.Interfaces;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class HardwareTokenStatusProbeTests
{
    private static HardwareTokenStatusProbe CreateProbe(
        JsignOptions options,
        ISecretFileLeaseProvider? leaseProvider = null)
    {
        var verificationOptions = new AuthenticodeVerificationOptions();
        var services = new ServiceCollection();
        services.AddHttpClient("TimestampProbe");
        var sp = services.BuildServiceProvider();
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
        return new HardwareTokenStatusProbe(
            options, verificationOptions, httpFactory, scopeFactory,
            leaseProvider ?? CreateEmptyPinStore(),
            new WorkerTokenConfigurationResolver(options, scopeFactory));
    }

    /// <summary>Creates an EncryptedPinStore with no blob — the encrypted
    /// store is the ONLY secret-file lease provider (legacy token_pin file
    /// flow removed).</summary>
    private static ISecretFileLeaseProvider CreateEmptyPinStore()
    {
        var root = Directory.CreateTempSubdirectory("sealforge-probe-pin-");
        return new EncryptedPinStore(new EncryptedPinStoreOptions
        {
            BlobPath = Path.Combine(root.FullName, "pin", "encrypted-pin.blob"),
            LeaseDirectory = Path.Combine(root.FullName, "leases")
        });
    }

    [Fact]
    public async Task MissingModuleConfiguration_DoesNotLeakSecrets()
    {
        var probe = CreateProbe(new JsignOptions
        {
            Pkcs11ModulePath = null,
            CertificateThumbprint = null
        });

        var status = await probe.GetStatusAsync();

        // No configured path: the probe falls back to the OpenSC module bundled
        // in the worker image. The strict "not configured" contract fixture
        // applies only when NO OpenSC library exists on the host at all;
        // otherwise the module is resolved and the remaining assertions below
        // still guard the no-secret-leak contract.
        if (!status.ModuleConfigured)
        {
            AssertMatchesNotConfiguredContractFixture(status);
        }

        Assert.False(status.ConfigurationComplete);
        Assert.False(status.TokenDetected);
        Assert.Empty(status.TokenCertificateThumbprints);
        // The encrypted PIN store is always "configured" (fixed blob path);
        // an absent blob reports Exists=false / HasContent=false / not ready.
        Assert.True(status.PinSecretFileConfigured);
        Assert.False(status.PinSecretFileExists);
        Assert.False(status.PinConfigured);

        Assert.False(status.ToolsReady);
        Assert.False(status.TimestampReachable);
        Assert.NotNull(status.Tools);
        Assert.False(status.Tools.JsignAvailable);
        Assert.False(status.Tools.VerificationAvailable);
        Assert.Null(status.SigningCertificate);
        Assert.NotNull(status.LockedInstances);
        Assert.Empty(status.LockedInstances);

        Assert.DoesNotContain("PIN", status.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolveConfiguredModulePath_PrefersConfiguredPathOverDefault()
    {
        Assert.Equal(
            "/custom/vendor/module.so",
            Pkcs11TokenSlotScanner.ResolveConfiguredModulePath("/custom/vendor/module.so"));
        Assert.Equal(
            "/custom/vendor/module.so",
            Pkcs11TokenSlotScanner.ResolveConfiguredModulePath("  /custom/vendor/module.so  "));
    }

    [Fact]
    public void ResolveConfiguredModulePath_FallsBackToBundledOpenScWhenUnset()
    {
        // OpenSC is bundled in the worker image; on this host the resolved
        // path must either be a real file or null (no OpenSC installed).
        var resolved = Pkcs11TokenSlotScanner.ResolveConfiguredModulePath(null);
        Assert.True(
            resolved is null || File.Exists(resolved),
            $"Resolved default module path must exist when non-null (got: {resolved})");
    }

    [Fact]
    public async Task ConfiguredButMissingModule_ReturnsUnavailableAndReportsPinStoreState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sealforge-token-status-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var modulePath = Path.Combine(root, "missing-pkcs11.so");
            // Encrypted store WITH a provisioned blob → PIN configured=true,
            // independent of the (missing) module.
            var store = new EncryptedPinStore(new EncryptedPinStoreOptions
            {
                BlobPath = Path.Combine(root, "pin", "encrypted-pin.blob"),
                LeaseDirectory = Path.Combine(root, "leases")
            });
            await store.StoreEncryptedBlobAsync(Encrypt(store.PublicKey, "test-pin"));

            var probe = CreateProbe(new JsignOptions
            {
                Pkcs11ModulePath = modulePath,
                CertificateThumbprint = "AA:BB"
            }, store);

            var status = await probe.GetStatusAsync();

            Assert.Equal(HardwareTokenStatus.Unavailable, status.Status);
            Assert.True(status.ModuleConfigured);
            Assert.False(status.ModuleAvailable);
            Assert.True(status.ConfigurationComplete);
            Assert.False(status.TokenDetected);
            Assert.True(status.PinSecretFileConfigured);
            Assert.True(status.PinSecretFileExists);
            Assert.True(status.PinSecretFileReadable);
            Assert.True(status.PinSecretFileOwnerOnly);
            Assert.True(status.PinSecretFileHasContent);
            Assert.Equal(Pkcs11ModuleState.Missing, status.Pkcs11Module?.State);
            Assert.Equal(Pkcs11ModuleFailureCode.FileNotFound, status.Pkcs11Module?.FailureCode);
            Assert.Equal(HardwareTokenState.NotQueried, status.Token?.State);
            Assert.True(status.CertificateThumbprintConfigured);
            Assert.Equal(SigningReadinessState.Blocked, status.SigningReadiness?.State);
            Assert.Equal("PKCS11_MODULE_MISSING_UNLOADABLE", status.SigningReadiness?.ReasonCode);

            // New fields — PIN should be configured, tools may be unavailable
            Assert.True(status.PinConfigured);
            Assert.False(status.ToolsReady);
            Assert.False(status.TimestampReachable);

            Assert.DoesNotContain("test-pin", status.Message, StringComparison.OrdinalIgnoreCase);
            // The PKCS#11 module path is intentionally surfaced for the
            // read-only health display (deploy-time setting); the PIN blob
            // path and PIN value must never leak.
            var json = JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.Contains(modulePath, json, StringComparison.Ordinal);
            Assert.DoesNotContain("test-pin", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("encrypted-pin.blob", json, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InvalidModuleBinary_ReturnsSanitizedInvalidBinaryClassification()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sealforge-token-status-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var modulePath = Path.Combine(root, "not-a-pkcs11-module.so");

        try
        {
            await File.WriteAllTextAsync(modulePath, "not an ELF library");
            var probe = CreateProbe(new JsignOptions
            {
                Pkcs11ModulePath = modulePath,
                CertificateThumbprint = "AA:BB",
                PinSecretFilePath = null
            });

            var status = await probe.GetStatusAsync();

            Assert.Equal(HardwareTokenStatus.Unavailable, status.Status);
            Assert.Equal(Pkcs11ModuleState.PresentButNotLoadable, status.Pkcs11Module?.State);
            Assert.Equal(Pkcs11ModuleFailureCode.InvalidBinary, status.Pkcs11Module?.FailureCode);
            Assert.Equal(HardwareTokenState.NotQueried, status.Token?.State);
            Assert.Equal("PKCS11_MODULE_MISSING_UNLOADABLE", status.SigningReadiness?.ReasonCode);

            // The module path is intentionally surfaced for the read-only
            // health display (deploy-time setting) — the sanitization
            // contract covers secrets (PIN), not the module library path.
            var json = JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            // Same contract as the missing-module test: module path is
            // surfaced for the read-only health display, secrets never leak.
            Assert.Contains(modulePath, json, StringComparison.Ordinal);
            Assert.DoesNotContain("test-pin", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void AssertMatchesNotConfiguredContractFixture(
        HardwareTokenStatusResponse status)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var actual = JsonNode.Parse(JsonSerializer.Serialize(status, options))!.AsObject();
        var expected = JsonNode.Parse(File.ReadAllText(FindRepoFile(
            "tests", "SealForge.Tests", "Fixtures", "hardware-token-status-not-configured.json")))!.AsObject();

        actual.Remove("checkedAtUtc");
        expected.Remove("checkedAtUtc");
        // Swap activity is host-environment dependent (CI runners often have
        // swap enabled); it is not part of the contract fixture.
        actual.Remove("swapActive");
        expected.Remove("swapActive");

        Assert.Equal(expected.ToJsonString(), actual.ToJsonString());
    }

    private static string FindRepoFile(params string[] parts)
    {
        var root = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", ".."));
        return Path.Combine(new[] { root }.Concat(parts).ToArray());
    }

    private static EncryptedPinBlob Encrypt(PinPublicKeyResponse publicKey, string pin)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(
            Convert.FromBase64String(publicKey.PublicKeySpkiBase64),
            out _);

        var aesKey = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plaintext = Encoding.UTF8.GetBytes(pin);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        try
        {
            using var aes = new AesGcm(aesKey, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
            var authenticatedCiphertext = new byte[ciphertext.Length + tag.Length];
            Buffer.BlockCopy(ciphertext, 0, authenticatedCiphertext, 0, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, authenticatedCiphertext, ciphertext.Length, tag.Length);
            return new EncryptedPinBlob(
                publicKey.KeyId,
                Convert.ToBase64String(rsa.Encrypt(aesKey, RSAEncryptionPadding.OaepSHA256)),
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(authenticatedCiphertext));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(aesKey);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(plaintext);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
        }
    }
}
