using Microsoft.Extensions.DependencyInjection;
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

        Assert.DoesNotContain("PIN", status.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConfiguredButMissingModule_ReturnsNotDetectedAndReportsPinFileState()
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

            var probe = CreateProbe(new JsignOptions
            {
                Pkcs11ModulePath = Path.Combine(root, "missing-pkcs11.so"),
                CertificateThumbprint = "AA:BB",
                PinSecretFilePath = pinPath
            });

            var status = await probe.GetStatusAsync();

            Assert.Equal(HardwareTokenStatus.NotDetected, status.Status);
            Assert.True(status.ModuleConfigured);
            Assert.False(status.ModuleAvailable);
            Assert.True(status.ConfigurationComplete);
            Assert.False(status.TokenDetected);
            Assert.True(status.PinSecretFileConfigured);
            Assert.True(status.PinSecretFileExists);
            Assert.True(status.PinSecretFileReadable);
            Assert.True(status.PinSecretFileOwnerOnly);
            Assert.True(status.PinSecretFileHasContent);

            // New fields — PIN should be configured, tools may be unavailable
            Assert.True(status.PinConfigured);
            Assert.False(status.ToolsReady);
            Assert.False(status.TimestampReachable);

            Assert.DoesNotContain("test-pin", status.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
