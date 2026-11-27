namespace SealForge.Domain.Entities;

/// <summary>
/// Per-user acknowledgement of an active notification. Health acknowledgements
/// hide the notification while the underlying warning stays active and are
/// removed when the warning resolves.
/// </summary>
public sealed class NotificationAcknowledgement
{
    public Guid UserId { get; private set; }
    public string Source { get; private set; } = string.Empty;
    public string Key { get; private set; } = string.Empty;
    public DateTimeOffset AcknowledgedAtUtc { get; private set; }

    private NotificationAcknowledgement()
    {
    }

    public NotificationAcknowledgement(
        Guid userId,
        string source,
        string key,
        DateTimeOffset acknowledgedAtUtc)
    {
        UserId = userId;
        Source = source;
        Key = key;
        AcknowledgedAtUtc = acknowledgedAtUtc;
    }
}
