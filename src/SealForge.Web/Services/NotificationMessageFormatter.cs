using Microsoft.Extensions.Localization;
using SealForge.Domain.Enums;

namespace SealForge.Web.Services;

/// <summary>
/// Formats stored English notification prefixes in the current UI language and
/// exposes the same mapping to search so displayed text and search agree.
/// </summary>
public sealed class NotificationMessageFormatter(IStringLocalizer<SharedResource> localizer)
{
    private static readonly (SigningJobStatus Status, string Key)[] Prefixes =
    [
        (SigningJobStatus.ReadyForDownload, "Notifications.Message.SigningCompleted"),
        (SigningJobStatus.Failed, "Notifications.Message.SigningFailed"),
        (SigningJobStatus.Cancelled, "Notifications.Message.SigningCancelled"),
        (SigningJobStatus.Rejected, "Notifications.Message.SigningRejected"),
        (SigningJobStatus.BlockedByTokenState, "Notifications.Message.BlockedByTokenState"),
        (SigningJobStatus.Expired, "Notifications.Message.SigningExpired"),
        (SigningJobStatus.AwaitingPin, "Notifications.Message.AwaitingPin"),
        (SigningJobStatus.PendingApproval, "Notifications.Message.PendingApproval")
    ];

    public string Format(string message, SigningJobStatus? status)
    {
        var key = KeyFor(status);
        if (key is null)
            return message;

        var separator = message.IndexOf(": ", StringComparison.Ordinal);
        var detail = separator >= 0 ? message[(separator + 2)..] : message;
        return $"{localizer[key]}: {detail}";
    }

    public IReadOnlyList<SigningJobStatus> StatusesMatching(string searchText) =>
        string.IsNullOrWhiteSpace(searchText)
            ? []
            : Prefixes
                .Where(prefix => localizer[prefix.Key].Value.Contains(
                    searchText, StringComparison.OrdinalIgnoreCase))
                .Select(prefix => prefix.Status)
                .ToArray();

    private static string? KeyFor(SigningJobStatus? status) =>
        Prefixes.FirstOrDefault(prefix => prefix.Status == status).Key;
}
