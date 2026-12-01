namespace SealForge.Tests;

public sealed class JobDownloadEndpointContractTests
{
    [Fact]
    public void InteractiveDownloadRequiresOwnerBoundTicketAndKeepsTicketOutOfUrl()
    {
        var root = FindRepoRoot();
        var program = File.ReadAllText(Path.Combine(root, "src", "SealForge.Web", "Program.cs"));
        var jobs = File.ReadAllText(Path.Combine(root, "src", "SealForge.Web", "Components", "Pages", "Jobs.razor"));
        var appJs = File.ReadAllText(Path.Combine(root, "src", "SealForge.Web", "wwwroot", "app.js"));
        var issueRouteStart = program.IndexOf(
            "app.MapPost(\"/jobs/{jobId:guid}/download-ticket\"",
            StringComparison.Ordinal);
        var issueRouteEnd = program.IndexOf(
            ".WithName(\"IssueOwnArtifactDownloadTicket\")",
            issueRouteStart,
            StringComparison.Ordinal);
        var downloadRouteStart = program.IndexOf(
            "app.MapGet(\"/jobs/{jobId:guid}/download\"",
            StringComparison.Ordinal);
        var downloadRouteEnd = program.IndexOf(
            ".WithName(\"DownloadOwnSignedArtifact\")",
            downloadRouteStart,
            StringComparison.Ordinal);

        Assert.True(issueRouteStart >= 0 && issueRouteEnd > issueRouteStart);
        Assert.True(downloadRouteStart >= 0 && downloadRouteEnd > downloadRouteStart);
        var issueRoute = program[issueRouteStart..issueRouteEnd];
        var downloadRoute = program[downloadRouteStart..downloadRouteEnd];

        Assert.Contains(".RequireAuthorization(AuthConstants.InteractiveUserPolicy)", issueRoute, StringComparison.Ordinal);
        Assert.Contains("HttpOnly = true", issueRoute, StringComparison.Ordinal);
        Assert.Contains("SameSite = SameSiteMode.Strict", issueRoute, StringComparison.Ordinal);
        Assert.Contains("Path = $\"/jobs/{job.Id:D}/download\"", issueRoute, StringComparison.Ordinal);
        Assert.Contains(".RequireAuthorization(AuthConstants.InteractiveUserPolicy)", downloadRoute, StringComparison.Ordinal);
        Assert.Contains("job.UserId != ownerId", downloadRoute, StringComparison.Ordinal);
        Assert.Contains("ticketStore.TryConsume(", downloadRoute, StringComparison.Ordinal);
        Assert.True(
            downloadRoute.IndexOf("ticketStore.TryConsume(", StringComparison.Ordinal) <
            downloadRoute.IndexOf("storage.RetrieveAsync(", StringComparison.Ordinal));
        Assert.Contains("SealForge.downloadArtifact", jobs, StringComparison.Ordinal);
        Assert.DoesNotContain("Href=\"@($\"/jobs/{_jobStatus.JobId}/download\")", jobs, StringComparison.Ordinal);
        Assert.Contains("link.download = ''", appJs, StringComparison.Ordinal);
        Assert.DoesNotContain("new Blob", appJs, StringComparison.Ordinal);
        Assert.DoesNotContain("URL.createObjectURL", appJs, StringComparison.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "src", "SealForge.Web")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
