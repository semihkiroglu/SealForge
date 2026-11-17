using SealForge.Application.Dtos;

namespace SealForge.Tests;

/// <summary>Health metadata cannot reintroduce the removed global certificate-selection model.</summary>
public sealed class TokenInventoryStatusContractTests
{
    [Theory]
    [InlineData("TokenCertificateThumbprint")]
    [InlineData("ConfiguredCertificateThumbprint")]
    [InlineData("CertificateThumbprintMatches")]
    [InlineData("CertificateThumbprintConfigured")]
    [InlineData("SigningCertificate")]
    public void WorkerStatus_HasNoGlobalCertificateSelectionProperty(string name)
    {
        Assert.Null(typeof(HardwareTokenStatusResponse).GetProperty(name));
    }

    [Theory]
    [InlineData("configuredCertificateThumbprint")]
    [InlineData("certificateThumbprintConfigured")]
    [InlineData("signingCertificateThumbprintMatch")]
    [InlineData("select a signing certificate in the token wizard")]
    [InlineData("GetLegacyTokenValue")]
    public void HealthUi_HasNoGlobalCertificateSelectionOrOldWorkerFallback(string removedContract)
    {
        var root = GetSourceRoot();
        var source = File.ReadAllText(Path.Combine(root, "src", "SealForge.Web", "Components",
            "Pages", "Admin", "Health", "Index.razor"));
        Assert.DoesNotContain(removedContract, source, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetSourceRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));

    [Theory]
    [InlineData("CertificateThumbprintMatches")]
    [InlineData("CertificateThumbprintConfigured")]
    public void HealthSnapshot_HasNoCompatibilitySelectionProperty(string name)
    {
        Assert.Null(typeof(TokenHealthSnapshot).GetProperty(name));
    }
}
