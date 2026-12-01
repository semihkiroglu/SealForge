using MudBlazor;
using SealForge.Domain.Enums;

namespace SealForge.Web.Ui;

public static class SigningJobStatusColor
{
    public static Color Of(SigningJobStatus status) => status switch
    {
        SigningJobStatus.ReadyForDownload => Color.Success,
        SigningJobStatus.Failed or SigningJobStatus.BlockedByTokenState => Color.Error,
        SigningJobStatus.Cancelled => Color.Secondary,
        SigningJobStatus.Expired or SigningJobStatus.AwaitingAdminApproval => Color.Warning,
        _ => Color.Info
    };
}
