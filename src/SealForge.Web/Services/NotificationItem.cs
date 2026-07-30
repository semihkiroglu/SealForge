namespace SealForge.Web.Services;

/// <summary>
/// Origin of a notification shown in the interactive application shell.
/// </summary>
public enum NotificationSource
{
    Health,
    Signing
}

/// <summary>
/// Presentation category used to select an icon and colour in the notification menu.
/// </summary>
public enum NotificationKind
{
    Critical,
    Success,
    Error,
    Warning,
    Info
}

/// <summary>
/// A single in-memory notification for the current Blazor circuit.
/// </summary>
public sealed class NotificationItem
{
    public NotificationItem(
        NotificationSource source,
        NotificationKind kind,
        string key,
        string message,
        DateTimeOffset timestamp,
        string targetUrl)
    {
        Id = Guid.NewGuid();
        Source = source;
        Kind = kind;
        Key = key;
        Message = message;
        Timestamp = timestamp;
        TargetUrl = targetUrl;
    }

    public Guid Id { get; }
    public NotificationSource Source { get; }
    public NotificationKind Kind { get; }
    public string Key { get; }
    public string Message { get; private set; } = null!;
    public DateTimeOffset Timestamp { get; }
    public string TargetUrl { get; }
    public bool IsRead { get; private set; }

    public void MarkAsRead()
    {
        IsRead = true;
    }

    public void UpdateMessage(string message)
    {
        Message = message;
    }
}
