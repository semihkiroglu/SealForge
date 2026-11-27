namespace SealForge.Web.Services;

/// <summary>
/// Reads current health and signing state and exposes circuit-local notifications.
/// </summary>
public interface INotificationService
{
    IReadOnlyList<NotificationItem> Notifications { get; }

    int UnreadCount { get; }

    Task RefreshAsync(CancellationToken cancellationToken = default);

    Task MarkAsReadAsync(Guid notificationId);

    Task MarkAllAsReadAsync();
}
