using SealForge.Domain.Enums;

namespace SealForge.Web.Ui;

/// <summary>
/// Display text for signing job statuses. Every user-facing status string is
/// looked up here instead of calling <c>ToString()</c> on the enum, so the labels
/// can be moved to a localized resource set without touching the pages.
/// </summary>
public static class SigningJobStatusText
{
    public static string Of(SigningJobStatus status) => status switch
    {
        SigningJobStatus.Created => "Created",
        SigningJobStatus.Queued => "Queued",
        SigningJobStatus.AwaitingPin => "Awaiting PIN",
        SigningJobStatus.PendingApproval => "Awaiting approval",
        SigningJobStatus.Processing => "Processing",
        SigningJobStatus.ReadyForDownload => "Ready for download",
        SigningJobStatus.Failed => "Failed",
        SigningJobStatus.Cancelled => "Cancelled",
        SigningJobStatus.Rejected => "Rejected",
        SigningJobStatus.Expired => "Expired",
        SigningJobStatus.BlockedByTokenState => "Blocked by token state",
        _ => status.ToString()
    };

    /// <summary>
    /// Text for a status received as a string from the job API, where an
    /// unrecognized value must stay visible rather than throw.
    /// </summary>
    public static string Of(string? status) => status is not null &&
        Enum.TryParse<SigningJobStatus>(status, ignoreCase: true, out var parsed)
            ? Of(parsed)
            : status ?? "—";
}
