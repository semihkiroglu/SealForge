namespace SealForge.Web.Services;

/// <summary>
/// Reads active notifications and the current user's persistent history.
/// </summary>
public interface INotificationService
{
    IReadOnlyList<NotificationItem> Notifications { get; }

    int UnreadCount { get; }

    event Action? ReadStateChanged;

    Task RefreshAsync(CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<NotificationItem> Items, int Total)> GetHistoryAsync(
        int offset,
        int limit,
        CancellationToken cancellationToken = default,
        string? searchText = null,
        bool? isRead = null,
        DateTimeOffset? fromUtc = null,
        DateTimeOffset? toUtc = null);

    Task<bool> SetReadAsync(Guid notificationId, bool isRead, CancellationToken cancellationToken = default);

    Task MarkAllAsReadAsync(CancellationToken cancellationToken = default);
}
