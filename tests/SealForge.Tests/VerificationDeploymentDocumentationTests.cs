namespace SealForge.Tests;

public sealed class VerificationDeploymentDocumentationTests
{
    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "SealForge.Web")))
                return directory.FullName;

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the SealForge repository root.");
    }

    [Fact]
    public void SecurityModel_DocumentsSupportedVerificationAndResolvedSoftLockGap()
    {
        var securityModel = File.ReadAllText(Path.Combine(FindRepoRoot(), "docs", "security-model.md"));

        Assert.Contains("osslsigncode", securityModel, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget verify --all", securityModel, StringComparison.Ordinal);
    }

    [Fact]
    public void TrustStoreGuide_DocumentsEndToEndVerificationSemantics()
    {
        var guide = File.ReadAllText(Path.Combine(FindRepoRoot(), "docs", "trust-store-guide.md"));

        Assert.Contains("osslsigncode verify", guide, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget verify --all", guide, StringComparison.Ordinal);
        Assert.Contains("timestamp", guide, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sbom_ListsWorkerVerifierDependencies()
    {
        var sbom = File.ReadAllText(Path.Combine(FindRepoRoot(), "THIRD-PARTY-SBOM.md"));

        Assert.Contains("Pkcs11Interop 5.3.0", sbom, StringComparison.Ordinal);
        Assert.Contains("osslsigncode (Debian package)", sbom, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget", sbom, StringComparison.OrdinalIgnoreCase);
    }
}
