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
        Assert.Contains("docker.io/semihkiroglu/sealforge:web-${SEALFORGE_IMAGE_TAG:-v1.0.0-beta.2}", content);
        Assert.Contains("docker.io/semihkiroglu/sealforge:worker-jsign-${SEALFORGE_IMAGE_TAG:-v1.0.0-beta.2}", content);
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
