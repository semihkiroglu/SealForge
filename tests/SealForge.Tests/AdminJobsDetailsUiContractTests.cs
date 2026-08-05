namespace SealForge.Tests;

public sealed class AdminJobsDetailsUiContractTests
{
    [Fact]
    public void JobsPage_UsesAdminRowClickAndLoadsJobScopedDetails()
    {
        var page = ReadWebFile("Components", "Pages", "Admin", "Jobs", "Index.razor");

        Assert.Contains("InteractiveAdminPolicy", page);
        Assert.Contains("@inject IDialogService DialogService", page);
        Assert.Contains("OnRowClick", page);
        Assert.Contains("SigningJobDetailsDialog", page);
        Assert.Contains("job.ErrorCode", page);
        Assert.Contains("Where(item => item.SigningJobId == job.Id)", page);
        Assert.Contains("Where(item => item.JobId == job.Id)", page);
        Assert.Contains("OrderBy(item => item.OccurredAt)", page);
        Assert.Contains("OrderByDescending(item => item.OccurredAt)", page);
    }

    [Fact]
    public void JobDetailsDialog_RendersLayeredFailureStoryAndAuditTimeline()
    {
        var dialog = ReadWebFile("Components", "Pages", "Admin", "Jobs", "SigningJobDetailsDialog.razor");

        Assert.Contains("Failure summary (L1)", dialog);
        Assert.Contains("Error code", dialog);
        Assert.Contains("Failure reason", dialog);
        Assert.Contains("Diagnostic detail (L2)", dialog);
        Assert.Contains("@Job.FailureDetail", dialog);
        Assert.Contains("Job events timeline", dialog);
        Assert.Contains("@jobEvent.EventType", dialog);
        Assert.Contains("@jobEvent.Details", dialog);
        Assert.Contains("Audit records for this job", dialog);
        Assert.Contains("Filtered by job ID", dialog);
        Assert.Contains("@audit.SanitizedData", dialog);
    }

    [Fact]
    public void FailureDetail_IsOnlyReferencedByAdminJobsSurface()
    {
        var dialog = ReadWebFile("Components", "Pages", "Admin", "Jobs", "SigningJobDetailsDialog.razor");
        var requests = ReadWebFile("Components", "Pages", "Requests.razor");
        var sign = ReadWebFile("Components", "Pages", "Sign.razor");

        Assert.Contains("FailureDetail", dialog);
        Assert.DoesNotContain("FailureDetail", requests);
        Assert.DoesNotContain("FailureDetail", sign);
    }

    private static string ReadWebFile(params string[] relativePath)
        => File.ReadAllText(Path.Combine([FindRepoRoot(), "src", "SealForge.Web", .. relativePath]));

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "SealForge.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
