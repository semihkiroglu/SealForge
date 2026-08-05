#pragma warning disable CA1416

using System.Runtime.InteropServices;
using SealForge.Application.Interfaces;
using SealForge.Domain.Enums;
using SealForge.Worker.Jsign;

namespace SealForge.Tests;

public class SoftHsmSigningToolTests
{
    [Fact]
    public void Constructor_WithValidConfig_CreatesInstance()
    {
        var tool = new SoftHsmSigningTool(
            jsignExecutablePath: "/nonexistent/jsign",
            pkcs11ModulePath: "/usr/lib/softhsm/libsofthsm2.so",
            certificateThumbprint: "ABC123",
            pinSecretFilePath: "/tmp/test-pin");

        Assert.NotNull(tool);
    }

    [Fact]
    public void SupportedArtifacts_IncludesAllV1Capabilities()
    {
        var tool = CreateUnconfiguredTool();
        var expected = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;
        Assert.Equal(expected, tool.SupportedArtifacts);
    }

    [Fact]
    public void SupportedArtifacts_DoesNotIncludeExtraTypes()
    {
        var tool = CreateUnconfiguredTool();
        var v1Only = ArtifactType.Exe | ArtifactType.Dll | ArtifactType.Msi | ArtifactType.Nupkg;
        var extra = tool.SupportedArtifacts & ~v1Only;
        Assert.Equal((ArtifactType)0, extra);
    }

    [Fact]
    public async Task SignAsync_WhenJsignMissing_ReturnsFailure()
    {
        var tool = new SoftHsmSigningTool(
            jsignExecutablePath: "/nonexistent/path/to/jsign",
            pkcs11ModulePath: "/usr/lib/softhsm/libsofthsm2.so",
            certificateThumbprint: "ABC123",
            pinSecretFilePath: "/tmp/test-pin");

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("TOOL_UNAVAILABLE", ReadContractValue(result, "ErrorCode"));
        Assert.Equal("Jsign signing tool is unavailable.", result.Message);
        Assert.DoesNotContain("/nonexistent/path/to/jsign", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "/nonexistent/path/to/jsign",
            ReadRequiredContractValue(result, "Detail"),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TimestampAsync_WithoutPriorSign_ReturnsFailure()
    {
        var tool = CreateUnconfiguredTool();
        var result = await tool.TimestampAsync("/tmp/test.exe", CancellationToken.None);
        Assert.False(result.Success);
    }

    [Fact]
    public void GetOptions_ReturnsConfiguredOptions()
    {
        var tool = new SoftHsmSigningTool(
            jsignExecutablePath: "/custom/jsign",
            pkcs11ModulePath: "/custom/softhsm.so",
            certificateThumbprint: "CUSTOM123",
            pinSecretFilePath: "/custom/pin",
            timestampUrl: "http://custom.tsa");

        var options = tool.GetOptions();

        Assert.Equal("/custom/jsign", options.ExecutablePath);
        Assert.Equal("/custom/softhsm.so", options.Pkcs11ModulePath);
        Assert.Equal("CUSTOM123", options.CertificateThumbprint);
        Assert.Equal("/custom/pin", options.PinSecretFilePath);
        Assert.Equal("http://custom.tsa", options.TimestampUrl);
    }

    [Fact]
    public void IsAvailable_ReturnsBoolean()
    {
        // Verifies the method is callable and returns without throwing
        _ = SoftHsmSigningTool.IsAvailable();
    }

    [Fact]
    public void IsJsignAvailable_WhenJsignMissing_ReturnsFalse()
    {
        var result = SoftHsmSigningTool.IsJsignAvailable("/nonexistent/jsign");
        Assert.False(result);
    }

    [Fact]
    public void CreateDefault_DoesNotThrow()
    {
        var tool = SoftHsmSigningTool.CreateDefault();
        Assert.NotNull(tool);
        Assert.NotNull(tool.GetOptions());
    }

    [Fact]
    public async Task SignAsync_WithEmptyThumbprint_ReturnsFailure()
    {
        var tool = new SoftHsmSigningTool(
            jsignExecutablePath: "/nonexistent/jsign",
            pkcs11ModulePath: "/usr/lib/softhsm/libsofthsm2.so",
            certificateThumbprint: "",
            pinSecretFilePath: "/tmp/test-pin");

        var result = await tool.SignAsync("/tmp/test.exe", ArtifactType.Exe, CancellationToken.None);
        Assert.False(result.Success);
    }

    private static SoftHsmSigningTool CreateUnconfiguredTool()
    {
        return new SoftHsmSigningTool(
            jsignExecutablePath: "/nonexistent/jsign",
            pkcs11ModulePath: "/usr/lib/softhsm/libsofthsm2.so",
            certificateThumbprint: "ABC123",
            pinSecretFilePath: "/tmp/test-pin");
    }

    private static string? ReadContractValue(object result, string propertyName)
    {
        var property = result.GetType().GetProperty(propertyName);
        Assert.True(property is not null, $"{result.GetType().Name} must expose {propertyName}.");
        return property!.GetValue(result)?.ToString();
    }

    private static string ReadRequiredContractValue(object result, string propertyName)
    {
        var value = ReadContractValue(result, propertyName);
        Assert.True(!string.IsNullOrWhiteSpace(value), $"{result.GetType().Name}.{propertyName} must be populated.");
        return value!;
    }
}
