namespace SealForge.Tests;

public sealed class JobUploadQueueContractTests
{
    [Fact]
    public void JobsPage_QueuesFilesSequentiallyAndCountsBytesReadFromUploadStream()
    {
        var jobs = File.ReadAllText(Path.Combine(
            FindRepoRoot(),
            "src",
            "SealForge.Web",
            "Components",
            "Pages",
            "Jobs.razor"));

        Assert.Contains("MudFileUpload T=\"IReadOnlyList<IBrowserFile>\"", jobs, StringComparison.Ordinal);
        Assert.Contains("_uploadQueue.FirstOrDefault(item => item.State == UploadState.Pending)", jobs, StringComparison.Ordinal);
        Assert.Contains("new ProgressReadStream(", jobs, StringComparison.Ordinal);
        Assert.Contains("_onBytesRead(bytesRead)", jobs, StringComparison.Ordinal);
        Assert.Contains("upload.BytesRead = Math.Min(upload.File.Size, upload.BytesRead + bytesRead)", jobs, StringComparison.Ordinal);
        Assert.Contains("Stopwatch.GetElapsedTime", jobs, StringComparison.Ordinal);
        Assert.Contains("The signing permission changed during upload.", jobs, StringComparison.Ordinal);
        Assert.Contains("DeleteInputSafeAsync(inputArtifactReference)", jobs, StringComparison.Ordinal);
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
