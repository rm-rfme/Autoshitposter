namespace Autoshitposter.Domain;

public class BotUser
{
    /// <summary>Telegram user ID (primary key).</summary>
    public long Id { get; set; }

    public string? Username { get; set; }
    public string? FirstName { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    public List<ManagedChannel> ManagedChannels { get; set; } = [];
}
