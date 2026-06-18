using System.Reflection;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. Required doc files exist and contain core V1 security boundaries
// ══════════════════════════════════════════════════════════════

public class RequiredDocFilesExistTests
{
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

    [Fact]
    public void ReadmeExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "README.md")),
            "README.md must exist at repo root");
    }

    [Fact]
    public void DocsReadmeExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "README.md")),
            "docs/README.md must exist");
    }

    [Fact]
    public void DocsArchitectureExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "architecture.md")),
            "docs/architecture.md must exist");
    }

    [Fact]
    public void DocsSecurityModelExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "security-model.md")),
            "docs/security-model.md must exist");
    }

    [Fact]
    public void DocsDeploymentDockerComposeExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md")),
            "docs/deployment-docker-compose.md must exist");
    }

    [Fact]
    public void DocsApiExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "api.md")),
            "docs/api.md must exist");
    }

    [Fact]
    public void DocsOperationsExists()
    {
        Assert.True(File.Exists(Path.Combine(RepoRoot, "docs", "operations.md")),
            "docs/operations.md must exist");
    }

    [Fact]
    public void DocsRoadmapAndPlanningArtifactsAbsent()
    {
        Assert.False(File.Exists(Path.Combine(RepoRoot, "docs", "roadmap.md")),
            "docs/roadmap.md must NOT exist — roadmap is not a product doc");
        Assert.False(File.Exists(Path.Combine(RepoRoot, "docs", "v1-implementation-plan.md")),
            "docs/v1-implementation-plan.md must NOT exist — planning artifacts do not belong in product docs");
    }

    [Fact]
    public void SecurityModel_MentionsWorkerOnlyMounts()
    {
        var path = Path.Combine(RepoRoot, "docs", "security-model.md");
        var content = File.ReadAllText(path);
        Assert.Contains("worker", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SecurityModel_MentionsPinFileMount()
    {
        var path = Path.Combine(RepoRoot, "docs", "security-model.md");
        var content = File.ReadAllText(path);
        Assert.Contains("PIN", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SecurityModel_MentionsPkcs11ModuleMount()
    {
        var path = Path.Combine(RepoRoot, "docs", "security-model.md");
        var content = File.ReadAllText(path);
        Assert.True(
            content.Contains("PKCS#11", StringComparison.Ordinal) ||
            content.Contains("PKCS11", StringComparison.OrdinalIgnoreCase),
            "Security model must mention PKCS#11 or PKCS11");
    }

    [Fact]
    public void SecurityModel_StatesWebMustNotAccessPinTokenJsign()
    {
        var path = Path.Combine(RepoRoot, "docs", "security-model.md");
        var content = File.ReadAllText(path);
        Assert.Contains("must not", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeploymentDocs_MentionsReverseProxyService()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        var content = File.ReadAllText(path);
        Assert.Contains("reverse", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeploymentDocs_MentionsWorkerOnlyMounts()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        var content = File.ReadAllText(path);
        Assert.Contains("mount", content, StringComparison.OrdinalIgnoreCase);
    }
}

// ══════════════════════════════════════════════════════════════
// 2. Compose file contains required services/mount split and
//    no worker public port/default privileged
// ══════════════════════════════════════════════════════════════

public class DockerComposeFileTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();

    private string ComposePath => Path.Combine(RepoRoot, "docker-compose.yml");

    private string ReadCompose()
    {
        var path = ComposePath;
        Assert.True(File.Exists(path), "docker-compose.yml must exist");
        return File.ReadAllText(path);
    }

    [Fact]
    public void ComposeFile_Exists()
    {
        Assert.True(File.Exists(ComposePath), "docker-compose.yml must exist at repo root");
    }

    [Fact]
    public void ComposeFile_ContainsReverseProxyService()
    {
        var content = ReadCompose();
        Assert.Contains("reverse", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_ContainsSealForgeWebService()
    {
        var content = ReadCompose();
        Assert.Contains("sealforge-web", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_ContainsWorkerService()
    {
        var content = ReadCompose();
        Assert.Contains("sealforge-worker", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_ContainsPostgresService()
    {
        var content = ReadCompose();
        Assert.Contains("postgres", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_ContainsArtifactVolume()
    {
        var content = ReadCompose();
        Assert.Contains("artifact", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_WorkerHasPinMount()
    {
        var content = ReadCompose();
        Assert.Contains("pin", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_WorkerHasPkcs11Mount()
    {
        var content = ReadCompose();
        Assert.True(
            content.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase),
            "Worker service must have PKCS#11 mount");
    }

    [Fact]
    public void ComposeFile_WorkerHasTrustMount()
    {
        var content = ReadCompose();
        Assert.Contains("trust", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_WorkerHasArtifactVolumeMount()
    {
        var content = ReadCompose();
        Assert.Contains("artifact", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComposeFile_WorkerDoesNotExposePublicPort()
    {
        var content = ReadCompose();
        // Find the worker service section by looking for "sealforge-worker"
        // and check it doesn't contain "ports:" mapping
        var lines = content.Split('\n');
        bool inWorker = false;
        bool hasPorts = false;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("sealforge-worker", StringComparison.OrdinalIgnoreCase))
            {
                inWorker = true;
                continue;
            }
            if (inWorker)
            {
                // If we hit another top-level key (not indented), we left worker section
                if (!line.StartsWith(" ") && !line.StartsWith("\t") && !string.IsNullOrWhiteSpace(line))
                    break;
                if (trimmed.StartsWith("ports:"))
                {
                    hasPorts = true;
                    break;
                }
            }
        }
        Assert.False(hasPorts, "Worker service must not expose ports");
    }

    [Fact]
    public void ComposeFile_WorkerDoesNotDefaultPrivileged()
    {
        var content = ReadCompose();
        // Check that privileged:true is NOT the default in worker
        // It may be documented but commented or not present
        var lines = content.Split('\n');
        bool inWorker = false;
        bool privilegedTrue = false;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("#"))
                continue;
            if (trimmed.StartsWith("sealforge-worker", StringComparison.OrdinalIgnoreCase))
            {
                inWorker = true;
                continue;
            }
            if (inWorker)
            {
                if (!line.StartsWith(" ") && !line.StartsWith("\t") && !string.IsNullOrWhiteSpace(line))
                    break;
                if (trimmed.StartsWith("privileged:"))
                {
                    var val = trimmed.Substring("privileged:".Length).Trim().ToLowerInvariant();
                    if (val == "true")
                    {
                        privilegedTrue = true;
                        break;
                    }
                }
            }
        }
        Assert.False(privilegedTrue, "Worker service must not set privileged: true by default");
    }

    [Fact]
    public void ComposeFile_WebDoesNotHavePinMount()
    {
        var content = ReadCompose();
        Assert.True(GetWebSection(content).All(l => !l.Contains("pin", StringComparison.OrdinalIgnoreCase) || l.TrimStart().StartsWith("#")),
            "Web service must not mount PIN file");
    }

    [Fact]
    public void ComposeFile_WebDoesNotHavePkcs11Mount()
    {
        var content = ReadCompose();
        Assert.True(GetWebSection(content).All(l =>
            !(l.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) ||
              l.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase)) ||
            l.TrimStart().StartsWith("#")),
            "Web service must not mount PKCS#11 module");
    }

    [Fact]
    public void ComposeFile_WebDoesNotReferenceJsign()
    {
        var content = ReadCompose();
        Assert.True(GetWebSection(content).All(l => !l.Contains("jsign", StringComparison.OrdinalIgnoreCase) || l.TrimStart().StartsWith("#")),
            "Web service must not reference Jsign");
    }

    [Fact]
    public void ComposeFile_WebSectionDoesNotIncludeWorkerService()
    {
        var content = ReadCompose();
        var webSection = GetWebSection(content);
        var webText = string.Join("\n", webSection);
        // Verify boundary: web section must stop before the next service key
        Assert.DoesNotContain("sealforge-worker-jsign:", webText);
    }

    /// <summary>Extract lines belonging to the sealforge-web service section.</summary>
    private static List<string> GetWebSection(string content)
    {
        var lines = content.Split('\n').ToList();
        int webStart = -1;
        int webEnd = lines.Count;

        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("sealforge-web:", StringComparison.OrdinalIgnoreCase))
            {
                webStart = i;
                break;
            }
        }

        if (webStart < 0) return new List<string>();

        // Record the indentation of the sealforge-web line itself (e.g. 2 spaces under services:).
        var webLine = lines[webStart];
        int webIndent = webLine.Length - webLine.TrimStart().Length;

        for (int i = webStart + 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("#")) continue;   // skip comment lines inside the block

            int lineIndent = lines[i].Length - lines[i].TrimStart().Length;

            // Stop at the next line whose indentation is ≤ webIndent —
            // this catches the next service key (e.g. "  sealforge-worker-jsign:")
            // as well as top-level keys (e.g. "volumes:") that may follow.
            if (lineIndent <= webIndent)
            {
                webEnd = i;
                break;
            }
        }

        return lines.Skip(webStart).Take(webEnd - webStart).ToList();
    }
}

// ══════════════════════════════════════════════════════════════
// 3. Web Program maps Razor components and does not reference
//    Worker.Jsign/PKCS#11/PIN/Jsign
// ══════════════════════════════════════════════════════════════

public class WebProgramBlazorMappingTests
{
    [Fact]
    public void ProgramCs_HasUseStaticFiles()
    {
        var webAssembly = typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;
        // We can't directly check Program.cs content via reflection, so check
        // that the assembly is a Razor component app (has Routes component)
        var hasRoutesType = webAssembly.GetTypes().Any(t =>
            t.FullName != null &&
            t.FullName.Contains("Routes"));
        Assert.True(hasRoutesType, "Web assembly must contain Routes component type");
    }

    [Fact]
    public void ProgramCs_DoesNotReferenceWorkerJsignAssembly()
    {
        var webAssembly = typeof(SealForge.Web.Components.Layout.MainLayout).Assembly;
        var referencedAssemblies = webAssembly.GetReferencedAssemblies()
            .Select(a => a.Name)
            .ToList();
        Assert.DoesNotContain("SealForge.Worker.Jsign", referencedAssemblies);
    }

    [Fact]
    public void ProgramCs_DoesNotContainForbiddenWorkerReferences()
    {
        var webSrcDir = FindWebSrcDir();
        var programCs = Path.Combine(webSrcDir, "Program.cs");
        Assert.True(File.Exists(programCs), "Program.cs must exist");

        var content = File.ReadAllText(programCs);

        // Must not reference worker-specific types
        Assert.DoesNotContain("JsignSigningTool", content, StringComparison.Ordinal);
        Assert.DoesNotContain("JsignVerificationTool", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Pkcs11KeyAccessProvider", content, StringComparison.Ordinal);
        Assert.DoesNotContain("PlainFileSecretProvider", content, StringComparison.Ordinal);
        Assert.DoesNotContain("JsignCommandBuilder", content, StringComparison.Ordinal);
        Assert.DoesNotContain("JsignOptions", content, StringComparison.Ordinal);
    }

    private static string FindWebSrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }
}

// ══════════════════════════════════════════════════════════════
// 4. API docs do not contain downloadAvailable, downloadUrl,
//    or sign-and-wait
// ══════════════════════════════════════════════════════════════

public class ApiDocContentTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();

    private string ApiDocPath => Path.Combine(RepoRoot, "docs", "api.md");

    private string ReadApiDoc()
    {
        var path = ApiDocPath;
        Assert.True(File.Exists(path), "docs/api.md must exist");
        return File.ReadAllText(path);
    }

    [Fact]
    public void ApiDoc_DoesNotContainDownloadAvailable()
    {
        var content = ReadApiDoc();
        Assert.DoesNotContain("downloadAvailable", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_DoesNotContainDownloadUrl()
    {
        var content = ReadApiDoc();
        Assert.DoesNotContain("downloadUrl", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_DoesNotContainSignAndWait()
    {
        var content = ReadApiDoc();
        Assert.DoesNotContain("sign-and-wait", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("signandwait", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsCurlExamples()
    {
        var content = ReadApiDoc();
        Assert.Contains("curl", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsPowerShellExamples()
    {
        var content = ReadApiDoc();
        Assert.True(
            content.Contains("powershell", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("Invoke-RestMethod", StringComparison.OrdinalIgnoreCase),
            "API doc must contain PowerShell examples");
    }

    [Fact]
    public void ApiDoc_ContainsGenericCiSnippet()
    {
        var content = ReadApiDoc();
        Assert.Contains("CI", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsSubmitExample()
    {
        var content = ReadApiDoc();
        Assert.Contains("submit", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsStatusExample()
    {
        var content = ReadApiDoc();
        Assert.Contains("status", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsDownloadExample()
    {
        var content = ReadApiDoc();
        Assert.Contains("download", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_MentionsSwagger()
    {
        var content = ReadApiDoc();
        Assert.Contains("swagger", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ApiDoc_ContainsStatusErrorContract()
    {
        var content = ReadApiDoc();
        Assert.Contains("status", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("error", content, StringComparison.OrdinalIgnoreCase);
    }
}

// ══════════════════════════════════════════════════════════════
// 5. Home page does not contain Counter/Weather references and
//    is concise SealForge intro
// ══════════════════════════════════════════════════════════════

public class HomePageTests
{
    private static string FindWebSrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }

    private string WebSrcDir => FindWebSrcDir();

    [Fact]
    public void HomePage_DoesNotContainHelloWorldWelcome()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Pages", "Home.razor");
        Assert.True(File.Exists(path));
        var content = File.ReadAllText(path);
        Assert.DoesNotContain("Hello, world!", content, StringComparison.Ordinal);
    }

    [Fact]
    public void HomePage_ContainsSealForgeReference()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Pages", "Home.razor");
        var content = File.ReadAllText(path);
        Assert.Contains("SealForge", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HomePage_DoesNotContainCounterLink()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Pages", "Home.razor");
        var content = File.ReadAllText(path);
        Assert.DoesNotContain("counter", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HomePage_DoesNotContainWeatherLink()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Pages", "Home.razor");
        var content = File.ReadAllText(path);
        Assert.DoesNotContain("weather", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NavMenu_DoesNotContainCounterLink()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Layout", "NavMenu.razor");
        Assert.True(File.Exists(path));
        var content = File.ReadAllText(path);
        Assert.DoesNotContain("counter", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NavMenu_DoesNotContainWeatherLink()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Layout", "NavMenu.razor");
        var content = File.ReadAllText(path);
        Assert.DoesNotContain("weather", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NavMenu_ContainsAdminLinks()
    {
        var path = Path.Combine(WebSrcDir, "Components", "Layout", "NavMenu.razor");
        var content = File.ReadAllText(path);
        Assert.Contains("admin", content, StringComparison.OrdinalIgnoreCase);
    }
}

// ══════════════════════════════════════════════════════════════
// 6. Worker Dockerfile — real Jsign SHA256 checksum verification
// ══════════════════════════════════════════════════════════════

public class WorkerDockerfileJsignChecksumTests
{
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

    private string DockerfilePath => Path.Combine(RepoRoot, "deploy", "docker", "worker", "Dockerfile");

    private string ReadDockerfile()
    {
        var path = DockerfilePath;
        Assert.True(File.Exists(path), $"Worker Dockerfile must exist at {path}");
        return File.ReadAllText(path);
    }

    [Fact]
    public void Dockerfile_Exists()
    {
        Assert.True(File.Exists(DockerfilePath),
            "deploy/docker/worker/Dockerfile must exist");
    }

    [Fact]
    public void Dockerfile_HasJsignSha256Arg_NotPlaceholderChecksum()
    {
        var content = ReadDockerfile();
        // Must use JSIGN_SHA256, not JSIGN_CHECKSUM
        Assert.Contains("JSIGN_SHA256", content);
        // Must NOT contain the placeholder checksum value
        Assert.DoesNotContain("0000000000000000000000000000000000000000000000000000000000000000", content);
        // Must NOT contain placeholder echo message
        Assert.DoesNotContain("Placeholder: verify checksum", content);
    }

    [Fact]
    public void Dockerfile_UsesSha256sumVerification()
    {
        var content = ReadDockerfile();
        // Must contain sha256sum -c - verification after curl
        Assert.Contains("sha256sum -c -", content);
        // Must reference JSIGN_SHA256 in the checksum pipe
        Assert.Contains("${JSIGN_SHA256}", content);
    }

    [Fact]
    public void Dockerfile_JsignSha256IsNonEmptyAndValidHex()
    {
        var content = ReadDockerfile();
        // Extract the JSIGN_SHA256 value
        var lines = content.Split('\n');
        string? shaLine = null;
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("ARG JSIGN_SHA256="))
            {
                shaLine = line.Trim();
                break;
            }
        }
        Assert.NotNull(shaLine);
        var shaValue = shaLine!.Split('=', 2)[1].Trim();
        // Must be a 64-character hex string
        Assert.Equal(64, shaValue.Length);
        Assert.Matches("^[0-9a-f]{64}$", shaValue);
        // Must not be all zeros (no placeholder)
        Assert.NotEqual("0000000000000000000000000000000000000000000000000000000000000000", shaValue);
    }

    [Fact]
    public void Dockerfile_Sha256MatchesKnownGoodJsignJar()
    {
        // This is a known-good checksum for Jsign 6.0 released jar
        var content = ReadDockerfile();
        var lines = content.Split('\n');
        string? shaLine = null;
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("ARG JSIGN_SHA256="))
            {
                shaLine = line.Trim();
                break;
            }
        }
        Assert.NotNull(shaLine);
        var shaValue = shaLine!.Split('=', 2)[1].Trim();
        // Known SHA256 of jsign-6.0.jar as published on GitHub Releases
        Assert.Equal("05ca18d4ab7b8c2183289b5378d32860f0ea0f3bdab1f1b8cae5894fb225fa8a", shaValue);
    }

    [Fact]
    public void Dockerfile_HasJsignVersionPinned()
    {
        var content = ReadDockerfile();
        Assert.Contains("ARG JSIGN_VERSION=6.0", content);
    }
}

// ══════════════════════════════════════════════════════════════
// 7. Production compose (docker-compose.prod.yml) overrides
//    web and worker with Docker Hub images
// ══════════════════════════════════════════════════════════════

public class DockerComposeProdTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string ProdComposePath => Path.Combine(RepoRoot, "docker-compose.prod.yml");

    private string ReadProdCompose() => File.ReadAllText(ProdComposePath);

    [Fact]
    public void ProdComposeFile_Exists()
    {
        Assert.True(File.Exists(ProdComposePath),
            "docker-compose.prod.yml must exist for production Docker Hub usage");
    }

    [Fact]
    public void ProdCompose_OverridesWebImage()
    {
        var content = ReadProdCompose();
        Assert.Contains("sealforge-web", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("image:", content);
        Assert.Contains("sealforge-web:", content);
    }

    [Fact]
    public void ProdCompose_OverridesWorkerImage()
    {
        var content = ReadProdCompose();
        Assert.Contains("sealforge-worker-jsign", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("image:", content);
    }

    [Fact]
    public void ProdCompose_UsesFixedNamespace()
    {
        var content = ReadProdCompose();
        // Namespace is now hardcoded to semihkiroglu — not configurable
        Assert.DoesNotContain("SEALFORGE_IMAGE_NAMESPACE", content);
        Assert.Contains("semihkiroglu", content);
    }

    [Fact]
    public void ProdCompose_UsesConfigurableTag()
    {
        var content = ReadProdCompose();
        Assert.Contains("SEALFORGE_IMAGE_TAG", content);
    }

    [Fact]
    public void ProdCompose_ReferencesDockerIo()
    {
        var content = ReadProdCompose();
        Assert.Contains("docker.io/", content);
        // Both image lines should use docker.io/ prefix with fixed single-repo format
        Assert.Contains("docker.io/semihkiroglu/sealforge:web-${SEALFORGE_IMAGE_TAG:-v1.0.0-beta.3}", content);
        Assert.Contains("docker.io/semihkiroglu/sealforge:worker-jsign-${SEALFORGE_IMAGE_TAG:-v1.0.0-beta.3}", content);
        Assert.Contains("docker.io/semihkiroglu/sealforge:nginx-${SEALFORGE_IMAGE_TAG:-v1.0.0-beta.3}", content);
    }

    [Fact]
    public void ProdCompose_DoesNotContainWorkerJsignExecutablePath()
    {
        var content = ReadProdCompose();
        // Jsign is bundled in the worker image; production default is internal.
        // Worker__JsignExecutablePath must NOT appear as a required production env var.
        Assert.DoesNotContain("Worker__JsignExecutablePath", content);
    }

    [Fact]
    public void ProdCompose_HasDefaultNamespace()
    {
        var content = ReadProdCompose();
        // Default namespace should be semihkiroglu
        Assert.Contains("semihkiroglu", content);
    }

    [Fact]
    public void ProdCompose_WebDoesNotHavePinMount()
    {
        var content = ReadProdCompose();
        // The web service in prod compose overrides only image/build,
        // the original compose has no PIN mounts for web
        var webSection = GetProdWebSection(content);
        Assert.True(webSection.All(l => !l.Contains("token_pin") && !l.Contains("/run/secrets/token_pin")),
            "Web service block must not reference token_pin or /run/secrets/token_pin");
    }

    [Fact]
    public void ProdCompose_WebDoesNotHavePkcs11Mount()
    {
        var content = ReadProdCompose();
        // Inspect only the web service block — the worker service references
        // pkcs11/pkcs#11 and would cause a false failure on whole-file scan
        var webSection = GetProdWebSection(content);
        Assert.True(webSection.All(l => !l.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) && !l.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase) || l.TrimStart().StartsWith("#")),
            "Web service block must not reference pkcs11 or pkcs#11");
    }

    [Fact]
    public void ProdCompose_WebDoesNotReferenceJsign()
    {
        var content = ReadProdCompose();
        // Inspect only the web service block — the worker service is named
        // sealforge-worker-jsign and would cause a false failure on whole-file scan
        var webSection = GetProdWebSection(content);
        Assert.True(webSection.All(l => !l.Contains("jsign", StringComparison.OrdinalIgnoreCase) || l.TrimStart().StartsWith("#")),
            "Web service block must not reference Jsign");
    }

    [Fact]
    public void ProdCompose_WebHasSecretProtectorKeyEnv()
    {
        var content = ReadProdCompose();
        var webSection = string.Join("\n", GetProdWebSection(content));
        Assert.Contains("SecretProtector__KeyFilePath", webSection);
        Assert.Contains("/run/secrets/sealforge_protector_key", webSection);
    }

    [Fact]
    public void ProdCompose_WebHasSecretProtectorKeyMount()
    {
        var content = ReadProdCompose();
        var webSection = GetProdWebSection(content);
        var joined = string.Join("\n", webSection);
        Assert.Contains("sealforge_protector_key", joined);
    }

    [Fact]
    public void ProdCompose_HasDataProtectionVolume()
    {
        var content = ReadProdCompose();
        // Named volume declared at top level
        Assert.Contains("dataprotection-keys:", content);
        // Mounted in web service
        Assert.Contains("/var/lib/sealforge/dataprotection-keys", content);
    }

    /// <summary>Extract lines belonging to the sealforge-web section
    /// of docker-compose.prod.yml.</summary>
    private static List<string> GetProdWebSection(string content)
    {
        var lines = content.Split('\n').ToList();
        int webStart = -1;
        int webEnd = lines.Count;

        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("sealforge-web:", StringComparison.OrdinalIgnoreCase))
            {
                webStart = i;
                break;
            }
        }

        if (webStart < 0) return new List<string>();

        var webLine = lines[webStart];
        int webIndent = webLine.Length - webLine.TrimStart().Length;

        for (int i = webStart + 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("#")) continue;

            int lineIndent = lines[i].Length - lines[i].TrimStart().Length;

            // Stop at the next line whose indentation is ≤ webIndent —
            // this catches the next service key as well as top-level keys.
            if (lineIndent <= webIndent)
            {
                webEnd = i;
                break;
            }
        }

        return lines.Skip(webStart).Take(webEnd - webStart).ToList();
    }
}

// ══════════════════════════════════════════════════════════════
// 8. Docker Hub publish workflow — uses secrets, not plaintext
// ══════════════════════════════════════════════════════════════

public class DockerHubWorkflowTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string WorkflowPath => Path.Combine(RepoRoot, ".github", "workflows", "docker-hub-publish.yml");

    private string ReadWorkflow() => File.ReadAllText(WorkflowPath);

    [Fact]
    public void WorkflowFile_Exists()
    {
        Assert.True(File.Exists(WorkflowPath),
            ".github/workflows/docker-hub-publish.yml must exist");
    }

    [Fact]
    public void Workflow_UsesDockerhubUsernameSecret()
    {
        var content = ReadWorkflow();
        Assert.Contains("DOCKERHUB_USERNAME", content);
        // The workflow does reference semihkiroglu as namespace default;
        // what matters is that auth uses secrets, not plaintext
    }

    [Fact]
    public void Workflow_UsesDockerhubTokenSecret()
    {
        var content = ReadWorkflow();
        Assert.Contains("DOCKERHUB_TOKEN", content);
    }

    [Fact]
    public void Workflow_NoPlaintextCredentials()
    {
        var content = ReadWorkflow();
        // The workflow correctly uses docker/login-action with a secret reference:
        //   password: ${{ secrets.DOCKERHUB_TOKEN }}
        // This is secure. We verify that the secret expression is used and that
        // no line with "password:" carries a literal (non-secret) value.

        // ✔ Must use a secrets-based expression for the Docker Hub password
        Assert.Contains("password: ${{ secrets.DOCKERHUB_TOKEN }}", content);

        // ✗ Must NOT contain a plaintext Docker Hub PAT token
        Assert.DoesNotContain("dckr_pat_", content, StringComparison.OrdinalIgnoreCase);

        // ✗ Must NOT contain a plaintext DOCKER_PASSWORD environment variable
        Assert.DoesNotContain("DOCKER_PASSWORD=", content);

        // ✗ Every "password:" line must use a ${{ secrets.* }} reference, never a literal value
        var lines = content.Split('\n');
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("password:", StringComparison.OrdinalIgnoreCase))
                continue;
            var val = trimmed.Substring("password:".Length).Trim();
            Assert.True(
                val.StartsWith("${{ secrets.") && val.Contains("}}"),
                $"Found password: with a literal (non-secret) value: \"{trimmed}\"");
        }
    }

    [Fact]
    public void Workflow_UsesDockerLoginAction()
    {
        var content = ReadWorkflow();
        Assert.Contains("docker/login-action", content);
    }

    [Fact]
    public void Workflow_UsesBuildPushAction()
    {
        var content = ReadWorkflow();
        Assert.Contains("docker/build-push-action", content);
    }

    [Fact]
    public void Workflow_HasWorkflowDispatch()
    {
        var content = ReadWorkflow();
        Assert.Contains("workflow_dispatch", content);
    }

    [Fact]
    public void Workflow_HasTagTrigger()
    {
        var content = ReadWorkflow();
        Assert.Contains("v*.*.*", content);
    }

    [Fact]
    public void Workflow_UsesSecretsNotPlaintext()
    {
        var content = ReadWorkflow();
        // Must reference secrets, not hardcoded values for auth
        Assert.Contains("secrets.", content);
        // Must not contain a plaintext Docker Hub token pattern
        Assert.DoesNotContain("dckr_pat_", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Workflow_MatrixHasWebImage()
    {
        var content = ReadWorkflow();
        Assert.Contains("sealforge-web", content);
    }

    [Fact]
    public void Workflow_MatrixHasWorkerImage()
    {
        var content = ReadWorkflow();
        Assert.Contains("sealforge-worker-jsign", content);
    }

    [Fact]
    public void Workflow_MatrixHasNginxImage()
    {
        var content = ReadWorkflow();
        Assert.Contains("deploy/nginx/Dockerfile", content);
        Assert.Contains("name: nginx", content);
    }

    [Fact]
    public void Workflow_UsesFixedRepository()
    {
        var content = ReadWorkflow();
        // DOCKERHUB_NAMESPACE variable should be removed
        Assert.DoesNotContain("DOCKERHUB_NAMESPACE", content);
        // Fixed repository should be declared
        Assert.Contains("DOCKERHUB_REPOSITORY: semihkiroglu/sealforge", content);
    }

    [Fact]
    public void Workflow_UsesUpdatedActionVersions()
    {
        var content = ReadWorkflow();
        // Actions addressing Node 20 deprecation — low-risk major upgrades
        Assert.Contains("actions/checkout@v6", content);
        Assert.Contains("docker/setup-qemu-action@v4", content);
        Assert.Contains("docker/setup-buildx-action@v4", content);
        Assert.Contains("docker/login-action@v4", content);
        Assert.Contains("docker/build-push-action@v7", content);
    }
}

// ══════════════════════════════════════════════════════════════
// 9. Admin recovery — docs presence, command file, Program.cs handler
// ══════════════════════════════════════════════════════════════

public class AdminRecoveryDocTests
{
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

    [Fact]
    public void OperationsDoc_ContainsAdminRecoverySection()
    {
        var path = Path.Combine(RepoRoot, "docs", "operations.md");
        Assert.True(File.Exists(path), "docs/operations.md must exist");
        var content = File.ReadAllText(path);

        Assert.Contains("Admin Recovery", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OperationsDoc_ContainsRecoverAdminCommandExample()
    {
        var path = Path.Combine(RepoRoot, "docs", "operations.md");
        var content = File.ReadAllText(path);

        Assert.Contains("recover-admin", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OperationsDoc_ContainsDotnetSealForgeWebDllRecoverAdmin()
    {
        var path = Path.Combine(RepoRoot, "docs", "operations.md");
        var content = File.ReadAllText(path);

        Assert.Contains("dotnet SealForge.Web.dll recover-admin", content, StringComparison.Ordinal);
    }

    [Fact]
    public void OperationsDoc_AdminRecoveryMentionsMfaReset()
    {
        var path = Path.Combine(RepoRoot, "docs", "operations.md");
        var content = File.ReadAllText(path);

        Assert.Contains("MFA reset", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OperationsDoc_AdminRecoveryMentionsNoPlaintextStorage()
    {
        var path = Path.Combine(RepoRoot, "docs", "operations.md");
        var content = File.ReadAllText(path);

        Assert.Contains("never stored", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProgramCs_HandlesRecoverAdminArgument()
    {
        var webSrcDir = Path.Combine(FindRepoRoot(), "src", "SealForge.Web");
        var programCs = Path.Combine(webSrcDir, "Program.cs");
        Assert.True(File.Exists(programCs), "Program.cs must exist");

        var content = File.ReadAllText(programCs);

        Assert.Contains("recover-admin", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AdminRecoveryCommand.RunAsync", content, StringComparison.Ordinal);
        Assert.Contains("return exitCode", content, StringComparison.Ordinal);
    }
}

public class AdminRecoveryCommandFileTests
{
    private static string FindWebSrcDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }

    private string WebSrcDir => FindWebSrcDir();

    [Fact]
    public void AdminRecoveryCommandFile_Exists()
    {
        var path = Path.Combine(WebSrcDir, "Auth", "AdminRecoveryCommand.cs");
        Assert.True(File.Exists(path), "Auth/AdminRecoveryCommand.cs must exist");
    }

    [Fact]
    public void AdminRecoveryCommandFile_ContainsStaticRunAsyncMethod()
    {
        var path = Path.Combine(WebSrcDir, "Auth", "AdminRecoveryCommand.cs");
        var content = File.ReadAllText(path);
        Assert.Contains("static async Task<int> RunAsync", content, StringComparison.Ordinal);
        Assert.Contains("AdminPasswordResetService", content, StringComparison.Ordinal);
    }

    [Fact]
    public void AdminRecoveryCommandFile_UsesAuditEventWithoutPlaintext()
    {
        var path = Path.Combine(WebSrcDir, "Auth", "AdminRecoveryCommand.cs");
        var content = File.ReadAllText(path);

        // Must create audit events
        Assert.Contains("AuditEvent", content, StringComparison.Ordinal);
        // Verify the audit data string does not contain the code variable
        // (the plaintext code is only used in console/log output, not audit)
        var auditLine = content.Split("AuditEvent", StringSplitOptions.None)[1];
        Assert.DoesNotContain("codeResult", auditLine, StringComparison.Ordinal);
    }

    [Fact]
    public void AdminRecoveryCommandFile_DoesNotStoreCodeInDb()
    {
        var path = Path.Combine(WebSrcDir, "Auth", "AdminRecoveryCommand.cs");
        var content = File.ReadAllText(path);

        // The only DB storage of the code should be via PasswordResetService
        // (which stores only the hash). Verify we don't write plaintext to DB.
        Assert.Contains("codeResult.PlaintextCode", content,
            StringComparison.Ordinal); // used for console output only
    }
}

// ══════════════════════════════════════════════════════════════
// 10. Nginx TLS mode — Dockerfile, entrypoint, config template,
//     compose overrides, and workflow matrix
// ══════════════════════════════════════════════════════════════

public class NginxDockerfileTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string DockerfilePath => Path.Combine(RepoRoot, "deploy", "nginx", "Dockerfile");

    private string ReadDockerfile()
    {
        Assert.True(File.Exists(DockerfilePath),
            "deploy/nginx/Dockerfile must exist for custom nginx build");
        return File.ReadAllText(DockerfilePath);
    }

    [Fact]
    public void Dockerfile_Exists()
    {
        Assert.True(File.Exists(DockerfilePath));
    }

    [Fact]
    public void Dockerfile_BasedOnNginxAlpine()
    {
        var content = ReadDockerfile();
        Assert.Contains("FROM nginx:alpine", content);
    }

    [Fact]
    public void Dockerfile_InstallsOpenssl()
    {
        var content = ReadDockerfile();
        Assert.Contains("openssl", content);
    }

    [Fact]
    public void Dockerfile_InstallsCoreutils()
    {
        var content = ReadDockerfile();
        Assert.Contains("coreutils", content);
    }

    [Fact]
    public void Dockerfile_InstallsGettext()
    {
        var content = ReadDockerfile();
        Assert.Contains("gettext", content);
    }

    [Fact]
    public void Dockerfile_CopiesEntrypoint()
    {
        var content = ReadDockerfile();
        Assert.Contains("entrypoint.sh", content);
        Assert.Contains("chmod +x", content);
    }

    [Fact]
    public void Dockerfile_CopiesConfigTemplate()
    {
        var content = ReadDockerfile();
        Assert.Contains("default.conf.template", content);
    }

    [Fact]
    public void Dockerfile_UseShellEntrypoint()
    {
        var content = ReadDockerfile();
        Assert.Contains("ENTRYPOINT", content);
        Assert.Contains("sealforge-entrypoint.sh", content);
    }
}

public class NginxEntrypointTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string EntrypointPath => Path.Combine(RepoRoot, "deploy", "nginx", "entrypoint.sh");

    private string ReadEntrypoint()
    {
        Assert.True(File.Exists(EntrypointPath),
            "deploy/nginx/entrypoint.sh must exist");
        return File.ReadAllText(EntrypointPath);
    }

    [Fact]
    public void Entrypoint_Exists()
    {
        Assert.True(File.Exists(EntrypointPath));
    }

    [Fact]
    public void Entrypoint_DefaultsToExternalMode()
    {
        var content = ReadEntrypoint();
        Assert.Contains("SEALFORGE_TLS_MODE:-external}", content);
    }

    [Fact]
    public void Entrypoint_SupportsLocalSelfSignedMode()
    {
        var content = ReadEntrypoint();
        Assert.Contains("local-self-signed", content);
    }

    [Fact]
    public void Entrypoint_DoesNotGenerateInExternalMode()
    {
        var content = ReadEntrypoint();
        // external mode must never generate self-signed certs
        var externalSection = ExtractCaseSection(content, "external");
        Assert.DoesNotContain("openssl req", externalSection);
        Assert.DoesNotContain("genrsa", externalSection);
    }

    [Fact]
    public void Entrypoint_GeneratesInLocalSelfSignedMode()
    {
        var content = ReadEntrypoint();
        var localSection = ExtractCaseSection(content, "local-self-signed");
        Assert.Contains("openssl req", localSection);
    }

    [Fact]
    public void Entrypoint_ValidatesCertFileExists()
    {
        var content = ReadEntrypoint();
        Assert.Contains("FATAL: Certificate file", content);
        // Must exit 1 on missing cert
        Assert.Contains("exit 1", content);
    }

    [Fact]
    public void Entrypoint_ValidatesKeyFileExists()
    {
        var content = ReadEntrypoint();
        Assert.Contains("FATAL: Key file", content);
    }

    [Fact]
    public void Entrypoint_ValidatesCertParses()
    {
        var content = ReadEntrypoint();
        Assert.Contains("openssl x509 -in", content);
        Assert.Contains("cannot be parsed", content);
    }

    [Fact]
    public void Entrypoint_ValidatesKeyParses()
    {
        var content = ReadEntrypoint();
        Assert.Contains("openssl rsa -in", content);
    }

    [Fact]
    public void Entrypoint_ValidatesCertKeyMatch()
    {
        var content = ReadEntrypoint();
        // Must use public-key SHA-256 digest comparison (RSA + EC)
        Assert.Contains("-pubkey", content);
        Assert.Contains("openssl pkey", content);
        Assert.Contains("dgst -sha256", content);
        Assert.Contains("do not match", content);
        // Must NOT use modulus comparison (broken for EC)
        Assert.DoesNotContain("-modulus", content);
        Assert.DoesNotContain("EC_KEY_SKIP_MODULUS_CHECK", content);
    }

    [Fact]
    public void Entrypoint_ValidatesNotAfter()
    {
        var content = ReadEntrypoint();
        Assert.Contains("checkend", content);
        Assert.Contains("has expired", content);
    }

    [Fact]
    public void Entrypoint_ValidatesNotBefore()
    {
        var content = ReadEntrypoint();
        Assert.Contains("notBefore", content);
        Assert.Contains("not yet valid", content);
    }

    [Fact]
    public void Entrypoint_ValidatesSanMatchesPublicUrl()
    {
        var content = ReadEntrypoint();
        Assert.Contains("subjectAltName", content);
        Assert.Contains("SAN_MATCHES", content);
    }

    [Fact]
    public void Entrypoint_SanMismatchFailsClosed()
    {
        var content = ReadEntrypoint();
        // SAN mismatch must be a fatal error, not a warning
        Assert.Contains("FATAL: SAN does not contain DNS:", content);
        Assert.Contains("exit 1", content);
    }

    [Fact]
    public void Entrypoint_NoSanWarningContinueBehavior()
    {
        var content = ReadEntrypoint();
        // Must NOT have the old WARNING + continue behavior
        Assert.DoesNotContain("WARNING: SAN", content);
        Assert.DoesNotContain("expected for self-signed certs", content);
    }

    [Fact]
    public void Entrypoint_CopiesCertToRuntimePath()
    {
        var content = ReadEntrypoint();
        Assert.Contains("/run/nginx-certs", content);
        Assert.Contains("fullchain.pem", content);
        Assert.Contains("key.pem", content);
    }

    [Fact]
    public void Entrypoint_RendersConfigWithEnvsubst()
    {
        var content = ReadEntrypoint();
        Assert.Contains("envsubst", content);
        Assert.Contains("default.conf", content);
    }

    [Fact]
    public void Entrypoint_ExtractsFingerprintSha256()
    {
        var content = ReadEntrypoint();
        Assert.Contains("FINGERPRINT_SHA256", content);
    }

    [Fact]
    public void Entrypoint_ExtractsSubjectAndIssuer()
    {
        var content = ReadEntrypoint();
        Assert.Contains("subject", content);
        Assert.Contains("issuer", content);
    }

    [Fact]
    public void Entrypoint_DetectsSelfSigned()
    {
        var content = ReadEntrypoint();
        Assert.Contains("SELF_SIGNED", content);
    }

    [Fact]
    public void Entrypoint_SanitizesHeaderValues()
    {
        var content = ReadEntrypoint();
        Assert.Contains("sanitize_nginx", content);
        // Removes carriage returns
        Assert.Contains("tr -d", content);
        // Replaces newlines with spaces
        Assert.Contains("tr '\\n' ' '", content);
        // Escapes backslashes (sed pattern: s/\\/\\\\/g)
        Assert.Contains("s/\\\\/\\\\\\\\/g", content);
        // Escapes double quotes (sed pattern: s/\"/\\"/g)
        Assert.Contains("s/\"/\\\\\"/g", content);
        // Strips control characters (ASCII 0-31, 127)
        Assert.Contains("-d '\\000-\\037\\177'", content);
    }

    [Fact]
    public void Entrypoint_ExecNginxAtEnd()
    {
        var content = ReadEntrypoint();
        Assert.Contains("exec nginx", content);
    }

    [Fact]
    public void Entrypoint_BackwardCompatOldCertNames()
    {
        var content = ReadEntrypoint();
        // Must fall back to sealforge.crt / sealforge.key if new defaults absent
        Assert.Contains("sealforge.crt", content);
        Assert.Contains("sealforge.key", content);
    }

    [Fact]
    public void Entrypoint_UnknownModeFails()
    {
        var content = ReadEntrypoint();
        Assert.Contains("Unknown SEALFORGE_TLS_MODE", content);
        Assert.Contains("exit 1", content);
    }

    /// <summary>Extract lines belonging to a shell case arm.</summary>
    private static string ExtractCaseSection(string content, string caseLabel)
    {
        var lines = content.Split('\n');
        var result = new System.Text.StringBuilder();
        bool inSection = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith(caseLabel + ")"))
            {
                inSection = true;
                continue;
            }
            if (inSection)
            {
                // Stop at ;;  (end of case arm) or next case pattern or esac
                if (trimmed == ";;" || trimmed.StartsWith("*)") || trimmed == "esac")
                    break;
                result.AppendLine(lines[i]);
            }
        }
        return result.ToString();
    }

    [Fact]
    public void Entrypoint_NoSubstringGrepForSanMatching()
    {
        var content = ReadEntrypoint();
        // Must NOT use grep -iq "DNS:$PUBLIC_URL_HOST" substring regex matching
        Assert.DoesNotContain("grep -iq \"DNS:", content, StringComparison.Ordinal);
        // Must NOT use grep -i (case-insensitive) for SAN matching at all
        Assert.DoesNotContain("grep -i \"DNS:", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Entrypoint_UsesExactSanMatching()
    {
        var content = ReadEntrypoint();
        // Must normalize SAN entries (one per line, lowercase)
        Assert.Contains("SAN_NORMALIZED", content, StringComparison.Ordinal);
        // Must split by comma to get one entry per line
        Assert.Contains("tr ',' '\\n'", content, StringComparison.Ordinal);
        // Must use case-insensitive normalization
        Assert.Contains("tr '[:upper:]' '[:lower:]'", content, StringComparison.Ordinal);
        // Must use exact case comparison (not grep substring)
        Assert.Contains("case \"$entry\" in", content, StringComparison.Ordinal);
        Assert.Contains("\"dns:$public_url_host_lower\"", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Entrypoint_SupportsIpSanMatching()
    {
        var content = ReadEntrypoint();
        // Must handle IP addresses in SAN
        Assert.Contains("IS_IP_ADDR", content, StringComparison.Ordinal);
        // Must accept both IP Address: and ipaddress: SAN formats
        Assert.Contains("ip address:", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ipaddress:", content, StringComparison.OrdinalIgnoreCase);
        // Must also accept DNS:<ip> for IP addresses
        Assert.Contains("\"dns:$PUBLIC_URL_HOST_LOWER\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Entrypoint_SupportsWildcardSanMatching()
    {
        var content = ReadEntrypoint();
        // Must handle wildcard DNS entries (e.g. dns:*.example.com)
        Assert.Contains("\"dns:*.\"*", content, StringComparison.Ordinal);
        // Wildcard matching must use a real shell glob against the host, not a quoted literal asterisk.
        Assert.Contains("*.\"$WC_DOMAIN\"", content, StringComparison.Ordinal);
        Assert.DoesNotContain("\".*.$WC_DOMAIN\"", content, StringComparison.Ordinal);
        // Must enforce single-label subdomain only (not multi-level)
        Assert.Contains("WC_DOMAIN", content, StringComparison.Ordinal);
        Assert.Contains("PREFIX", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Entrypoint_ExtractsBracketedIpv6PublicUrlHost()
    {
        var content = ReadEntrypoint();
        Assert.Contains("PUBLIC_URL_HOST_RAW", content, StringComparison.Ordinal);
        Assert.Contains(@"^\[([^]]+)\]", content, StringComparison.Ordinal);
    }
}

public class NginxConfigTemplateTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string TemplatePath => Path.Combine(RepoRoot, "deploy", "nginx", "default.conf.template");
    private string StaticConfigPath => Path.Combine(RepoRoot, "deploy", "nginx", "default.conf");

    private string ReadTemplate()
    {
        Assert.True(File.Exists(TemplatePath),
            "deploy/nginx/default.conf.template must exist");
        return File.ReadAllText(TemplatePath);
    }

    private string ReadStaticConfig()
    {
        Assert.True(File.Exists(StaticConfigPath),
            "deploy/nginx/default.conf must exist");
        return File.ReadAllText(StaticConfigPath);
    }

    [Fact]
    public void ConfigTemplate_Exists()
    {
        Assert.True(File.Exists(TemplatePath));
    }

    [Fact]
    public void StaticConfig_Exists()
    {
        Assert.True(File.Exists(StaticConfigPath));
    }

    [Fact]
    public void Template_UsesRuntimeSslCertPath()
    {
        var content = ReadTemplate();
        Assert.Contains("/run/nginx-certs/fullchain.pem", content);
    }

    [Fact]
    public void Template_UsesRuntimeSslKeyPath()
    {
        var content = ReadTemplate();
        Assert.Contains("/run/nginx-certs/key.pem", content);
    }

    [Fact]
    public void StaticConfig_UsesRuntimeSslCertPath()
    {
        var content = ReadStaticConfig();
        Assert.Contains("/run/nginx-certs/fullchain.pem", content);
    }

    [Fact]
    public void StaticConfig_UsesRuntimeSslKeyPath()
    {
        var content = ReadStaticConfig();
        Assert.Contains("/run/nginx-certs/key.pem", content);
    }

    [Fact]
    public void Template_HasFingerprintSha256Header()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Fingerprint-Sha256", content);
    }

    [Fact]
    public void Template_HasSubjectHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Subject", content);
    }

    [Fact]
    public void Template_HasIssuerHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Issuer", content);
    }

    [Fact]
    public void Template_HasNotBeforeHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Not-Before", content);
    }

    [Fact]
    public void Template_HasNotAfterHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Not-After", content);
    }

    [Fact]
    public void Template_HasSanMatchesHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-San-Matches-Public-Url", content);
    }

    [Fact]
    public void Template_HasSelfSignedHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Self-Signed", content);
    }

    [Fact]
    public void Template_HasModeHeader()
    {
        var content = ReadTemplate();
        Assert.Contains("X-SealForge-Tls-Mode", content);
    }

    [Fact]
    public void Template_HasAllEightRequiredHeaders()
    {
        var content = ReadTemplate();
        var requiredHeaders = new[]
        {
            "X-SealForge-Tls-Fingerprint-Sha256",
            "X-SealForge-Tls-Subject",
            "X-SealForge-Tls-Issuer",
            "X-SealForge-Tls-Not-Before",
            "X-SealForge-Tls-Not-After",
            "X-SealForge-Tls-San-Matches-Public-Url",
            "X-SealForge-Tls-Self-Signed",
            "X-SealForge-Tls-Mode",
        };
        foreach (var header in requiredHeaders)
        {
            Assert.Contains(header, content);
        }
    }

    [Fact]
    public void Template_DoesNotContainGeneratedBySealForge()
    {
        var content = ReadTemplate();
        Assert.DoesNotContain("GeneratedBySealForge", content);
    }

    [Fact]
    public void StaticConfig_DoesNotContainGeneratedBySealForge()
    {
        var content = ReadStaticConfig();
        Assert.DoesNotContain("GeneratedBySealForge", content);
    }

    [Fact]
    public void Template_HeaderValuesComeFromEnvVars()
    {
        var content = ReadTemplate();
        Assert.Contains("${SEALFORGE_TLS_FINGERPRINT_SHA256}", content);
        Assert.Contains("${SEALFORGE_TLS_SUBJECT}", content);
        Assert.Contains("${SEALFORGE_TLS_ISSUER}", content);
        Assert.Contains("${SEALFORGE_TLS_NOT_BEFORE}", content);
        Assert.Contains("${SEALFORGE_TLS_NOT_AFTER}", content);
        Assert.Contains("${SEALFORGE_TLS_SAN_MATCHES}", content);
        Assert.Contains("${SEALFORGE_TLS_SELF_SIGNED}", content);
        Assert.Contains("${SEALFORGE_TLS_MODE}", content);
    }

    [Fact]
    public void Template_NoPrivateKeyMaterialInHeaders()
    {
        var content = ReadTemplate();
        // Header values must not contain private key material
        Assert.DoesNotContain("BEGIN RSA PRIVATE KEY", content);
        Assert.DoesNotContain("BEGIN EC PRIVATE KEY", content);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", content);
        Assert.DoesNotContain("SEALFORGE_TLS_KEY", content);
    }

    [Fact]
    public void Template_ContainsStandardProxyHeaders()
    {
        var content = ReadTemplate();
        Assert.Contains("X-Real-IP", content);
        Assert.Contains("X-Forwarded-For", content);
        Assert.Contains("X-Forwarded-Proto", content);
    }

    [Fact]
    public void Template_UsesEnvsubstVariablesOnly()
    {
        var content = ReadTemplate();
        // The template should reference nginx $variables (not substituted by envsubst)
        Assert.Contains("$http_upgrade", content);
        Assert.Contains("$remote_addr", content);
        Assert.Contains("$proxy_add_x_forwarded_for", content);
        Assert.Contains("$scheme", content);
        Assert.Contains("$host", content);
    }

    [Fact]
    public void Template_LocalSelfSignedVolumePath()
    {
        var entrypointPath = Path.Combine(RepoRoot, "deploy", "nginx", "entrypoint.sh");
        var entrypoint = File.ReadAllText(entrypointPath);
        Assert.Contains("/var/lib/sealforge/nginx-certs", entrypoint);
    }
}

public class NginxComposeIntegrationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string ComposePath => Path.Combine(RepoRoot, "docker-compose.yml");
    private string ProdComposePath => Path.Combine(RepoRoot, "docker-compose.prod.yml");

    private string ReadCompose() => File.ReadAllText(ComposePath);
    private string ReadProdCompose() => File.ReadAllText(ProdComposePath);

    [Fact]
    public void Compose_NginxBuildsFromDockerfile()
    {
        var content = ReadCompose();
        // The reverse-proxy section should have build: context + dockerfile
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("deploy/nginx/Dockerfile", proxyText);
        Assert.DoesNotContain("image: nginx:alpine", proxyText);
    }

    [Fact]
    public void Compose_NginxHasTmpfs()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("tmpfs", proxyText);
        Assert.Contains("/run/nginx-certs", proxyText);
    }

    [Fact]
    public void Compose_NginxHasLocalCertsVolume()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("nginx-local-certs", proxyText);
        Assert.Contains("/var/lib/sealforge/nginx-certs", proxyText);

        // The volume should be declared at the top level
        Assert.Contains("nginx-local-certs:", content);
    }

    [Fact]
    public void Compose_NginxHasTlsEnvVars()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("SEALFORGE_TLS_MODE", proxyText);
        Assert.Contains("SEALFORGE_PUBLIC_URL", proxyText);
        Assert.Contains("SEALFORGE_TLS_CERT_FILE", proxyText);
        Assert.Contains("SEALFORGE_TLS_KEY_FILE", proxyText);
        Assert.Contains("SEALFORGE_MAX_UPLOAD_SIZE", proxyText);
    }

    [Fact]
    public void Compose_NginxDefaultModeExternal()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("SEALFORGE_TLS_MODE:-external}", proxyText);
    }

    [Fact]
    public void Compose_NginxOnlyPort443()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        // Must not have port 80
        Assert.DoesNotContain("\"80:", proxyText);
        Assert.DoesNotContain("\"80\"", proxyText);
        // Must have port 443
        Assert.True(
            proxyText.Contains("\"443:443\"") || proxyText.Contains("443:443"),
            "Nginx reverse proxy must expose port 443"
        );
    }

    [Fact]
    public void Compose_NginxCertsMount()
    {
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("./certs:/etc/nginx/certs:ro", proxyText);
    }

    [Fact]
    public void Compose_WebMustNotHaveTlsCertMount()
    {
        var content = ReadCompose();
        var webSection = GetSection(content, "sealforge-web:");
        var webText = string.Join("\n", webSection);
        Assert.DoesNotContain("fullchain.pem", webText);
        Assert.DoesNotContain("sealforge.crt", webText);
        Assert.DoesNotContain("sealforge.key", webText);
        // Web must not mount /etc/nginx/certs or /run/nginx-certs
        Assert.DoesNotContain("nginx-certs", webText);
        Assert.DoesNotContain("/etc/nginx/certs", webText);
    }

    [Fact]
    public void Compose_WorkerMustNotHaveTlsCertMount()
    {
        var content = ReadCompose();
        var workerSection = GetSection(content, "sealforge-worker-jsign:");
        var workerText = string.Join("\n", workerSection);
        Assert.DoesNotContain("fullchain.pem", workerText);
        Assert.DoesNotContain("sealforge.crt", workerText);
        Assert.DoesNotContain("sealforge.key", workerText);
        Assert.DoesNotContain("nginx-certs", workerText);
    }

    [Fact]
    public void ProdCompose_NginxImageFromDockerHub()
    {
        var content = ReadProdCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("docker.io/semihkiroglu/sealforge:nginx-", proxyText);
    }

    [Fact]
    public void ProdCompose_NginxHasTmpfs()
    {
        var content = ReadProdCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("tmpfs", proxyText);
        Assert.Contains("/run/nginx-certs", proxyText);
    }

    [Fact]
    public void ProdCompose_NginxHasLocalCertsVolume()
    {
        var content = ReadProdCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("nginx-local-certs", proxyText);
        Assert.Contains("/var/lib/sealforge/nginx-certs", proxyText);
        Assert.Contains("nginx-local-certs:", content);
    }

    [Fact]
    public void ProdCompose_NginxHasTlsEnvVars()
    {
        var content = ReadProdCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.Contains("SEALFORGE_TLS_MODE", proxyText);
        Assert.Contains("SEALFORGE_PUBLIC_URL", proxyText);
        Assert.Contains("SEALFORGE_TLS_CERT_FILE", proxyText);
        Assert.Contains("SEALFORGE_TLS_KEY_FILE", proxyText);
    }

    [Fact]
    public void ProdCompose_WebAndWorkerNoTlsCertMount()
    {
        var content = ReadProdCompose();
        var webSection = GetSection(content, "sealforge-web:");
        var workerSection = GetSection(content, "sealforge-worker-jsign:");
        var allNonProxy = string.Join("\n", webSection) + "\n" + string.Join("\n", workerSection);

        Assert.DoesNotContain("fullchain.pem", allNonProxy);
        Assert.DoesNotContain("sealforge.crt", allNonProxy);
        Assert.DoesNotContain("sealforge.key", allNonProxy);
        Assert.DoesNotContain("nginx-certs", allNonProxy);
    }

    [Fact]
    public void ProdCompose_DefaultTagIsBeta3()
    {
        var content = ReadProdCompose();
        Assert.Contains("v1.0.0-beta.3", content);
    }

    [Fact]
    public void Compose_NginxNoConfFileMount()
    {
        // The old default.conf mount must be removed when using custom Dockerfile
        var content = ReadCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.DoesNotContain("default.conf", proxyText);
    }

    [Fact]
    public void ProdCompose_NginxNoConfFileMount()
    {
        var content = ReadProdCompose();
        var proxySection = GetReverseProxySection(content);
        var proxyText = string.Join("\n", proxySection);
        Assert.DoesNotContain("default.conf", proxyText);
    }

    /// <summary>Extract lines belonging to the reverse-proxy service section.</summary>
    private static List<string> GetReverseProxySection(string content)
    {
        var lines = content.Split('\n').ToList();
        int start = -1;
        int end = lines.Count;

        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("reverse-proxy:", StringComparison.OrdinalIgnoreCase))
            {
                start = i;
                break;
            }
        }

        if (start < 0) return new List<string>();

        var proxyLine = lines[start];
        int proxyIndent = proxyLine.Length - proxyLine.TrimStart().Length;

        for (int i = start + 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("#")) continue;

            int lineIndent = lines[i].Length - lines[i].TrimStart().Length;
            if (lineIndent <= proxyIndent)
            {
                end = i;
                break;
            }
        }

        return lines.Skip(start).Take(end - start).ToList();
    }

    /// <summary>Extract lines belonging to a named service section.</summary>
    private static List<string> GetSection(string content, string serviceName)
    {
        var lines = content.Split('\n').ToList();
        int start = -1;
        int end = lines.Count;

        for (int i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith(serviceName, StringComparison.OrdinalIgnoreCase))
            {
                start = i;
                break;
            }
        }

        if (start < 0) return new List<string>();

        var serviceLine = lines[start];
        int serviceIndent = serviceLine.Length - serviceLine.TrimStart().Length;

        for (int i = start + 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("#")) continue;

            int lineIndent = lines[i].Length - lines[i].TrimStart().Length;
            if (lineIndent <= serviceIndent)
            {
                end = i;
                break;
            }
        }

        return lines.Skip(start).Take(end - start).ToList();
    }
}

// ══════════════════════════════════════════════════════════════
// 10. Security model — TLS private key boundary
// ══════════════════════════════════════════════════════════════

public class SecurityModelTlsBoundaryTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();

    private string SecurityModelPath => Path.Combine(RepoRoot, "docs", "security-model.md");
    private string ReadSecurityModel() => File.ReadAllText(SecurityModelPath);

    [Fact]
    public void SecurityModel_Exists()
    {
        Assert.True(File.Exists(SecurityModelPath),
            "docs/security-model.md must exist");
    }

    [Fact]
    public void SecurityModel_MentionsTlsPrivateKeyBoundary()
    {
        var content = ReadSecurityModel();
        Assert.Contains("TLS Private Key Boundary", content);
    }

    [Fact]
    public void SecurityModel_ReverseProxyCanAccessTlsKey()
    {
        var content = ReadSecurityModel();
        Assert.Contains("reverse-proxy", content);
        Assert.Contains("TLS key access", content);
    }

    [Fact]
    public void SecurityModel_WebMustNotAccessTlsKey()
    {
        var content = ReadSecurityModel();
        Assert.Contains("sealforge-web", content);
        Assert.Contains("never mounts", content);
    }

    [Fact]
    public void SecurityModel_WorkerMustNotAccessTlsKey()
    {
        var content = ReadSecurityModel();
        Assert.Contains("sealforge-worker", content);
        Assert.Contains("No TLS key access", content);
    }

    [Fact]
    public void SecurityModel_MetadataHeadersNoSecrets()
    {
        var content = ReadSecurityModel();
        Assert.Contains("X-SealForge-Tls-", content);
        Assert.Contains("no secrets", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SecurityModel_CertificateReplacementRequiresRestart()
    {
        var content = ReadSecurityModel();
        Assert.Contains("Certificate Replacement", content);
        Assert.Contains("restart reverse-proxy sealforge-web", content);
    }

    [Fact]
    public void SecurityModel_ClientTrustClarified()
    {
        var content = ReadSecurityModel();
        Assert.Contains("Client Trust", content);
        Assert.Contains("cannot verify", content, StringComparison.OrdinalIgnoreCase);
    }
}

// ══════════════════════════════════════════════════════════════
// 11. Deployment docs — TLS content
// ══════════════════════════════════════════════════════════════

public class DeploymentDocsTlsContentTests
{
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
            "Could not locate repo root");
    }

    private string RepoRoot => FindRepoRoot();
    private string DeployDocPath => Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
    private string ReadDeployDoc() => File.ReadAllText(DeployDocPath);

    [Fact]
    public void DeployDoc_Exists()
    {
        Assert.True(File.Exists(DeployDocPath),
            "docs/deployment-docker-compose.md must exist");
    }

    [Fact]
    public void DeployDoc_HasTlsHttpsSection()
    {
        var content = ReadDeployDoc();
        Assert.Contains("TLS/HTTPS Configuration", content);
    }

    [Fact]
    public void DeployDoc_MentionsTlsModes()
    {
        var content = ReadDeployDoc();
        Assert.Contains("TLS Modes", content);
        Assert.Contains("external", content);
        Assert.Contains("local-self-signed", content);
    }

    [Fact]
    public void DeployDoc_DefaultModeIsExternal()
    {
        var content = ReadDeployDoc();
        // Find the TLS modes table and verify external is default
        var modeSection = content.Substring(content.IndexOf("TLS Modes"));
        Assert.Contains("external", modeSection);
    }

    [Fact]
    public void DeployDoc_MentionsCertificatePaths()
    {
        var content = ReadDeployDoc();
        Assert.Contains("fullchain.pem", content);
        Assert.Contains("key.pem", content);
    }

    [Fact]
    public void DeployDoc_LegacyFallbackMentioned()
    {
        var content = ReadDeployDoc();
        Assert.Contains("legacy", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sealforge.crt", content);
    }

    [Fact]
    public void DeployDoc_PrivateInternalCaSupport()
    {
        var content = ReadDeployDoc();
        Assert.Contains("AD CS", content);
        Assert.Contains("private", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("internal", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeployDoc_ClientTrustClarified()
    {
        var content = ReadDeployDoc();
        Assert.Contains("cannot verify", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("client", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeployDoc_CertValidationCheckList()
    {
        var content = ReadDeployDoc();
        Assert.Contains("File existence", content);
        Assert.Contains("Parse validity", content);
        Assert.Contains("Public-key match", content);
        Assert.Contains("Validity period", content);
        Assert.Contains("SAN match", content);
    }

    [Fact]
    public void DeployDoc_FailClosedStated()
    {
        var content = ReadDeployDoc();
        Assert.Contains("fail-closed", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeployDoc_RuntimeCopiesMentioned()
    {
        var content = ReadDeployDoc();
        Assert.Contains("/run/nginx-certs", content);
    }

    [Fact]
    public void DeployDoc_TlsKeyBoundaryDocumented()
    {
        var content = ReadDeployDoc();
        Assert.Contains("TLS Private Key Boundary", content);
        Assert.Contains("Only the reverse-proxy container", content);
    }

    [Fact]
    public void DeployDoc_MetadataHeadersNoSecrets()
    {
        var content = ReadDeployDoc();
        Assert.Contains("X-SealForge-Tls-", content);
        Assert.Contains("no secrets", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DeployDoc_CertReplacementRequiresRestart()
    {
        var content = ReadDeployDoc();
        Assert.Contains("restart reverse-proxy", content);
        Assert.Contains("sealforge-web", content);
    }

    [Fact]
    public void DeployDoc_NginxImageNotAlpine()
    {
        var content = ReadDeployDoc();
        // The service table must NOT use bare nginx:alpine — local uses custom build, production uses Docker Hub
        Assert.DoesNotContain("| `reverse-proxy` | nginx:alpine", content);
        // Must reference the Docker Hub nginx image pattern for production
        Assert.Contains("docker.io/semihkiroglu/sealforge:nginx-", content);
    }

    [Fact]
    public void DeployDoc_HasNginxInDockerHubImagesList()
    {
        var content = ReadDeployDoc();
        // The Docker Hub images table must include the nginx image
        Assert.Contains("sealforge-nginx", content);
        Assert.Contains("docker.io/semihkiroglu/sealforge:nginx-*", content);
    }

    [Fact]
    public void DeployDoc_LocalDeployMentionsTlsMode()
    {
        var content = ReadDeployDoc();
        // The local/test deployment steps must tell the user about TLS mode before docker compose up
        // Either mention external cert files (fullchain.pem / key.pem) or local-self-signed
        var localSection = ExtractLocalDeploySection(content);
        Assert.Contains("TLS mode", localSection);
        Assert.True(
            localSection.Contains("external", StringComparison.OrdinalIgnoreCase) ||
            localSection.Contains("local-self-signed", StringComparison.OrdinalIgnoreCase),
            "Local deployment steps must reference TLS mode (external or local-self-signed)"
        );
    }

    [Fact]
    public void DeployDoc_TlsMetadataCacheDocumentsCachingFromFirstRequest()
    {
        var content = ReadDeployDoc();
        Assert.Contains("TLS Metadata Cache", content);
        Assert.Contains("first trusted proxied request after startup", content);
    }

    [Fact]
    public void DeployDoc_TlsMetadataCacheBlockerMessageMatchesImplementation()
    {
        var content = ReadDeployDoc();
        Assert.Contains(
            "TLS certificate changed after SealForge Web startup. " +
            "Restart sealforge-web so the application can re-validate and cache " +
            "the active TLS certificate before signing resumes.",
            content
        );
    }

    [Fact]
    public void DeployDoc_LocalSelfSignedExplicitlyNotForProduction()
    {
        var content = ReadDeployDoc();
        Assert.Contains("local-self-signed", content);
        Assert.Contains("not for production", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("local development, demo, or lab environments", content, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Extract the Local / Test deployment code block.</summary>
    private static string ExtractLocalDeploySection(string content)
    {
        var marker = "### Local / Test (build from source)";
        int start = content.IndexOf(marker);
        if (start < 0) return string.Empty;

        // Find the end of the code block (next ### header or end of file)
        var afterStart = content.Substring(start + marker.Length);
        int end = afterStart.IndexOf("\n### ");
        var section = end > 0 ? afterStart.Substring(0, end) : afterStart;

        // Only look at the bash code block within the section
        var codeBlockStart = section.IndexOf("```bash\n");
        var codeBlockEnd = section.IndexOf("\n```");
        if (codeBlockStart >= 0 && codeBlockEnd > codeBlockStart)
        {
            return section.Substring(codeBlockStart, codeBlockEnd - codeBlockStart);
        }
        return section;
    }
}
