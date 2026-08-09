using System.Reflection;

namespace SealForge.Tests;

/// <summary>
/// Tests asserting that version metadata, release notes, and repo-scope
/// version strings are consistent with v1.0.0-beta.3.
/// </summary>
public class VersionConsistencyTests
{
    private const string ExpectedVersion = "1.0.0-beta.3";
    private const string ExpectedTag = "v1.0.0-beta.3";
    private const string ExpectedProductionTag = "v1.0.0-beta.6";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate repo root — expected to find src/SealForge.Web/");
    }

    private string RepoRoot => FindRepoRoot();

    // ══════════════════════════════════════════════════════════════
    // 1. Directory.Build.props
    // ══════════════════════════════════════════════════════════════

    [Fact]
    public void DirectoryBuildProps_HasExpectedVersion()
    {
        var path = Path.Combine(RepoRoot, "Directory.Build.props");
        var content = File.ReadAllText(path);

        Assert.Contains($"<Version>{ExpectedVersion}</Version>", content);
        Assert.Contains($"<PackageVersion>{ExpectedVersion}</PackageVersion>", content);
        Assert.Contains($"<InformationalVersion>{ExpectedVersion}", content);
    }

    [Fact]
    public void DirectoryBuildProps_AssemblyVersionIs1000()
    {
        var path = Path.Combine(RepoRoot, "Directory.Build.props");
        var content = File.ReadAllText(path);

        Assert.Contains("<AssemblyVersion>1.0.0.0</AssemblyVersion>", content);
        Assert.Contains("<FileVersion>1.0.0.0</FileVersion>", content);
    }

    // ══════════════════════════════════════════════════════════════
    // 2. CHANGELOG.md
    // ══════════════════════════════════════════════════════════════

    // ══════════════════════════════════════════════════════════════
    // 3. docker-compose.prod.yml default tag
    // ══════════════════════════════════════════════════════════════

    [Fact]
    public void ProdCompose_DefaultTagIsExpectedVersion()
    {
        var path = Path.Combine(RepoRoot, "docker-compose.prod.yml");
        var content = File.ReadAllText(path);

        Assert.Contains($"SEALFORGE_IMAGE_VERSION:-{ExpectedProductionTag}", content);
    }

    [Fact]
    public void ProdCompose_DocCommentMatchesExpectedVersion()
    {
        var path = Path.Combine(RepoRoot, "docker-compose.prod.yml");
        var content = File.ReadAllText(path);

        Assert.Contains($"default: {ExpectedProductionTag}", content);
    }

    // ══════════════════════════════════════════════════════════════
    // 4. deployment-docker-compose.md version references
    // ══════════════════════════════════════════════════════════════

    [Fact]
    public void DeploymentDocs_DefaultTagIsExpectedVersion()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        Assert.True(File.Exists(path), "docs/deployment-docker-compose.md must exist");
        var content = File.ReadAllText(path);

        Assert.Contains($"defaults to `{ExpectedProductionTag}`", content);
        Assert.Contains("SEALFORGE_WEB_IMAGE_DIGEST", content);
    }

}
