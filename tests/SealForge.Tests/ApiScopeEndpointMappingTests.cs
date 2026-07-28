using System.IO;

namespace SealForge.Tests;

public class ApiScopeEndpointMappingTests
{
    [Fact]
    public void V1EndpointsDeclareExplicitScopes()
    {
        var program = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "SealForge.Web", "Program.cs"));

        Assert.Contains("v1Api.MapPost(\"/signing-jobs\"", program, StringComparison.Ordinal);
        Assert.Contains("v1Api.MapGet(\"/signing-jobs/{jobId:guid}\"", program, StringComparison.Ordinal);
        Assert.Contains("v1Api.MapGet(\"/signing-jobs/{jobId:guid}/download\"", program, StringComparison.Ordinal);
        Assert.Contains(".RequireApiScope(ApiScopes.Submit)", program, StringComparison.Ordinal);
        Assert.Contains(".RequireApiScope(ApiScopes.Status)", program, StringComparison.Ordinal);
        Assert.Contains(".RequireApiScope(ApiScopes.Download)", program, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthenticationAndAccessAuditUseProcessedConnectionIpOnly()
    {
        var handler = File.ReadAllText(Path.Combine(
            FindRepoRoot(), "src", "SealForge.Web", "Auth", "ApiKeyAuthenticationHandler.cs"));
        var program = File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "SealForge.Web", "Program.cs"));

        Assert.DoesNotContain("Request.Headers[\"X-Forwarded-For\"]", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("Request.Headers[\"X-Forwarded-For\"]", program, StringComparison.Ordinal);
        Assert.Contains("Connection.RemoteIpAddress", handler, StringComparison.Ordinal);
        Assert.Contains("Connection.RemoteIpAddress", program, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposePinsReverseProxyTrustBoundaryAndDoesNotPublishWeb()
    {
        foreach (var composeFile in new[] { "docker-compose.yml", "docker-compose.prod.yml" })
        {
            var content = File.ReadAllText(Path.Combine(FindRepoRoot(), composeFile));

            Assert.Contains("ipv4_address: 172.30.0.2", content, StringComparison.Ordinal);
            Assert.Contains("ForwardedHeaders__KnownProxies__0=172.30.0.2", content, StringComparison.Ordinal);
            Assert.Contains("subnet: 172.30.0.0/24", content, StringComparison.Ordinal);
            Assert.Contains("expose:", content, StringComparison.Ordinal);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "SealForge.Web")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
