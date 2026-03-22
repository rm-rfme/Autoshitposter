namespace Autoshitposter.Options;

public class BotOptions
{
    /// <summary>Bot token from @BotFather.</summary>
    public string Token { get; set; } = null!;

    /// <summary>Secret token sent by Telegram in X-Telegram-Bot-Api-Secret-Token header.</summary>
    public string WebhookSecret { get; set; } = null!;

    /// <summary>
    /// Public HTTPS base URL of this service (e.g. "https://bot.example.com").
    /// When set, the bot auto-registers the webhook on startup.
    /// </summary>
    public string? WebhookUrl { get; set; }

    // ── Bootstrap-only (used once on first run, then ignored) ─────────────────

    /// <summary>
    /// Bootstrap: Telegram user ID of the first owner.
    /// Used only if no managed channels exist yet.
    /// </summary>
    public long BootstrapOwnerId { get; set; }

    /// <summary>
    /// Bootstrap: target channel for the first owner ("@username" or "-100…").
    /// Used only if no managed channels exist yet.
    /// </summary>
    public string? BootstrapChannelId { get; set; }
}
