namespace Autoshitposter.Domain;

/// <summary>
/// Tracks which threshold notifications have already been sent for a channel's queue.
/// Prevents duplicate notifications and supports re-sending after the queue refills.
/// </summary>
public class SentNotification
{
    public int Id { get; set; }
    public int ManagedChannelId { get; set; }
    public NotificationType Type { get; set; }
    public DateTime SentAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The scheduled time of the last queued post when the notification was sent.
    /// If the queue later extends past this by more than 1 day, the notification is
    /// considered stale and may fire again when the queue drains.
    /// </summary>
    public DateTime QueueEndWhenSent { get; set; }

    public ManagedChannel? Channel { get; set; }
}

public enum NotificationType
{
    Days3      = 0,
    Days2      = 1,
    Days1      = 2,
    Hours12    = 3,
    Hours6     = 4,
    Hours2     = 5,
    Hours1     = 6,
    QueueEmpty = 7,
}
