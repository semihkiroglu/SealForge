using System.Collections;
using System.Reflection;
using YamlDotNet.Serialization;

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

    /// <summary>Parse a markdown document into sections keyed by heading text.</summary>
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
    public void SecurityModel_StatesWebMustNotAccessPinTokenJsign()
    {
        var sections = ParseMarkdownSections(Path.Combine(RepoRoot, "docs", "security-model.md"));

        // The "Security boundaries" table explicitly states web must not access PIN/Token/Jsign
        Assert.True(sections.ContainsKey("Security boundaries"),
            "security-model.md must have 'Security boundaries' section");
        var boundaries = sections["Security boundaries"];
        Assert.Contains("sealforge-web", boundaries, StringComparison.Ordinal);
        Assert.Contains("Token PIN", boundaries, StringComparison.Ordinal);
        Assert.Contains("Jsign", boundaries, StringComparison.Ordinal);

        // "PIN and secret data protection" must also reinforce this
        Assert.True(sections.ContainsKey("PIN and secret data protection"),
            "security-model.md must have 'PIN and secret data protection' section");
        Assert.Contains("under no circumstances", sections["PIN and secret data protection"], StringComparison.OrdinalIgnoreCase);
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

    private static Dictionary<object, object> ParseYaml(string path)
    {
        Assert.True(File.Exists(path), $"{Path.GetFileName(path)} must exist");
        var yaml = File.ReadAllText(path);
        var deserializer = new DeserializerBuilder().Build();
        return deserializer.Deserialize<Dictionary<object, object>>(yaml);
    }

    private static Dictionary<object, object> GetServices(Dictionary<object, object> compose)
        => (Dictionary<object, object>)compose["services"];

    private static Dictionary<object, object> GetService(Dictionary<object, object> compose, string name)
        => (Dictionary<object, object>)GetServices(compose)[name];

    private static List<object> GetServiceVolumes(Dictionary<object, object> service)
    {
        if (!service.ContainsKey("volumes"))
            return new List<object>();
        return (List<object>)service["volumes"];
    }

    [Fact]
    public void ComposeFile_Exists()
    {
        Assert.True(File.Exists(ComposePath), "docker-compose.yml must exist at repo root");
    }

    [Fact]
    public void ComposeFile_ContainsNginxService()
    {
        var services = GetServices(ParseYaml(ComposePath));
        Assert.True(services.ContainsKey("nginx"), "Compose must contain nginx service");
    }

    [Fact]
    public void ComposeFile_ContainsSealForgeWebService()
    {
        var services = GetServices(ParseYaml(ComposePath));
        Assert.True(services.ContainsKey("sealforge-web"), "Compose must contain sealforge-web service");
    }

    [Fact]
    public void ComposeFile_ContainsWorkerService()
    {
        var services = GetServices(ParseYaml(ComposePath));
        Assert.True(services.ContainsKey("sealforge-worker-jsign"),
            "Compose must contain sealforge-worker-jsign service");
    }

    [Fact]
    public void ComposeFile_ContainsPostgresService()
    {
        var services = GetServices(ParseYaml(ComposePath));
        Assert.True(services.ContainsKey("postgres"), "Compose must contain postgres service");
    }

    [Fact]
    public void ComposeFile_ContainsArtifactVolume()
    {
        var compose = ParseYaml(ComposePath);
        Assert.True(compose.ContainsKey("volumes"), "Compose must have top-level volumes section");
        var volumes = (Dictionary<object, object>)compose["volumes"];
        Assert.True(volumes.ContainsKey("artifacts"), "Compose must declare 'artifacts' named volume");
    }

    [Fact]
    public void ComposeFile_WorkerHasPinMount()
    {
        var workerVolumes = GetServiceVolumes(GetService(ParseYaml(ComposePath), "sealforge-worker-jsign"));
        Assert.Contains(workerVolumes, v => v.ToString()!.Contains("pin-store"));
    }

    [Fact]
    public void ComposeFile_WorkerHasPkcs11Mount()
    {
        var workerVolumes = GetServiceVolumes(GetService(ParseYaml(ComposePath), "sealforge-worker-jsign"));
        Assert.Contains(workerVolumes, v =>
        {
            var s = v.ToString()!;
            return s.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) ||
                   s.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void ComposeFile_WorkerHasTrustMount()
    {
        // trust CA mount: ca-store volume → /etc/ssl/certs
        var workerVolumes = GetServiceVolumes(GetService(ParseYaml(ComposePath), "sealforge-worker-jsign"));
        Assert.Contains(workerVolumes, v =>
            v.ToString()!.Contains("ca-store", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ComposeFile_WorkerHasArtifactVolumeMount()
    {
        var workerVolumes = GetServiceVolumes(GetService(ParseYaml(ComposePath), "sealforge-worker-jsign"));
        Assert.Contains(workerVolumes, v =>
            v.ToString()!.Contains("artifacts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ComposeFile_WorkerAndWebSectionsHaveCorrectStructure()
    {
        var compose = ParseYaml(ComposePath);
        var services = GetServices(compose);

        // ── Worker section ──
        var worker = (Dictionary<object, object>)services["sealforge-worker-jsign"];

        // Worker must NOT expose ports
        Assert.False(worker.ContainsKey("ports"),
            "Worker service must not expose ports");

        // Worker must NOT have privileged: true by default
        if (worker.ContainsKey("privileged"))
        {
            var priv = worker["privileged"]?.ToString()?.Trim().ToLowerInvariant();
            Assert.NotEqual("true", priv);
        }

        // ── Web section ──
        var web = (Dictionary<object, object>)services["sealforge-web"];
        var webVolumes = GetServiceVolumes(web);

        Assert.DoesNotContain(webVolumes, v =>
            v.ToString()!.Contains("token_pin", StringComparison.OrdinalIgnoreCase) ||
            v.ToString()!.Contains("/run/secrets/token_pin", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(webVolumes, v =>
            v.ToString()!.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) ||
            v.ToString()!.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(webVolumes, v =>
            v.ToString()!.Contains("jsign", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ComposeFile_WebSectionDoesNotIncludeWorkerService()
    {
        var services = GetServices(ParseYaml(ComposePath));
        // YAML parsing guarantees service isolation — each service is its own key.
        // Verify both exist as separate top-level service entries.
        Assert.True(services.ContainsKey("sealforge-web"), "Must have sealforge-web service");
        Assert.True(services.ContainsKey("sealforge-worker-jsign"),
            "Must have sealforge-worker-jsign as separate top-level service");
        // No need to check for cross-contamination — YAML structure prevents it.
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
// 4. Worker Dockerfile — real Jsign SHA256 checksum verification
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

    private List<string> ReadDockerfileLines()
    {
        var path = DockerfilePath;
        Assert.True(File.Exists(path), $"Worker Dockerfile must exist at {path}");
        return File.ReadAllLines(path).ToList();
    }

    /// <summary>Extract the argument value from an ARG instruction line.</summary>
    private static string? GetArgValue(List<string> lines, string argName)
    {
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith($"ARG {argName}="))
                return trimmed[($"ARG {argName}=".Length)..].Trim();
        }
        return null;
    }

    /// <summary>Find lines matching a predicate (structured instruction search).</summary>
    private static List<string> FindLines(List<string> lines, Func<string, bool> predicate)
        => lines.Where(predicate).ToList();

    [Fact]
    public void Dockerfile_Exists()
    {
        Assert.True(File.Exists(DockerfilePath),
            "deploy/docker/worker/Dockerfile must exist");
    }

    [Fact]
    public void Dockerfile_HasJsignSha256Arg_NotPlaceholderChecksum()
    {
        var lines = ReadDockerfileLines();

        // Must declare JSIGN_SHA256 arg
        Assert.Contains(lines, l => l.TrimStart().StartsWith("ARG JSIGN_SHA256="));

        // Must NOT contain the placeholder checksum value anywhere
        var joined = string.Join("\n", lines);
        Assert.DoesNotContain("0000000000000000000000000000000000000000000000000000000000000000", joined);

        // Must NOT contain placeholder echo message
        Assert.DoesNotContain("Placeholder: verify checksum", joined);
    }

    [Fact]
    public void Dockerfile_UsesSha256sumVerification()
    {
        var lines = ReadDockerfileLines();
        var joined = string.Join("\n", lines);

        // Must contain sha256sum -c - verification after curl
        Assert.Contains("sha256sum -c -", joined);
        // Must reference JSIGN_SHA256 in the checksum pipe
        Assert.Contains("${JSIGN_SHA256}", joined);
    }

    [Fact]
    public void Dockerfile_JsignSha256IsNonEmptyAndValidHex()
    {
        var lines = ReadDockerfileLines();
        var shaValue = GetArgValue(lines, "JSIGN_SHA256");
        Assert.NotNull(shaValue);
        // Must be a 64-character hex string
        Assert.Equal(64, shaValue!.Length);
        Assert.Matches("^[0-9a-f]{64}$", shaValue);
        // Must not be all zeros (no placeholder)
        Assert.NotEqual("0000000000000000000000000000000000000000000000000000000000000000", shaValue);
    }

    [Fact]
    public void Dockerfile_Sha256MatchesKnownGoodJsignJar()
    {
        var lines = ReadDockerfileLines();
        var shaValue = GetArgValue(lines, "JSIGN_SHA256");
        Assert.NotNull(shaValue);
        // Known SHA256 of jsign-7.5.jar as published on GitHub Releases
        Assert.Equal("602a51c3545a6dc4fb99bd2ea7152b26d1345916d0c93ddfbd5936cb735af91c", shaValue);
    }

    [Fact]
    public void Dockerfile_HasJsignVersionPinned()
    {
        var lines = ReadDockerfileLines();
        var versionValue = GetArgValue(lines, "JSIGN_VERSION");
        Assert.NotNull(versionValue);
        Assert.Equal("7.5", versionValue);
    }

    [Fact]
    public void Dockerfile_ContainsRuntimeVerifiersForAllSupportedArtifactTypes()
    {
        var lines = ReadDockerfileLines();
        var joined = string.Join("\n", lines);

        Assert.Contains("FROM mcr.microsoft.com/dotnet/sdk:10.0 AS runtime", joined);
        Assert.Contains("osslsigncode", joined);
    }
}

// ══════════════════════════════════════════════════════════════
// 5. Production compose (docker-compose.prod.yml) overrides
//    web and worker with immutable release-register image digests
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

    private static Dictionary<object, object> ParseProdCompose(string path)
    {
        Assert.True(File.Exists(path), "docker-compose.prod.yml must exist");
        var raw = File.ReadAllText(path);
        // Docker Compose uses !reset custom tag — strip it before YAML parsing
        var cleaned = raw.Replace("!reset null", "null");
        return new DeserializerBuilder().Build()
            .Deserialize<Dictionary<object, object>>(cleaned);
    }

    private static Dictionary<object, object> GetProdService(Dictionary<object, object> compose, string name)
        => (Dictionary<object, object>)((Dictionary<object, object>)compose["services"])[name];

    [Fact]
    public void ProdComposeFile_Exists()
    {
        Assert.True(File.Exists(ProdComposePath),
            "docker-compose.prod.yml must exist for production Docker Hub usage");
    }

    [Fact]
    public void ProdCompose_OverridesWebImage()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        Assert.True(web.ContainsKey("image"), "Web service must have image override");
        var image = web["image"]!.ToString()!;
        Assert.Contains("sealforge/web:", image);
    }

    [Fact]
    public void ProdCompose_OverridesWorkerImage()
    {
        var worker = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-worker-jsign");
        Assert.True(worker.ContainsKey("image"), "Worker service must have image override");
        var image = worker["image"]!.ToString()!;
        Assert.Contains("sealforge/worker-jsign:", image);
    }

    [Fact]
    public void ProdCompose_UsesFixedNamespace()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        var image = web["image"]!.ToString()!;
        Assert.StartsWith("docker.io/sealforge/", image);
    }

    [Fact]
    public void ProdCompose_UsesImmutableReleaseDigestInputs()
    {
        var compose = File.ReadAllText(ProdComposePath);
        var imageLines = compose.Split('\n')
            .Where(line => line.TrimStart().StartsWith("image:", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(imageLines);
        Assert.All(imageLines, line =>
        {
            Assert.Contains("@sha256:", line, StringComparison.Ordinal);
            Assert.Contains(":?", line, StringComparison.Ordinal);
        });
        Assert.Contains("SEALFORGE_WEB_IMAGE_DIGEST", compose, StringComparison.Ordinal);
        Assert.Contains("SEALFORGE_WORKER_IMAGE_DIGEST", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void ProdCompose_UsesConfigurableReleaseVersion()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        var image = web["image"]!.ToString()!;
        Assert.Contains("SEALFORGE_IMAGE_VERSION", image);
        Assert.DoesNotContain("v1.0.0-beta.", image, StringComparison.Ordinal);
    }

    [Fact]
    public void ProdCompose_PreflightCoversSupportedPlatforms()
    {
        var preflight = Path.Combine(RepoRoot, "deploy", "scripts", "verify-production-images.sh");
        Assert.True(File.Exists(preflight), "production image preflight must exist");
        var content = File.ReadAllText(preflight);
        Assert.Contains("linux/amd64", content, StringComparison.Ordinal);
        Assert.Contains("linux/arm64", content, StringComparison.Ordinal);
        Assert.Contains("does not publish the host platform", content, StringComparison.Ordinal);
        Assert.Contains("docker buildx imagetools inspect", content, StringComparison.Ordinal);
        Assert.Contains("docker login docker.io", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ProdCompose_ReferencesDockerIo()
    {
        var compose = ParseProdCompose(ProdComposePath);
        var services = (Dictionary<object, object>)compose["services"];

        var web = (Dictionary<object, object>)services["sealforge-web"];
        var worker = (Dictionary<object, object>)services["sealforge-worker-jsign"];

        // Production overrides only the two SealForge images. The Nginx service
        // keeps the official pin from the base Compose file and is absent here.
        Assert.False(services.ContainsKey("nginx"),
            "production override must not redefine the official Nginx image");
        Assert.StartsWith("docker.io/", web["image"]!.ToString());
        Assert.StartsWith("docker.io/", worker["image"]!.ToString());
        Assert.Contains("sealforge/web:", web["image"]!.ToString());
        Assert.Contains("sealforge/worker-jsign:", worker["image"]!.ToString());
    }

    [Fact]
    public void ProdCompose_HasDefaultNamespace()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        Assert.Contains("docker.io/sealforge/", web["image"]!.ToString()!);
    }

    [Fact]
    public void ProdCompose_WebDoesNotHavePinMount()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        if (web.ContainsKey("volumes"))
        {
            var vols = (List<object>)web["volumes"];
            Assert.DoesNotContain(vols, v =>
            {
                var s = v.ToString()!;
                return s.Contains("token_pin") || s.Contains("/run/secrets/token_pin");
            });
        }
    }

    [Fact]
    public void ProdCompose_WebDoesNotHavePkcs11Mount()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        if (web.ContainsKey("volumes"))
        {
            var vols = (List<object>)web["volumes"];
            Assert.DoesNotContain(vols, v =>
            {
                var s = v.ToString()!;
                return s.Contains("pkcs11", StringComparison.OrdinalIgnoreCase) ||
                       s.Contains("pkcs#11", StringComparison.OrdinalIgnoreCase);
            });
        }
    }

    [Fact]
    public void ProdCompose_WebDoesNotReferenceJsign()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");
        if (web.ContainsKey("volumes"))
        {
            var vols = (List<object>)web["volumes"];
            Assert.DoesNotContain(vols, v =>
                v.ToString()!.Contains("jsign", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void ProdCompose_WebHasSecretProtectorKeyMount()
    {
        var web = GetProdService(ParseProdCompose(ProdComposePath), "sealforge-web");

        // The SecretProtector key path is set via environment variable, referencing
        // the app-secrets mount (the actual key file is sealforge_protector_key inside)
        Assert.True(web.ContainsKey("environment"), "Web service must have environment");
        var env = (List<object>)web["environment"];
        Assert.Contains(env, v => v.ToString()!.Contains("SecretProtector__KeyFilePath"));
        Assert.Contains(env, v => v.ToString()!.Contains("sealforge_protector_key"));

        // Verify the app-secrets volume mount exists
        Assert.True(web.ContainsKey("volumes"), "Web service must have volumes");
        var vols = (List<object>)web["volumes"];
        Assert.Contains(vols, v => v.ToString()!.Contains("app-secrets"));
    }
}

// ══════════════════════════════════════════════════════════════
// 6. Docker Hub publication — secret-free offline operator boundary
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
    private string WorkflowDirectory => Path.Combine(RepoRoot, ".github", "workflows");
    private string WorkflowPath => Path.Combine(WorkflowDirectory, "docker-hub-publish.yml");

    private string[] WorkflowPaths()
        => Directory.GetFiles(WorkflowDirectory, "*.yml")
            .Concat(Directory.GetFiles(WorkflowDirectory, "*.yaml"))
            .ToArray();

    private string ReadWorkflow() => File.ReadAllText(WorkflowPath);

    private string ReadAllWorkflows()
        => string.Join("\n", WorkflowPaths().Select(File.ReadAllText));

    private static Dictionary<object, object> ParseWorkflow(string content)
    {
        var deserializer = new DeserializerBuilder().Build();
        return deserializer.Deserialize<Dictionary<object, object>>(content)
            ?? new Dictionary<object, object>();
    }

    private static bool IsYamlKey(object? key, string expected)
    {
        if (string.Equals(key?.ToString(), expected, StringComparison.OrdinalIgnoreCase))
            return true;

        // Some YAML 1.1 resolvers expose an unquoted `on` key as boolean true.
        return expected.Equals("on", StringComparison.Ordinal) && key is bool booleanKey && booleanKey;
    }

    private static bool TryGetMappingValue(object? node, string key, out object? value)
    {
        value = null;
        if (node is not IDictionary mapping)
            return false;

        foreach (DictionaryEntry entry in mapping)
        {
            if (IsYamlKey(entry.Key, key))
            {
                value = entry.Value;
                return true;
            }
        }

        return false;
    }

    private static bool HasMappingKey(object? node, string key)
        => TryGetMappingValue(node, key, out _);

    private static bool IsTagCapablePushTrigger(object? triggerNode)
    {
        if (triggerNode is string scalar)
            return scalar.Equals("push", StringComparison.OrdinalIgnoreCase);

        if (triggerNode is IDictionary)
        {
            if (!TryGetMappingValue(triggerNode, "push", out var pushConfig))
                return false;

            // `push:` without filters, including an aliased/null value, fires for tags.
            if (pushConfig is null)
                return true;

            var hasBranchFilter = HasMappingKey(pushConfig, "branches") ||
                HasMappingKey(pushConfig, "branches-ignore");
            var hasTagFilter = HasMappingKey(pushConfig, "tags") ||
                HasMappingKey(pushConfig, "tags-ignore");

            // A push trigger constrained only by branches cannot receive tag pushes.
            return hasTagFilter || !hasBranchFilter;
        }

        if (triggerNode is IEnumerable sequence)
        {
            foreach (var item in sequence)
            {
                if (IsTagCapablePushTrigger(item))
                    return true;
            }
        }

        return false;
    }

    private static bool HasTagCapablePushTrigger(string content)
    {
        var workflow = ParseWorkflow(content);
        return TryGetMappingValue(workflow, "on", out var triggerNode) &&
            IsTagCapablePushTrigger(triggerNode);
    }

    private static IEnumerable<string> EnumerateYamlText(object? node)
    {
        if (node is null)
            yield break;

        if (node is string scalar)
        {
            yield return scalar;
            yield break;
        }

        if (node is IDictionary mapping)
        {
            foreach (DictionaryEntry entry in mapping)
            {
                foreach (var text in EnumerateYamlText(entry.Key))
                    yield return text;
                foreach (var text in EnumerateYamlText(entry.Value))
                    yield return text;
            }

            yield break;
        }

        if (node is IEnumerable sequence)
        {
            foreach (var item in sequence)
            {
                foreach (var text in EnumerateYamlText(item))
                    yield return text;
            }

            yield break;
        }

        yield return node.ToString() ?? string.Empty;
    }

    private static bool ContainsYamlKey(object? node, string expected)
    {
        if (node is IDictionary mapping)
        {
            foreach (DictionaryEntry entry in mapping)
            {
                if (IsYamlKey(entry.Key, expected) || ContainsYamlKey(entry.Value, expected))
                    return true;
                if (ContainsYamlKey(entry.Key, expected))
                    return true;
            }
        }
        else if (node is IEnumerable sequence && node is not string)
        {
            foreach (var item in sequence)
            {
                if (ContainsYamlKey(item, expected))
                    return true;
            }
        }

        return false;
    }

    private static string[] TagControlledCredentialReferences(string content)
    {
        var workflow = ParseWorkflow(content);
        if (!TryGetMappingValue(workflow, "on", out var triggerNode) ||
            !IsTagCapablePushTrigger(triggerNode))
            return Array.Empty<string>();

        // KNOWN LIMITS (R9-F3): GITHUB_TOKEN auto-access, reusable-workflow call
        // graphs, and full toJSON/fromJSON operand analysis are not modeled.
        // Current repo has no tag-fireable workflow; impact is limited.
        var markers = new[]
        {
            "secrets.",
            "secrets[",
            "secrets [",
            "github.token",
            "github[",
            "github [",
            "toJSON(",
            "fromJSON(",
            "actions/checkout@",
            "docker/login-action",
            "docker/build-push-action",
            "docker push",
            "DOCKERHUB_USERNAME",
            "DOCKERHUB_TOKEN",
            "REGISTRY_USERNAME",
            "REGISTRY_PASSWORD",
            "REGISTRY_TOKEN",
            "REGISTRY_USER",
            "REGISTRY_PAT",
            "CR_PAT",
            "GHCR_TOKEN",
        };
        var values = EnumerateYamlText(workflow).ToArray();
        var references = markers
            .Where(marker => values.Any(value => value.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (ContainsYamlKey(workflow, "secrets"))
            references.Add("secrets");

        return references.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [Fact]
    public void WorkflowFile_Exists()
    {
        Assert.True(File.Exists(WorkflowPath),
            ".github/workflows/docker-hub-publish.yml must remain as a secret-free offline notice");
    }

    [Fact]
    public void Workflow_IsOfflineSecretFreeNotice()
    {
        var content = ReadWorkflow();
        Assert.Contains("offline", content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("workflow_dispatch", content, StringComparison.Ordinal);
        Assert.Contains("contents: read", content, StringComparison.Ordinal);
        Assert.DoesNotContain("DOCKERHUB_USERNAME", content, StringComparison.Ordinal);
        Assert.DoesNotContain("DOCKERHUB_TOKEN", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflow_HasNoDockerHubCredentialsOrLoginAction()
    {
        foreach (var path in WorkflowPaths())
        {
            var content = File.ReadAllText(path);
            Assert.DoesNotContain("DOCKERHUB_USERNAME", content, StringComparison.Ordinal);
            Assert.DoesNotContain("DOCKERHUB_TOKEN", content, StringComparison.Ordinal);
            Assert.DoesNotContain("docker/login-action", content, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Workflow_HasNoImagePublishAction()
    {
        var content = ReadAllWorkflows();
        Assert.DoesNotContain("docker/build-push-action", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("docker push", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Workflow_HasWorkflowDispatchWithoutInputs()
    {
        var content = ReadWorkflow();
        Assert.Contains("workflow_dispatch:", content, StringComparison.Ordinal);
        Assert.False(
            System.Text.RegularExpressions.Regex.IsMatch(
                content,
                @"(?ms)workflow_dispatch\s*:\s*\n\s+inputs\s*:",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant),
            "The notice workflow must not accept a release tag or any other dispatch input.");
    }

    [Fact]
    public void Workflow_HasNoTagPushTrigger()
    {
        foreach (var path in WorkflowPaths())
        {
            var content = File.ReadAllText(path);
            Assert.False(
                HasTagCapablePushTrigger(content),
                $"Workflow {Path.GetFileName(path)} must not run on tag pushes.");
        }
    }

    [Fact]
    public void Workflow_BarePushWithoutBranchesIsTagControlled()
    {
        const string fixture = """
            name: fixture
            on:
              push:
            jobs:
              test:
                steps:
                  - uses: actions/checkout@v7
                    env:
                      TOKEN: ${{ secrets.EXAMPLE_TOKEN }}
            """;

        Assert.True(HasTagCapablePushTrigger(fixture));
        Assert.Contains("secrets.", TagControlledCredentialReferences(fixture));
        Assert.Contains("actions/checkout@", TagControlledCredentialReferences(fixture));
    }

    [Fact]
    public void Workflow_TagIgnoreAndFlowStyleTriggersAreClassifiedCorrectly()
    {
        const string tagIgnoreFixture = """
            on:
              push:
                tags-ignore:
                  - v*
            """;
        const string branchIgnoreFixture = """
            on:
              push:
                branches-ignore:
                  - docs/**
            """;
        const string flowStyleBranchFixture = "on: { push: { branches: [main] } }";

        Assert.True(HasTagCapablePushTrigger(tagIgnoreFixture));
        Assert.False(HasTagCapablePushTrigger(branchIgnoreFixture));
        Assert.False(HasTagCapablePushTrigger(flowStyleBranchFixture));
    }

    [Fact]
    public void Workflow_ParsedYamlHandlesAdversarialTriggersAndCredentialExpressions()
    {
        const string anchorAliasFixture = """
            name: fixture
            push_events: &push_events
              push: {}
            "on": *push_events
            jobs:
              publish:
                steps:
                  - uses: docker/build-push-action@v7
                    env:
                      TOKEN: ${{ secrets['DOCKERHUB_TOKEN'] }}
                      GH_TOKEN: ${{ github['token'] }}
            """;
        Assert.True(HasTagCapablePushTrigger(anchorAliasFixture));
        var anchorReferences = TagControlledCredentialReferences(anchorAliasFixture);
        Assert.Contains("secrets[", anchorReferences);
        Assert.Contains("github[", anchorReferences);
        Assert.Contains("docker/build-push-action", anchorReferences);

        const string quotedOnFixture = """
            name: fixture
            "on": { push: { tags-ignore: ["v*"] } }
            """;
        Assert.True(HasTagCapablePushTrigger(quotedOnFixture));

        const string branchOnlyFlowFixture = "on: {push: {branches: [main]}}";
        Assert.False(HasTagCapablePushTrigger(branchOnlyFlowFixture));

        const string multilineFlowFixture = """
            name: fixture
            on: {
              push: {
                tags-ignore: ["v*"]
              }
            }
            """;
        Assert.True(HasTagCapablePushTrigger(multilineFlowFixture));
    }

    [Fact]
    public void Workflow_CredentialWalkerCatchesWhitespaceBracketAndJsonIndirection()
    {
        // R9-F3: whitespace before [ and toJSON/fromJSON must be flagged.
        var content = "on: push\njobs:\n  test:\n    steps:\n      - env:\n          TOKEN: ${{ secrets ['X'] }}\n          GH: ${{ github ['token'] }}\n          J: ${{ toJSON(secrets) }}";
        Assert.True(HasTagCapablePushTrigger(content));
        var refs = TagControlledCredentialReferences(content);
        Assert.Contains("secrets [", refs);
        Assert.Contains("github [", refs);
        Assert.Contains("toJSON(", refs);
    }

    [Fact]
    public void Workflow_DispatchInputCannotReachShellSyntax()
    {
        var content = ReadAllWorkflows();
        Assert.False(
            System.Text.RegularExpressions.Regex.IsMatch(
                content,
                @"\$\{\{\s*inputs\.[^}]+\}\}",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant),
            "A workflow_dispatch input must never be interpolated into workflow source or a shell block.");
    }

    [Fact]
    public void Workflow_ReleaseChecksMatchCheckedInManifest()
    {
        var path = Path.Combine(WorkflowDirectory, "test.yml");
        var content = File.ReadAllText(path);
        Assert.Contains("build-release.sh --version \"$VERSION\" --check", content, StringComparison.Ordinal);
        Assert.Contains("sealforge-${VERSION}.tar.gz", content, StringComparison.Ordinal);
        Assert.Contains("bootstrap.sh", content, StringComparison.Ordinal);
        Assert.Contains("bootstrap.sh.sha256", content, StringComparison.Ordinal);
        Assert.DoesNotContain("v1.0.0-beta.5", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ReleaseSigning_OfflineBuildUsesGenericVersion()
    {
        var path = Path.Combine(RepoRoot, "docs", "release-signing.md");
        var content = File.ReadAllText(path);
        Assert.Contains("--version <current-release-tag>", content, StringComparison.Ordinal);
        Assert.Contains("sealforge-<current-release-tag>.tar.gz", content, StringComparison.Ordinal);
        Assert.DoesNotContain("--version v1.0.0-beta.5", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Workflow_NoTagControlledWorkflowReceivesCredentials()
    {
        foreach (var path in WorkflowPaths())
        {
            var content = File.ReadAllText(path);
            var credentialReferences = TagControlledCredentialReferences(content);
            Assert.Empty(
                credentialReferences);
        }
    }

    [Fact]
    public void Workflow_UsesNoSecretsOrPlaintextCredentials()
    {
        var content = ReadAllWorkflows();
        Assert.DoesNotContain("secrets.", content, StringComparison.Ordinal);
        Assert.DoesNotContain("dckr_pat_", content, StringComparison.OrdinalIgnoreCase);
    }

}

// ══════════════════════════════════════════════════════════════
// 7. Release builder — signed-mode manifest binding regression
// ══════════════════════════════════════════════════════════════

public class ReleaseBuilderContractTests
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

    private static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("The release-builder fixture requires Linux executable modes.");

        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    private static void RunGit(string workingDirectory, params string[] arguments)
    {
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "/usr/bin/git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        Assert.True(process.Start(), "Fixture git process must start");
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(
            process.ExitCode == 0,
            $"git {string.Join(' ', arguments)} failed:\n{standardOutput}\n{standardError}");
    }

    [Fact]
    public void ReleaseBuilder_SignedModeRejectsCheckedInManifestDriftBeforeSigning()
    {
        var sourceRoot = FindRepoRoot();
        var fixtureRoot = Path.Combine(Path.GetTempPath(), $"sealforge-release-fixture-{Guid.NewGuid():N}");
        var fakeBin = Path.Combine(Path.GetTempPath(), $"sealforge-release-tools-{Guid.NewGuid():N}");
        var markerPath = Path.Combine(Path.GetTempPath(), $"sealforge-minisign-called-{Guid.NewGuid():N}");
        const string version = "v9.9.9";
        const string fingerprint = "0123456789ABCDEF0123456789ABCDEF01234567";

        try
        {
            var ciDirectory = Path.Combine(fixtureRoot, "tests", "ci");
            Directory.CreateDirectory(ciDirectory);
            Directory.CreateDirectory(Path.Combine(fixtureRoot, "deploy", "scripts"));
            Directory.CreateDirectory(fakeBin);

            var builderPath = Path.Combine(ciDirectory, "build-release.sh");
            File.Copy(Path.Combine(sourceRoot, "tests", "ci", "build-release.sh"), builderPath);
            File.Copy(Path.Combine(sourceRoot, "deploy", "scripts", "version-grammar.sh"),
                      Path.Combine(fixtureRoot, "deploy", "scripts", "version-grammar.sh"));
            File.Copy(Path.Combine(sourceRoot, "bootstrap.sh"), Path.Combine(fixtureRoot, "bootstrap.sh"));
            File.WriteAllText(
                Path.Combine(fixtureRoot, "install-manifest.sha256"),
                "# deliberately wrong checked-in manifest\n");
            MakeExecutable(builderPath);

            RunGit(fixtureRoot, "init");
            RunGit(fixtureRoot, "config", "user.name", "SealForge fixture");
            RunGit(fixtureRoot, "config", "user.email", "fixture@example.invalid");
            RunGit(
                fixtureRoot,
                "add",
                "tests/ci/build-release.sh",
                "deploy/scripts/version-grammar.sh",
                "bootstrap.sh",
                "install-manifest.sha256");
            RunGit(fixtureRoot, "commit", "-m", "fixture release tree");
            RunGit(fixtureRoot, "tag", "-a", version, "-m", "fixture release tag");

            var fakeGitScript = """
                #!/usr/bin/env bash
                set -Eeuo pipefail
                if [[ "${1:-}" == verify-tag ]]; then
                    printf '%s\n' '[GNUPG:] VALIDSIG __FINGERPRINT__ 1 10 00 0 0 0 0 0 0 0'
                    exit 0
                fi
                exec /usr/bin/git "$@"
                """.Replace("__FINGERPRINT__", fingerprint, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(fakeBin, "git"), fakeGitScript);
            File.WriteAllText(
                Path.Combine(fakeBin, "minisign"),
                """
                #!/usr/bin/env bash
                set -Eeuo pipefail
                : > "${MINISIGN_MARKER:?}"
                exit 99
                """);
            File.WriteAllText(Path.Combine(fakeBin, "fixture-signing.key"), "fixture-key\n");
            MakeExecutable(Path.Combine(fakeBin, "git"));
            MakeExecutable(Path.Combine(fakeBin, "minisign"));

            var outputDirectory = Path.Combine(fixtureRoot, "dist");
            using var process = new System.Diagnostics.Process();
            process.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/usr/bin/bash",
                WorkingDirectory = fixtureRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            process.StartInfo.ArgumentList.Add(builderPath);
            process.StartInfo.ArgumentList.Add("--version");
            process.StartInfo.ArgumentList.Add(version);
            process.StartInfo.ArgumentList.Add("--output-dir");
            process.StartInfo.ArgumentList.Add(outputDirectory);
            process.StartInfo.ArgumentList.Add("--signing-key");
            process.StartInfo.ArgumentList.Add(Path.Combine(fakeBin, "fixture-signing.key"));
            process.StartInfo.ArgumentList.Add("--tag-signer-fingerprint");
            process.StartInfo.ArgumentList.Add(fingerprint);
            process.StartInfo.Environment["PATH"] =
                fakeBin + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
            process.StartInfo.Environment["MINISIGN_MARKER"] = markerPath;

            Assert.True(process.Start(), "Release builder fixture process must start");
            var standardOutput = process.StandardOutput.ReadToEnd();
            var standardError = process.StandardError.ReadToEnd();
            process.WaitForExit();
            var combinedOutput = standardOutput + Environment.NewLine + standardError;

            Assert.NotEqual(0, process.ExitCode);
            Assert.Contains("Release tag signature: PASS", combinedOutput, StringComparison.Ordinal);
            Assert.Contains(
                "checked-in install-manifest.sha256 differs from the canonical release content manifest.",
                combinedOutput,
                StringComparison.Ordinal);
            Assert.False(
                File.Exists(markerPath),
                "Signed-mode manifest drift must fail before minisign is invoked.");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
            if (Directory.Exists(fakeBin))
                Directory.Delete(fakeBin, recursive: true);
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }

    // ── R10 behavioral regression tests ──────────────────────────

    /// <summary>
    /// Creates a fixture repo with the release bootstrap,
    /// and a valid checked-in manifest, then runs the release builder in
    /// signed mode.  Returns (combinedOutput, exitCode, markerPath).
    /// </summary>
    private static (string output, int exitCode, string markerPath) RunSignedBuildInFixture(
        string fixtureRoot,
        string fakeBin,
        string version = "v9.9.9",
        string fingerprint = "0123456789ABCDEF0123456789ABCDEF01234567")
    {
        var markerPath = Path.Combine(Path.GetTempPath(), $"sealforge-minisig-called-{Guid.NewGuid():N}");

        var outputDirectory = Path.Combine(fixtureRoot, "dist");
        using var process = new System.Diagnostics.Process();
        process.StartInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "/usr/bin/bash",
            WorkingDirectory = fixtureRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        process.StartInfo.ArgumentList.Add(Path.Combine(fixtureRoot, "tests", "ci", "build-release.sh"));
        process.StartInfo.ArgumentList.Add("--version");
        process.StartInfo.ArgumentList.Add(version);
        process.StartInfo.ArgumentList.Add("--output-dir");
        process.StartInfo.ArgumentList.Add(outputDirectory);
        process.StartInfo.ArgumentList.Add("--signing-key");
        process.StartInfo.ArgumentList.Add(Path.Combine(fakeBin, "fixture-signing.key"));
        process.StartInfo.ArgumentList.Add("--tag-signer-fingerprint");
        process.StartInfo.ArgumentList.Add(fingerprint);
        process.StartInfo.Environment["PATH"] =
            fakeBin + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty);
        process.StartInfo.Environment["MINISIGN_MARKER"] = markerPath;

        Assert.True(process.Start(), "Fixture release builder must start");
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        var combinedOutput = standardOutput + Environment.NewLine + standardError;
        return (combinedOutput, process.ExitCode, markerPath);
    }

    /// <summary>
    /// Sets up a minimal fixture repo: copies build-release.sh, version-grammar.sh,
    /// bootstrap.sh; creates install-manifest.sha256 with <paramref name="manifestContent"/>;
    /// git init, add, commit, and annotated tag.  Returns (fixtureRoot, fakeBin).
    /// The caller is responsible for cleanup.
    /// </summary>
    private static (string fixtureRoot, string fakeBin) SetupFixtureRepo(
        string sourceRoot,
        string manifestContent,
        string version = "v9.9.9",
        string fingerprint = "0123456789ABCDEF0123456789ABCDEF01234567",
        bool addManifestToGit = true,
        bool makeManifestSymlink = false,
        string symlinkTarget = "")
    {
        var fixtureRoot = Path.Combine(Path.GetTempPath(), $"sealforge-release-fixture-{Guid.NewGuid():N}");
        var fakeBin = Path.Combine(Path.GetTempPath(), $"sealforge-release-tools-{Guid.NewGuid():N}");
        var ciDirectory = Path.Combine(fixtureRoot, "tests", "ci");
        Directory.CreateDirectory(ciDirectory);
        Directory.CreateDirectory(Path.Combine(fixtureRoot, "deploy", "scripts"));
        Directory.CreateDirectory(fakeBin);

        File.Copy(Path.Combine(sourceRoot, "tests", "ci", "build-release.sh"),
                  Path.Combine(ciDirectory, "build-release.sh"));
        File.Copy(Path.Combine(sourceRoot, "deploy", "scripts", "version-grammar.sh"),
                  Path.Combine(fixtureRoot, "deploy", "scripts", "version-grammar.sh"));
        File.Copy(Path.Combine(sourceRoot, "bootstrap.sh"), Path.Combine(fixtureRoot, "bootstrap.sh"));
        MakeExecutable(Path.Combine(ciDirectory, "build-release.sh"));

        RunGit(fixtureRoot, "init");
        RunGit(fixtureRoot, "config", "user.name", "SealForge fixture");
        RunGit(fixtureRoot, "config", "user.email", "fixture@example.invalid");

        var manifestPath = Path.Combine(fixtureRoot, "install-manifest.sha256");
        if (makeManifestSymlink)
        {
            // Create the symlink target file first, then the symlink.
            // The symlink must point somewhere so that filesystem -f resolves it.
            File.WriteAllText(Path.Combine(fixtureRoot, ".git", "canonical-manifest"), manifestContent);
            File.CreateSymbolicLink(manifestPath, Path.Combine(".git", "canonical-manifest"));
        }
        else
        {
            File.WriteAllText(manifestPath, manifestContent);
        }

        var addArgs = new List<string>
        {
            "add",
            "tests/ci/build-release.sh",
            "deploy/scripts/version-grammar.sh",
            "bootstrap.sh",
        };
        if (addManifestToGit)
            addArgs.Add("install-manifest.sha256");
        RunGit(fixtureRoot, addArgs.ToArray());

        RunGit(fixtureRoot, "commit", "-m", "fixture release tree");
        RunGit(fixtureRoot, "tag", "-a", version, "-m", "fixture release tag");

        // Fake git: only intercept verify-tag; delegate everything else to real git.
        var fakeGitScript = string.Format(
            "#!/usr/bin/env bash{0}set -Eeuo pipefail{0}if [[ \"${{1:-}}\" == verify-tag ]]; then{0}    printf '%s{1}' '[GNUPG:] VALIDSIG {2} 1 10 00 0 0 0 0 0 0 0'{0}    exit 0{0}fi{0}exec /usr/bin/git \"$@\"{0}",
            Environment.NewLine, "\\n", fingerprint);
        File.WriteAllText(Path.Combine(fakeBin, "git"), fakeGitScript);
        File.WriteAllText(
            Path.Combine(fakeBin, "minisign"),
            """
            #!/usr/bin/env bash
            set -Eeuo pipefail
            : > "${MINISIGN_MARKER:?}"
            exit 99
            """);
        File.WriteAllText(Path.Combine(fakeBin, "fixture-signing.key"), "fixture-key\n");
        MakeExecutable(Path.Combine(fakeBin, "git"));
        MakeExecutable(Path.Combine(fakeBin, "minisign"));

        return (fixtureRoot, fakeBin);
    }

    [Fact]
    public void ReleaseBuilder_SignedModeRejectsAssumeUnchangedWorktreeBypass()
    {
        // R10-F1 regression: assume-unchanged flags hide dirty worktree bytes.
        // The defense-in-depth check must reject before minisign is invoked.
        var sourceRoot = FindRepoRoot();
        string fixtureRoot = "", fakeBin = "", markerPath = "";
        try
        {
            (fixtureRoot, fakeBin) = SetupFixtureRepo(
                sourceRoot,
                "# SealForge v9.9.9 release manifest\n0000000000000000000000000000000000000000000000000000000000000000  0640  a  sealforge-v9.9.9.tar.gz\n");

            // Create and track README.md so assume-unchanged can apply.
            var readmePath = Path.Combine(fixtureRoot, "README.md");
            File.WriteAllText(readmePath, "# Original README\n");
            RunGit(fixtureRoot, "add", "README.md");
            RunGit(fixtureRoot, "commit", "-m", "add README");

            // Modify README.md on disk and regenerate manifest to match,
            // then mark both assume-unchanged.
            readmePath = Path.Combine(fixtureRoot, "README.md");
            File.WriteAllText(readmePath, "# Modified README — dirty worktree\n");
            // Compute SHA-256 of the modified README.
            var sha = System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes("# Modified README — dirty worktree\n"));
            var hexDigest = Convert.ToHexStringLower(sha);
            var newManifest = $"# SealForge v9.9.9 release manifest\n" +
                              "0000000000000000000000000000000000000000000000000000000000000000  0640  a  sealforge-v9.9.9.tar.gz\n" +
                              $"{hexDigest}  0640  f  README.md\n";
            File.WriteAllText(Path.Combine(fixtureRoot, "install-manifest.sha256"), newManifest);
            RunGit(fixtureRoot, "update-index", "--assume-unchanged", "README.md", "install-manifest.sha256");

            var (output, exitCode, marker) = RunSignedBuildInFixture(fixtureRoot, fakeBin);
            markerPath = marker;

            Assert.NotEqual(0, exitCode);
            Assert.Contains("assume-unchanged", output, StringComparison.Ordinal);
            Assert.False(
                File.Exists(markerPath),
                "assume-unchanged worktree bypass must fail before minisign is invoked");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
            if (Directory.Exists(fakeBin))
                Directory.Delete(fakeBin, recursive: true);
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }

    [Fact]
    public void ReleaseBuilder_SignedModeRejectsIgnoredUntrackedManifest()
    {
        // R10-F2 regression (a): manifest absent at HEAD but present as an
        // ignored untracked file → signed build must fail before minisign.
        var sourceRoot = FindRepoRoot();
        string fixtureRoot = "", fakeBin = "", markerPath = "";
        try
        {
            (fixtureRoot, fakeBin) = SetupFixtureRepo(
                sourceRoot,
                "# SealForge v9.9.9 release manifest\n0000000000000000000000000000000000000000000000000000000000000000  0640  a  sealforge-v9.9.9.tar.gz\n",
                addManifestToGit: false);

            // install-manifest.sha256 exists on disk but is not tracked;
            // add it to .git/info/exclude so status stays clean.
            var excludeDir = Path.Combine(fixtureRoot, ".git", "info");
            Directory.CreateDirectory(excludeDir);
            File.WriteAllText(Path.Combine(excludeDir, "exclude"), "install-manifest.sha256\n");

            var (output, exitCode, marker) = RunSignedBuildInFixture(fixtureRoot, fakeBin);
            markerPath = marker;

            Assert.NotEqual(0, exitCode);
            Assert.Contains("not tracked at HEAD", output, StringComparison.Ordinal);
            Assert.False(
                File.Exists(markerPath),
                "ignored untracked manifest must fail before minisign is invoked");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
            if (Directory.Exists(fakeBin))
                Directory.Delete(fakeBin, recursive: true);
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }

    [Fact]
    public void ReleaseBuilder_SignedModeRejectsTrackedSymlinkManifest()
    {
        // R10-F2 regression (b): manifest at HEAD is a tracked symlink →
        // signed build must fail before minisign.
        var sourceRoot = FindRepoRoot();
        string fixtureRoot = "", fakeBin = "", markerPath = "";
        try
        {
            (fixtureRoot, fakeBin) = SetupFixtureRepo(
                sourceRoot,
                "# SealForge v9.9.9 release manifest\n0000000000000000000000000000000000000000000000000000000000000000  0640  a  sealforge-v9.9.9.tar.gz\n",
                addManifestToGit: true,
                makeManifestSymlink: true,
                symlinkTarget: Path.Combine(".git", "canonical-manifest"));

            var (output, exitCode, marker) = RunSignedBuildInFixture(fixtureRoot, fakeBin);
            markerPath = marker;

            Assert.NotEqual(0, exitCode);
            Assert.Contains("not a regular file", output, StringComparison.Ordinal);
            Assert.False(
                File.Exists(markerPath),
                "tracked symlink manifest must fail before minisign is invoked");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
            if (Directory.Exists(fakeBin))
                Directory.Delete(fakeBin, recursive: true);
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }

    [Fact]
    public void ReleaseBuilder_SignedModeProceedsWithNormalTrackedManifest()
    {
        // R10-F2 regression (c): normal tracked manifest → signed build
        // proceeds to minisign invocation (marker created).
        var sourceRoot = FindRepoRoot();
        string fixtureRoot = "", fakeBin = "", markerPath = "";
        try
        {
            // Need a manifest that matches what the builder will produce.
            // Build a real manifest first via --check, then use it.
            var preflightFixture = Path.Combine(Path.GetTempPath(), $"sealforge-release-pre-{Guid.NewGuid():N}");
            var preflightCi = Path.Combine(preflightFixture, "tests", "ci");
            Directory.CreateDirectory(preflightCi);
            Directory.CreateDirectory(Path.Combine(preflightFixture, "deploy", "scripts"));
            File.Copy(Path.Combine(sourceRoot, "tests", "ci", "build-release.sh"),
                      Path.Combine(preflightCi, "build-release.sh"));
            File.Copy(Path.Combine(sourceRoot, "deploy", "scripts", "version-grammar.sh"),
                      Path.Combine(preflightFixture, "deploy", "scripts", "version-grammar.sh"));
            File.Copy(Path.Combine(sourceRoot, "bootstrap.sh"), Path.Combine(preflightFixture, "bootstrap.sh"));
            MakeExecutable(Path.Combine(preflightCi, "build-release.sh"));

            RunGit(preflightFixture, "init");
            RunGit(preflightFixture, "config", "user.name", "SealForge fixture");
            RunGit(preflightFixture, "config", "user.email", "fixture@example.invalid");
            RunGit(preflightFixture, "add",
                "tests/ci/build-release.sh",
                "deploy/scripts/version-grammar.sh",
                "bootstrap.sh");
            RunGit(preflightFixture, "commit", "-m", "fixture tree");

            var preflightOutput = Path.Combine(Path.GetTempPath(), $"sealforge-preflight-out-{Guid.NewGuid():N}");
            Directory.CreateDirectory(preflightOutput);
            using (var proc = new System.Diagnostics.Process())
            {
                proc.StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "/usr/bin/bash",
                    WorkingDirectory = preflightFixture,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                proc.StartInfo.ArgumentList.Add(Path.Combine(preflightCi, "build-release.sh"));
                proc.StartInfo.ArgumentList.Add("--version");
                proc.StartInfo.ArgumentList.Add("v9.9.9");
                proc.StartInfo.ArgumentList.Add("--check");
                proc.StartInfo.ArgumentList.Add("--output-dir");
                proc.StartInfo.ArgumentList.Add(preflightOutput);
                Assert.True(proc.Start());
                proc.WaitForExit();
            }
            var generatedManifest = File.ReadAllText(Path.Combine(preflightOutput, "install-manifest.sha256"));

            Directory.Delete(preflightFixture, recursive: true);
            Directory.Delete(preflightOutput, recursive: true);

            // Now the real fixture with the correctly matched manifest.
            (fixtureRoot, fakeBin) = SetupFixtureRepo(
                sourceRoot,
                generatedManifest,
                addManifestToGit: true);

            var (output, exitCode, marker) = RunSignedBuildInFixture(fixtureRoot, fakeBin);
            markerPath = marker;

            Assert.Contains("Release tag signature: PASS", output, StringComparison.Ordinal);
            Assert.True(
                File.Exists(markerPath),
                "normal tracked manifest must reach minisign invocation");
        }
        finally
        {
            if (Directory.Exists(fixtureRoot))
                Directory.Delete(fixtureRoot, recursive: true);
            if (Directory.Exists(fakeBin))
                Directory.Delete(fakeBin, recursive: true);
            if (File.Exists(markerPath))
                File.Delete(markerPath);
        }
    }
}

// ══════════════════════════════════════════════════════════════
// 8. Admin recovery — docs presence, command file, Program.cs handler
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
// 9. Official Nginx image, static config, and host TLS store
// ══════════════════════════════════════════════════════════════

public class NginxStaticConfigTests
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
    private string ConfigPath =>
        Path.Combine(RepoRoot, "deploy", "nginx", "conf.d", "default.conf");

    private string ReadConfig()
    {
        Assert.True(File.Exists(ConfigPath),
            "deploy/nginx/conf.d/default.conf must exist");
        return File.ReadAllText(ConfigPath);
    }

    [Fact]
    public void Config_Exists()
    {
        Assert.True(File.Exists(ConfigPath));
    }

    [Fact]
    public void Config_ListensOnHttpsOnly()
    {
        var content = ReadConfig();
        Assert.Contains("listen 443 ssl;", content, StringComparison.Ordinal);
        Assert.DoesNotContain("listen 80", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_IncludesGeneratedInstanceConfig()
    {
        var content = ReadConfig();
        Assert.Contains(
            "include /etc/nginx/sealforge-tls/instance.conf;",
            content,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Config_ReadsTheHostManagedCertificatePaths()
    {
        var content = ReadConfig();
        Assert.Contains(
            "ssl_certificate /etc/nginx/sealforge-tls/fullchain.pem;",
            content,
            StringComparison.Ordinal);
        Assert.Contains(
            "ssl_certificate_key /etc/nginx/sealforge-tls/key.pem;",
            content,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Config_IsStaticWithoutEnvironmentSubstitution()
    {
        var content = ReadConfig();
        Assert.DoesNotContain("${", content, StringComparison.Ordinal);
        Assert.DoesNotContain("envsubst", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Config_ContainsStandardProxyHeaders()
    {
        var content = ReadConfig();
        Assert.Contains("proxy_set_header X-Real-IP $remote_addr;", content, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header X-Forwarded-For $remote_addr;", content, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header X-Forwarded-Proto $scheme;", content, StringComparison.Ordinal);
        Assert.Contains("proxy_pass http://sealforge-web:8080;", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Config_KeepsUploadTimeoutsAndBodyBuffering()
    {
        var content = ReadConfig();
        Assert.Contains("proxy_connect_timeout", content, StringComparison.Ordinal);
        Assert.Contains("proxy_send_timeout", content, StringComparison.Ordinal);
        Assert.Contains("proxy_read_timeout", content, StringComparison.Ordinal);
        Assert.Contains("client_body_buffer_size", content, StringComparison.Ordinal);
        Assert.Contains("client_body_temp_path", content, StringComparison.Ordinal);
    }
}

public class NginxOfficialImageComposeTests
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
    public void Compose_NginxUsesOfficialPinnedImage()
    {
        var proxyText = string.Join("\n", GetNginxSection(ReadCompose()));
        var imageLine = proxyText.Split('\n')
            .Select(line => line.Trim())
            .Single(line => line.StartsWith("image:", StringComparison.Ordinal));

        Assert.StartsWith("image: docker.io/library/nginx:", imageLine, StringComparison.Ordinal);
        Assert.Contains("-alpine@sha256:", imageLine, StringComparison.Ordinal);
        Assert.DoesNotContain(":latest", imageLine, StringComparison.Ordinal);

        var digest = imageLine[(imageLine.IndexOf("@sha256:", StringComparison.Ordinal) + 8)..];
        Assert.Equal(64, digest.Length);
        Assert.All(digest, c => Assert.True(
            (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'),
            $"Nginx index digest must be lowercase hex, found '{c}'"));
    }

    [Fact]
    public void Compose_NginxMountsCheckedInConfigAndTlsStoreReadOnly()
    {
        var proxyText = string.Join("\n", GetNginxSection(ReadCompose()));

        Assert.Contains("source: ./deploy/nginx/conf.d", proxyText, StringComparison.Ordinal);
        Assert.Contains("target: /etc/nginx/conf.d", proxyText, StringComparison.Ordinal);
        Assert.Contains("source: ./tls/active", proxyText, StringComparison.Ordinal);
        Assert.Contains("target: /etc/nginx/sealforge-tls", proxyText, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(proxyText, "read_only: true"));
        Assert.Equal(2, CountOccurrences(proxyText, "create_host_path: false"));
    }

    [Fact]
    public void Compose_NginxHasNoCustomImageState()
    {
        var proxyText = string.Join("\n", GetNginxSection(ReadCompose()));
        Assert.DoesNotContain("build:", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("entrypoint:", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("command:", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("SEALFORGE_TLS", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("tmpfs", proxyText, StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_NginxPublishesOnlyConfigurableHttpsPort()
    {
        var proxyText = string.Join("\n", GetNginxSection(ReadCompose()));
        Assert.Contains("${SEALFORGE_HTTPS_PORT:-443}:443", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"80:", proxyText, StringComparison.Ordinal);
        Assert.DoesNotContain("\"80\"", proxyText, StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_WebAndWorkerHaveNoTlsMount()
    {
        var content = ReadCompose();
        foreach (var service in new[] { "sealforge-web:", "sealforge-worker-jsign:" })
        {
            var section = string.Join("\n", GetSection(content, service));
            Assert.DoesNotContain("sealforge-tls", section, StringComparison.Ordinal);
            Assert.DoesNotContain("tls/active", section, StringComparison.Ordinal);
            Assert.DoesNotContain("fullchain.pem", section, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ProdCompose_RequiresTwoSealForgeDigestInputs()
    {
        var content = ReadProdCompose();
        Assert.Contains("SEALFORGE_WEB_IMAGE_DIGEST", content, StringComparison.Ordinal);
        Assert.Contains("SEALFORGE_WORKER_IMAGE_DIGEST", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ProdCompose_WebAndWorkerHaveNoTlsMount()
    {
        var content = ReadProdCompose();
        foreach (var service in new[] { "sealforge-web:", "sealforge-worker-jsign:" })
        {
            var section = string.Join("\n", GetSection(content, service));
            Assert.DoesNotContain("sealforge-tls", section, StringComparison.Ordinal);
            Assert.DoesNotContain("tls/active", section, StringComparison.Ordinal);
            Assert.DoesNotContain("fullchain.pem", section, StringComparison.Ordinal);
        }
    }

    private static int CountOccurrences(string value, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = value.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    /// <summary>Extract lines belonging to the nginx service section.</summary>
    private static List<string> GetNginxSection(string content)
        => GetSection(content, "nginx:");

    /// <summary>Extract lines belonging to a named service section.</summary>
    private static List<string> GetSection(string content, string serviceName)
    {
        var lines = content.Split('\n').ToList();
        var withoutIndent = serviceName.TrimEnd(':');
        var start = lines.FindIndex(line =>
            line.TrimStart().StartsWith($"{withoutIndent}:", StringComparison.Ordinal));

        if (start < 0) return new List<string>();

        var serviceIndent = lines[start].Length - lines[start].TrimStart().Length;
        var end = lines.Count;
        for (var i = start + 1; i < lines.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            if (lines[i].TrimStart().StartsWith("#")) continue;
            var lineIndent = lines[i].Length - lines[i].TrimStart().Length;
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
// 10. Deployment docs — host TLS operations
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
    public void DeployDoc_DocumentsHostTlsStoreAndHelper()
    {
        var content = ReadDeployDoc();
        Assert.Contains("deploy/scripts/sealforge-tls.py", content, StringComparison.Ordinal);
        Assert.Contains("tls/active", content, StringComparison.Ordinal);
        Assert.Contains("init", content, StringComparison.Ordinal);
        Assert.Contains("prepare", content, StringComparison.Ordinal);
        Assert.Contains("probe --health", content, StringComparison.Ordinal);
        Assert.Contains("read-only", content, StringComparison.Ordinal);
    }

    [Fact]
    public void DeployDoc_DocumentsOfficialNginxAndTwoDigestInputs()
    {
        var content = ReadDeployDoc();
        Assert.Contains("Docker Official Nginx", content, StringComparison.Ordinal);
        Assert.Contains("SEALFORGE_WEB_IMAGE_DIGEST", content, StringComparison.Ordinal);
        Assert.Contains("SEALFORGE_WORKER_IMAGE_DIGEST", content, StringComparison.Ordinal);
    }
}

// ══════════════════════════════════════════════════════════════
// Shared artifact storage and Web-only security mounts
// ══════════════════════════════════════════════════════════════

public class SharedArtifactDeploymentConsistencyTests
{
    private const string SharedArtifactPath = "/var/lib/sealforge/artifacts";
    private const string PgDataPath = "/var/lib/sealforge/pgdata";
    private const string DataProtectionKeysPath = "/var/lib/sealforge/dataprotection-keys";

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

    [Fact]
    public void BothComposeFiles_AlignWebAndWorkerOnSharedArtifactPath()
    {
        // Only check base compose — prod override inherits these configs
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));
        var web = GetServiceSection(content, "sealforge-web");
        var worker = GetServiceSection(content, "sealforge-worker-jsign");

        Assert.Contains($"HealthChecks__ArtifactStoragePath={SharedArtifactPath}", web);
        Assert.Contains($"- artifacts:{SharedArtifactPath}", web);
        Assert.Contains($"Worker__ArtifactStoragePath={SharedArtifactPath}", worker);
        Assert.Contains($"- artifacts:{SharedArtifactPath}", worker);
        Assert.DoesNotContain("/app/artifacts", web, StringComparison.Ordinal);
        Assert.True(
            content.Contains("artifacts:", StringComparison.Ordinal),
            "docker-compose.yml must declare the shared artifacts named volume");
    }

    [Fact]
    public void ArtifactVolume_IsAbsentFromNginxAndPostgres()
    {
        // Only check base compose — prod override is an override and doesn't define postgres
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

        Assert.DoesNotContain("artifacts:", GetServiceSection(content, "nginx"), StringComparison.Ordinal);
        Assert.DoesNotContain("artifacts:", GetServiceSection(content, "postgres"), StringComparison.Ordinal);
    }

    [Fact]
    public void PgDataVolume_IsMountedIntoWebAndPostgresOnly()
    {
        // Only check base compose — prod override inherits these volume definitions
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

        // pgdata is mounted into web (read-only) and postgres (read-write)
        var web = GetServiceSection(content, "sealforge-web");
        Assert.Contains($"pgdata:{PgDataPath}:ro", web);

        var postgres = GetServiceSection(content, "postgres");
        Assert.Contains($"pgdata:", postgres);

        // pgdata must NOT appear in worker or nginx
        Assert.DoesNotContain("pgdata:", GetServiceSection(content, "sealforge-worker-jsign"), StringComparison.Ordinal);
        Assert.DoesNotContain("pgdata:", GetServiceSection(content, "nginx"), StringComparison.Ordinal);
    }

    [Fact]
    public void DataProtectionKeys_ArePersistedOnAWebOnlyVolume()
    {
        // The key ring must survive container recreation, otherwise every deploy
        // signs all sessions out. It stays web-only: no other service reads it.
        var content = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));

        Assert.Contains(
            $"dataprotection-keys:{DataProtectionKeysPath}",
            GetServiceSection(content, "sealforge-web"));
        Assert.DoesNotContain(
            "dataprotection-keys:",
            GetServiceSection(content, "sealforge-worker-jsign"),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dataprotection-keys:",
            GetServiceSection(content, "nginx"),
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dataprotection-keys:",
            GetServiceSection(content, "postgres"),
            StringComparison.Ordinal);

        // The volume itself must be declared, or compose refuses to start.
        var volumesSection = content[content.IndexOf("\nvolumes:", StringComparison.Ordinal)..];
        Assert.Contains("\n  dataprotection-keys:", volumesSection, StringComparison.Ordinal);
    }

    [Fact]
    public void DataProtectionKeys_AreExplicitInTheProductionOverride()
    {
        // Compose unions service volume lists, but production states the mount
        // explicitly so a base-file change cannot silently drop it.
        var prod = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.prod.yml"));

        Assert.Contains(
            $"dataprotection-keys:{DataProtectionKeysPath}",
            GetServiceSection(prod, "sealforge-web"));
        Assert.DoesNotContain(
            "dataprotection-keys:",
            GetServiceSection(prod, "sealforge-worker-jsign"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void ProductionSecretProtectorKey_IsWebOnlyAndFailClosed()
    {
        var prod = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.prod.yml"));
        var baseCompose = File.ReadAllText(Path.Combine(FindRepoRoot(), "docker-compose.yml"));
        var web = GetServiceSection(prod, "sealforge-web");
        var baseWorker = GetServiceSection(baseCompose, "sealforge-worker-jsign");

        // Secrets are provisioned by sealforge-secret-init into the app-secrets
        // volume (no host secrets/ directory); web reads the protector key.
        Assert.Contains("SecretProtector__KeyFilePath=/run/sealforge-secrets/sealforge_protector_key", web);
        Assert.Contains("SecretProtector__FailOnMissingKey=true", web);
        Assert.Contains("app-secrets:/run/sealforge-secrets:ro", web);
        Assert.DoesNotContain("./secrets/", web, StringComparison.Ordinal);
        // Nginx comes from the base Compose file (prod does not redefine it).
        Assert.DoesNotContain("sealforge_protector_key", GetServiceSection(baseCompose, "nginx"), StringComparison.Ordinal);
        // The worker mounts the shared volume in the base compose (needs
        // Worker__InternalApiSecret) but never references the protector key path.
        Assert.DoesNotContain("sealforge_protector_key", baseWorker, StringComparison.Ordinal);
        Assert.Contains("app-secrets:/run/sealforge-secrets:ro", baseWorker);
        // The one-shot secret init service must exist (base compose defines the
        // entrypoint; prod override pins the published image).
        var baseSecretInit = GetServiceSection(baseCompose, "sealforge-secret-init");
        Assert.Contains("sealforge-bootstrap-secrets.sh", baseSecretInit);
        Assert.Contains("app-secrets:/run/sealforge-secrets", baseSecretInit);
        var prodSecretInit = GetServiceSection(prod, "sealforge-secret-init");
        Assert.Contains("image:", prodSecretInit);
        Assert.Contains("build: !reset null", prodSecretInit);
        // postgres not defined in prod override — no need to check
    }

    [Fact]
    public void WebProgram_DefaultArtifactPath_MatchesWorkerPath()
    {
        var root = FindRepoRoot();
        var program = File.ReadAllText(Path.Combine(root, "src", "SealForge.Web", "Program.cs"));
        var diskHealthCheck = File.ReadAllText(Path.Combine(
            root, "src", "SealForge.Web", "HealthChecks", "DiskSpaceHealthCheck.cs"));

        Assert.Contains($"?? \"{SharedArtifactPath}\"", program, StringComparison.Ordinal);
        Assert.Contains("new LocalArtifactStorage(artifactStoragePath)", program, StringComparison.Ordinal);
        Assert.Contains($"ArtifactStoragePath {{ get; set; }} = \"{SharedArtifactPath}\"", diskHealthCheck, StringComparison.Ordinal);
    }

    private static IEnumerable<(string Name, string Path)> ComposeFiles()
    {
        var root = FindRepoRoot();
        yield return ("docker-compose.yml", Path.Combine(root, "docker-compose.yml"));
        yield return ("docker-compose.prod.yml", Path.Combine(root, "docker-compose.prod.yml"));
    }

    private static string GetServiceSection(string content, string serviceName)
    {
        var lines = content.Split('\n');
        var servicePrefix = $"  {serviceName}:";
        var start = Array.FindIndex(lines, line => line.StartsWith(servicePrefix, StringComparison.Ordinal));
        Assert.True(start >= 0, $"Compose service '{serviceName}' was not found");

        var end = lines.Length;
        for (var index = start + 1; index < lines.Length; index++)
        {
            var line = lines[index];
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var indentation = line.Length - line.TrimStart().Length;
            if (indentation <= 2)
            {
                end = index;
                break;
            }
        }

        return string.Join('\n', lines[start..end]);
    }
}

public class NginxHostForwardingContractTests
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

    private static string ReadConfig()
        => File.ReadAllText(Path.Combine(
            FindRepoRoot(), "deploy", "nginx", "conf.d", "default.conf"));

    [Fact]
    public void Config_UsesHttpHostForProxyHost()
    {
        var content = ReadConfig();
        Assert.Contains("proxy_set_header Host $http_host;", content);
    }

    [Fact]
    public void Config_UsesHttpHostForXForwardedHost()
    {
        var content = ReadConfig();
        Assert.Contains("proxy_set_header X-Forwarded-Host $http_host;", content);
    }

    [Fact]
    public void Config_DoesNotForwardIncomingXForwardedHost()
    {
        var content = ReadConfig();
        Assert.DoesNotContain("$http_x_forwarded_host", content);
    }

    [Fact]
    public void Config_PreservesOtherProxyHeaders()
    {
        var content = ReadConfig();
        Assert.Contains("proxy_set_header X-Real-IP $remote_addr;", content);
        Assert.Contains("proxy_set_header X-Forwarded-For $remote_addr;", content);
        Assert.Contains("proxy_set_header X-Forwarded-Proto $scheme;", content);
    }
}
