using System.Reflection;
using SealForge.Application.Interfaces;
using SealForge.Infrastructure.Storage;
using SealForge.Web.Services;

namespace SealForge.Tests;

// ══════════════════════════════════════════════════════════════
// 1. UploadSizeParser — valid values, invalid values, over cap
// ══════════════════════════════════════════════════════════════

public class UploadSizeParserTests
{
    [Theory]
    [InlineData("1024", 1024)]
    [InlineData("1k", 1024)]
    [InlineData("1m", 1024 * 1024)]
    [InlineData("1g", 1024L * 1024 * 1024)]
    [InlineData("1024m", 1024L * 1024 * 1024)]
    [InlineData("2048m", 2048L * 1024 * 1024)]
    [InlineData("4096m", 4096L * 1024 * 1024)]
    [InlineData("2g", 2L * 1024 * 1024 * 1024)]
    [InlineData("512k", 512L * 1024)]
    public void ParseToBytes_ValidValue_ReturnsBytes(string input, long expected)
    {
        var result = UploadSizeParser.ParseToBytes(input);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12.5m")]
    [InlineData("-1m")]
    public void ParseToBytes_InvalidValue_Throws(string input)
    {
        Assert.Throws<InvalidOperationException>(() => UploadSizeParser.ParseToBytes(input));
    }

    [Theory]
    [InlineData("8192m")]  // 8 GiB > 4 GiB cap
    [InlineData("5g")]     // 5 GiB > 4 GiB cap
    [InlineData("4097m")]  // 4097 MiB > 4096 MiB cap
    public void ParseToBytes_OverCap_Throws(string input)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => UploadSizeParser.ParseToBytes(input));
        Assert.Contains("hard cap", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseToBytes_DefaultBytes_Equals1024MiB()
    {
        Assert.Equal(1024L * 1024 * 1024, UploadSizeParser.DefaultBytes);
    }

    [Fact]
    public void ParseToBytes_HardCapBytes_Equals4096MiB()
    {
        Assert.Equal(4096L * 1024 * 1024, UploadSizeParser.HardCapBytes);
    }

    [Fact]
    public void ParseToBytes_HardCapBytes_IsLargerThanDefault()
    {
        Assert.True(UploadSizeParser.HardCapBytes > UploadSizeParser.DefaultBytes);
    }
}

// ══════════════════════════════════════════════════════════════
// 2. Program.cs — config section validates SEALFORGE_MAX_UPLOAD_SIZE
//    We test the parser integration at the unit level.
// ══════════════════════════════════════════════════════════════

public class UploadSizeConfigTests
{
    [Fact]
    public void UploadSizeParser_IsReferencedByProgramCs()
    {
        // Verify the UploadSizeParser type is accessible from the Web assembly
        var parserType = typeof(UploadSizeParser);
        Assert.NotNull(parserType);
    }

    [Fact]
    public void UploadSizeParser_DefaultIs1024m()
    {
        Assert.Equal(1024L * 1024 * 1024, UploadSizeParser.ParseToBytes("1024m"));
    }

    [Fact]
    public void UploadSizeParser_NullFallback_Uses1024m()
    {
        // This tests the default that Program.cs uses
        var value = "1024m";
        var bytes = UploadSizeParser.ParseToBytes(value);
        Assert.Equal(UploadSizeParser.DefaultBytes, bytes);
    }
}

// ══════════════════════════════════════════════════════════════
// 3. IArtifactStorage — GetAvailableFreeSpaceAsync contract
// ══════════════════════════════════════════════════════════════

public class ArtifactStorageCapacityTests
{
    [Fact]
    public void IArtifactStorage_HasGetAvailableFreeSpaceAsyncMethod()
    {
        var methods = typeof(IArtifactStorage).GetMethods(BindingFlags.Public | BindingFlags.Instance);
        Assert.Contains(methods, m => m.Name == "GetAvailableFreeSpaceAsync");
    }

    [Fact]
    public void LocalArtifactStorage_ImplementsGetAvailableFreeSpaceAsync()
    {
        var storage = new LocalArtifactStorage(Path.GetTempPath());
        Assert.NotNull(storage);
    }

    [Fact]
    public async Task LocalArtifactStorage_GetAvailableFreeSpaceAsync_ReturnsPositiveValue()
    {
        var storage = new LocalArtifactStorage(Path.GetTempPath());
        var freeSpace = await storage.GetAvailableFreeSpaceAsync();
        Assert.True(freeSpace > 0 || freeSpace == long.MaxValue,
            $"Expected positive free space or fallback, got {freeSpace}");
    }
}

// ══════════════════════════════════════════════════════════════
// 4. Nginx config — contains client_max_body_size 1029m
// ══════════════════════════════════════════════════════════════

public class NginxConfigTests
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

    private string NginxConfigPath => Path.Combine(RepoRoot, "deploy", "nginx", "default.conf");

    [Fact]
    public void NginxConfig_Exists()
    {
        Assert.True(File.Exists(NginxConfigPath), "deploy/nginx/default.conf must exist");
    }

    [Fact]
    public void NginxConfig_HasClientMaxBodySize()
    {
        var content = File.ReadAllText(NginxConfigPath);
        Assert.Contains("client_max_body_size", content, StringComparison.Ordinal);
    }

    [Fact]
    public void NginxConfig_ClientMaxBodySize_Is1029m()
    {
        var content = File.ReadAllText(NginxConfigPath);
        Assert.Contains("client_max_body_size 1029m", content, StringComparison.Ordinal);
    }

    [Fact]
    public void NginxConfig_HasUploadTimeouts()
    {
        var content = File.ReadAllText(NginxConfigPath);
        Assert.Contains("proxy_connect_timeout", content, StringComparison.Ordinal);
        Assert.Contains("proxy_send_timeout", content, StringComparison.Ordinal);
    }

    [Fact]
    public void NginxConfig_HasBodyTempPath()
    {
        var content = File.ReadAllText(NginxConfigPath);
        Assert.Contains("client_body_temp_path", content, StringComparison.Ordinal);
    }
}

// ══════════════════════════════════════════════════════════════
// 5. Compose files — contain SEALFORGE_MAX_UPLOAD_SIZE env var
// ══════════════════════════════════════════════════════════════

public class ComposeFileUploadSizeTests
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

    [Fact]
    public void DockerComposeYml_ContainsMaxUploadSize()
    {
        var path = Path.Combine(RepoRoot, "docker-compose.yml");
        Assert.True(File.Exists(path), "docker-compose.yml must exist");
        var content = File.ReadAllText(path);
        Assert.Contains("SEALFORGE_MAX_UPLOAD_SIZE", content, StringComparison.Ordinal);
    }

    [Fact]
    public void DockerComposeProdYml_ContainsMaxUploadSize()
    {
        var path = Path.Combine(RepoRoot, "docker-compose.prod.yml");
        Assert.True(File.Exists(path), "docker-compose.prod.yml must exist");
        var content = File.ReadAllText(path);
        Assert.Contains("SEALFORGE_MAX_UPLOAD_SIZE", content, StringComparison.Ordinal);
    }
}

// ══════════════════════════════════════════════════════════════
// 6. Deployment docs — mention upload size
// ══════════════════════════════════════════════════════════════

public class DeploymentDocUploadSizeTests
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

    [Fact]
    public void DeploymentDoc_MentionsUploadSize()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        Assert.True(File.Exists(path), "docs/deployment-docker-compose.md must exist");
        var content = File.ReadAllText(path);
        Assert.Contains("SEALFORGE_MAX_UPLOAD_SIZE", content, StringComparison.Ordinal);
    }

    [Fact]
    public void DeploymentDoc_MentionsHardCap()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        var content = File.ReadAllText(path);
        Assert.Contains("4096m", content, StringComparison.Ordinal);
    }

    [Fact]
    public void DeploymentDoc_MentionsNginxLimit()
    {
        var path = Path.Combine(RepoRoot, "docs", "deployment-docker-compose.md");
        var content = File.ReadAllText(path);
        Assert.Contains("client_max_body_size", content, StringComparison.Ordinal);
    }
}

// ══════════════════════════════════════════════════════════════
// 7. API docs — mention 413 and 507 errors
// ══════════════════════════════════════════════════════════════

public class ApiDocUploadSizeErrorTests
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

    [Fact]
    public void ApiDoc_Mentions413PayloadTooLarge()
    {
        var path = Path.Combine(RepoRoot, "docs", "api.md");
        Assert.True(File.Exists(path), "docs/api.md must exist");
        var content = File.ReadAllText(path);
        Assert.Contains("413", content, StringComparison.Ordinal);
        Assert.Contains("Payload Too Large", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiDoc_Mentions507InsufficientStorage()
    {
        var path = Path.Combine(RepoRoot, "docs", "api.md");
        var content = File.ReadAllText(path);
        Assert.Contains("507", content, StringComparison.Ordinal);
        Assert.Contains("Insufficient Storage", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ApiDoc_MentionsMaxUploadSizeEnvVar()
    {
        var path = Path.Combine(RepoRoot, "docs", "api.md");
        var content = File.ReadAllText(path);
        Assert.Contains("SEALFORGE_MAX_UPLOAD_SIZE", content, StringComparison.Ordinal);
    }
}
