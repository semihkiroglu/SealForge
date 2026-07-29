using SealForge.Application.Dtos;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public sealed class HardwareTokenStatusProbeTests
{
    [Fact]
    public async Task MissingModuleConfiguration_ReturnsNotConfiguredWithoutSecrets()
    {
        var probe = new HardwareTokenStatusProbe(new JsignOptions
        {
            Pkcs11ModulePath = null,
            CertificateThumbprint = null,
            PinSecretFilePath = null
        });

        var status = await probe.GetStatusAsync();

        Assert.Equal(HardwareTokenStatusResponse.NotConfiguredStatus, status.Status);
        Assert.False(status.ModuleConfigured);
        Assert.False(status.ConfigurationComplete);
        Assert.False(status.TokenDetected);
        Assert.Empty(status.TokenCertificateThumbprints);
        Assert.False(status.PinSecretFileConfigured);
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

            var probe = new HardwareTokenStatusProbe(new JsignOptions
            {
                Pkcs11ModulePath = Path.Combine(root, "missing-pkcs11.so"),
                CertificateThumbprint = "AA:BB",
                PinSecretFilePath = pinPath
            });

            var status = await probe.GetStatusAsync();

            Assert.Equal(HardwareTokenStatusResponse.NotDetectedStatus, status.Status);
            Assert.True(status.ModuleConfigured);
            Assert.False(status.ModuleAvailable);
            Assert.True(status.ConfigurationComplete);
            Assert.False(status.TokenDetected);
            Assert.True(status.PinSecretFileConfigured);
            Assert.True(status.PinSecretFileExists);
            Assert.True(status.PinSecretFileReadable);
            Assert.True(status.PinSecretFileOwnerOnly);
            Assert.True(status.PinSecretFileHasContent);
            Assert.DoesNotContain("test-pin", status.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
