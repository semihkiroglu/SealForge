using SealForge.Domain.Entities;
using SealForge.Domain.Enums;

namespace SealForge.Tests;

public sealed class DashboardPerUserStatisticsTests
{
    private static readonly string WebProjectDir = FindWebProjectDir();

    [Fact]
    public void Dashboard_QueriesOnlyCurrentUsersJobsForPersonalScope()
    {
        var content = ReadWebFile("Components/Pages/Dashboard.razor");

        Assert.Contains("Where(job => job.UserId == _userId.Value)", content, StringComparison.Ordinal);
        Assert.Contains("Only jobs submitted by @DisplayName are included.", content, StringComparison.Ordinal);
        Assert.Contains("ScopeStatistics Personal", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_SeparatesAdminSystemScopeFromPersonalScope()
    {
        var content = ReadWebFile("Components/Pages/Dashboard.razor");

        Assert.Contains("if (IsAdmin)", content, StringComparison.Ordinal);
        Assert.Contains("LoadScopeStatisticsAsync(Db.SigningJobs.AsNoTracking(), cutoff)", content, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"dashboard-stat-users\"", content, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"dashboard-token-status\"", content, StringComparison.Ordinal);
    }

    [Fact]
    public void Dashboard_UsesFourColumnResponsiveStatCardGrid()
    {
        var content = ReadWebFile("Components/Pages/Dashboard.razor");

        Assert.Contains("<MudItem xs=\"12\" sm=\"6\" md=\"3\">", content, StringComparison.Ordinal);
        Assert.Contains("sf-stat-card", content, StringComparison.Ordinal);
        Assert.Contains("Last24HourJobs", content, StringComparison.Ordinal);
    }

    [Fact]
    public void InteractiveSign_AssignsCreatedJobToAuthenticatedUser()
    {
        var content = ReadWebFile("Components/Pages/Sign.razor");

        Assert.Contains("job.AssignToUser(userId.Value);", content, StringComparison.Ordinal);
        Assert.Contains("The authenticated user identity could not be resolved.", content, StringComparison.Ordinal);
    }

    [Fact]
    public void SigningJob_AssignToUserRejectsEmptyIdAndStoresOwner()
    {
        var job = new SigningJob("external-1", "sample.exe", ArtifactType.Exe);
        var userId = Guid.NewGuid();

        job.AssignToUser(userId);

        Assert.Equal(userId, job.UserId);
        Assert.Throws<ArgumentException>(() => job.AssignToUser(Guid.Empty));
    }

    private static string ReadWebFile(string relativePath)
    {
        var fullPath = Path.Combine(WebProjectDir, relativePath);
        Assert.True(File.Exists(fullPath), $"Expected file not found: {fullPath}");
        return File.ReadAllText(fullPath);
    }

    private static string FindWebProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "SealForge.Web");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate src/SealForge.Web/");
    }
}
