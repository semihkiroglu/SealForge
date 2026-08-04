using SealForge.Domain.Entities;
using SealForge.Domain.Enums;

namespace SealForge.Tests;

public sealed class AdminPinJobFlowTests
{
    [Fact]
    public void MissingPin_HoldsJobAndRequeuesAfterAdminApproval()
    {
        var job = new SigningJob("job-1", "artifact.exe", ArtifactType.Exe);
        job.Enqueue();
        job.StartProcessing();
        job.AwaitAdminApproval("PIN required — administrator PIN re-entry is required.");

        Assert.Equal(SigningJobStatus.AwaitingAdminApproval, job.Status);
        Assert.Null(job.LeasedBy);
        Assert.Contains("PIN required", job.FailureReason, StringComparison.OrdinalIgnoreCase);

        job.RequeueAfterAdminApproval();

        Assert.Equal(SigningJobStatus.Queued, job.Status);
        Assert.Null(job.FailureReason);
        Assert.True(job.TryAcquireLease("worker-1", TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public void TokenFailureZeroize_UsesAdminApprovalStatusWithoutAutoRetry()
    {
        var job = new SigningJob("job-2", "artifact.exe", ArtifactType.Exe);
        job.Enqueue();
        job.StartProcessing();
        job.AwaitAdminApproval("PIN zeroized after token access failure; administrator PIN re-entry is required.");

        Assert.Equal(SigningJobStatus.AwaitingAdminApproval, job.Status);
        Assert.False(job.TryAcquireLease("worker-1", TimeSpan.FromMinutes(1)));
    }
}
