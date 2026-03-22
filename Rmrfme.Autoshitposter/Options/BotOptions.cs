namespace Autoshitposter.Options;

public class BotOptions
{
    /// <summary>Bot token from @BotFather.</summary>
    public string Token { get; set; } = null!;

    /// <summary>Telegram user ID of the owner (only sender who can queue posts).</summary>
    public long OwnerId { get; set; }

    /// <summary>Target channel: "@username" or "-100…" numeric ID.</summary>
    public string TargetChannelId { get; set; } = null!;

    /// <summary>Secret token sent by Telegram in X-Telegram-Bot-Api-Secret-Token header.</summary>
    public string WebhookSecret { get; set; } = null!;

    /// <summary>
    /// Public HTTPS base URL of this service (e.g. "https://bot.example.com").
    /// When set, the bot auto-registers the webhook on startup.
    /// Leave empty to register the webhook manually.
    /// </summary>
    public string? WebhookUrl { get; set; }

    /// <summary>
    /// Footer appended to every published post, e.g. "sent via @mybot".
    /// Appended after a blank line if the post has a caption; used as-is if not.
    /// Leave empty to publish without any footer.
    /// </summary>
    public string? PostFooter { get; set; }
}
