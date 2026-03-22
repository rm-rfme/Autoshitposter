namespace Autoshitposter.Domain;

public class ManagedChannel
{
    public int Id { get; set; }

    /// <summary>Telegram channel identifier: "@username" or "-100…" numeric string.</summary>
    public string TelegramChannelId { get; set; } = null!;

    /// <summary>Display title of the channel (synced from Telegram).</summary>
    public string? Title { get; set; }

    /// <summary>Telegram user ID of the owner.</summary>
    public long OwnerUserId { get; set; }

    /// <summary>Footer appended to every post. Null/empty means no footer.</summary>
    public string? Footer { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public BotUser? Owner { get; set; }
    public ChannelSchedule? Schedule { get; set; }
    public List<Post> Posts { get; set; } = [];
}
