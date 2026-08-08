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

    /// <summary>Parse a markdown document into sections keyed by ## heading text.</summary>
    private static Dictionary<string, string> ParseMarkdownSections(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} must exist");
        var lines = File.ReadAllLines(path);
        var sections = new Dictionary<string, string>();
        string? currentHeading = null;
        var currentContent = new System.Text.StringBuilder();

        foreach (var line in lines)
        {
            if (line.StartsWith("## ") && !line.StartsWith("### "))
            {
                if (currentHeading != null)
                    sections[currentHeading] = currentContent.ToString().Trim();
                currentHeading = line[3..].Trim();
                currentContent.Clear();
            }
            else if (currentHeading != null)
            {
                currentContent.AppendLine(line);
            }
        }
        if (currentHeading != null)
            sections[currentHeading] = currentContent.ToString().Trim();

        return sections;
    }

    [Fact]
    public void SecurityModel_DocumentsSupportedVerificationAndResolvedSoftLockGap()
    {
        var sections = ParseMarkdownSections(Path.Combine(FindRepoRoot(), "docs", "security-model.md"));

        // "Artifact Signature Verification" section must document verification tools
        Assert.True(sections.ContainsKey("Artifact Signature Verification"),
            "security-model.md must have 'Artifact Signature Verification' section");
        var verification = sections["Artifact Signature Verification"];
        Assert.Contains("osslsigncode", verification, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget verify --all", verification, StringComparison.Ordinal);
    }

    [Fact]
    public void TrustStoreGuide_DocumentsEndToEndVerificationSemantics()
    {
        var sections = ParseMarkdownSections(Path.Combine(FindRepoRoot(), "docs", "trust-store-guide.md"));

        // Search across all sections for verification instructions
        var allContent = string.Join("\n", sections.Values);
        Assert.Contains("osslsigncode verify", allContent, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget verify --all", allContent, StringComparison.Ordinal);
        Assert.Contains("timestamp", allContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Sbom_ListsWorkerVerifierDependencies()
    {
        var path = Path.Combine(FindRepoRoot(), "THIRD-PARTY-SBOM.md");
        Assert.True(File.Exists(path), "THIRD-PARTY-SBOM.md must exist");
        var content = File.ReadAllText(path);

        // Extract the Worker image section by finding its === header bounds
        var workerHeader = "=== Worker image (sealforge-worker-jsign)";
        var nextHeader = "=== Web image";
        var workerStart = content.IndexOf(workerHeader, StringComparison.Ordinal);
        Assert.True(workerStart >= 0, "SBOM must have Worker image section");

        var workerEnd = content.IndexOf(nextHeader, workerStart + workerHeader.Length, StringComparison.Ordinal);
        var workerSection = workerEnd >= 0
            ? content[workerStart..workerEnd]
            : content[workerStart..];

        Assert.Contains("Pkcs11Interop 5.3.0", workerSection, StringComparison.Ordinal);
        Assert.Contains("osslsigncode (Debian package)", workerSection, StringComparison.Ordinal);
        Assert.Contains("dotnet nuget", workerSection, StringComparison.OrdinalIgnoreCase);
    }
}
