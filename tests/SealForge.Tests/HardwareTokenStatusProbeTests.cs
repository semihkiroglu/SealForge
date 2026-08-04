using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Text.Json.Nodes;
using SealForge.Application.Dtos;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class HardwareTokenStatusProbeTests
{
    private static HardwareTokenStatusProbe CreateProbe(JsignOptions options)
    {
        var verificationOptions = new AuthenticodeVerificationOptions();
        var services = new ServiceCollection();
        services.AddHttpClient("TimestampProbe");
        var sp = services.BuildServiceProvider();
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var scopeFactory = sp.GetRequiredService<IServiceScopeFactory>();
        return new HardwareTokenStatusProbe(options, verificationOptions, httpFactory, scopeFactory);
    }

    [Fact]
    public async Task MissingModuleConfiguration_ReturnsNotConfiguredWithoutSecrets()
    {
        var probe = CreateProbe(new JsignOptions
        {
            Pkcs11ModulePath = null,
            CertificateThumbprint = null,
            PinSecretFilePath = null
        });

        var status = await probe.GetStatusAsync();

        Assert.Equal(HardwareTokenStatus.NotConfigured, status.Status);
        Assert.False(status.ModuleConfigured);
        Assert.False(status.ConfigurationComplete);
        Assert.False(status.TokenDetected);
        Assert.Empty(status.TokenCertificateThumbprints);
        Assert.False(status.PinSecretFileConfigured);

        // New fields — all should default to false/empty when unconfigured
        Assert.False(status.PinConfigured);
        Assert.False(status.ToolsReady);
        Assert.False(status.TimestampReachable);
        Assert.NotNull(status.Tools);
        Assert.False(status.Tools.JsignAvailable);
        Assert.False(status.Tools.VerificationAvailable);
        Assert.Null(status.SigningCertificate);
        Assert.NotNull(status.LockedInstances);
        Assert.Empty(status.LockedInstances);

        AssertMatchesNotConfiguredContractFixture(status);

        Assert.DoesNotContain("PIN", status.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConfiguredButMissingModule_ReturnsUnavailableAndReportsPinFileState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"sealforge-token-status-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var pinPath = Path.Combine(root, "token_pin");

        try
        {
            await File.WriteAllTextAsync(pinPath, "test-pin");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                File.SetUnixFileMode(pinPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var modulePath = Path.Combine(root, "missing-pkcs11.so");
            var probe = CreateProbe(new JsignOptions
            {
                Pkcs11ModulePath = modulePath,
                CertificateThumbprint = "AA:BB",
                PinSecretFilePath = pinPath
            });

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
            // read-only health display (deploy-time setting); the PIN file
            // path and PIN value must never leak.
            var json = JsonSerializer.Serialize(status, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            // Module path is a deploy-time setting surfaced for the read-only
            // health display — it is not a secret. PIN path and value must
            // never leak (E-CLEANUP contract).
            Assert.Contains(modulePath, json, StringComparison.Ordinal);
            Assert.DoesNotContain(pinPath, json, StringComparison.Ordinal);
            Assert.DoesNotContain("test-pin", json, StringComparison.OrdinalIgnoreCase);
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
}
