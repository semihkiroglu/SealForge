using MudBlazor;
using SealForge.Domain.Enums;
using SealForge.Web.Ui;

namespace SealForge.Tests;

public sealed class SigningJobStatusColorTests
{
    [Theory]
    [InlineData(SigningJobStatus.Created, Color.Info)]
    [InlineData(SigningJobStatus.Queued, Color.Info)]
    [InlineData(SigningJobStatus.AwaitingAdminApproval, Color.Warning)]
    [InlineData(SigningJobStatus.Processing, Color.Info)]
    [InlineData(SigningJobStatus.ReadyForDownload, Color.Success)]
    [InlineData(SigningJobStatus.Failed, Color.Error)]
    [InlineData(SigningJobStatus.Cancelled, Color.Secondary)]
    [InlineData(SigningJobStatus.Expired, Color.Warning)]
    [InlineData(SigningJobStatus.BlockedByTokenState, Color.Error)]
    public void Of_UsesSameColorForEachStatus(SigningJobStatus status, Color expected)
    {
        Assert.Equal(expected, SigningJobStatusColor.Of(status));
    }

    [Fact]
    public void Of_UsesInfoForUnknownStatus()
    {
        Assert.Equal(Color.Info, SigningJobStatusColor.Of((SigningJobStatus)999));
    }
}
