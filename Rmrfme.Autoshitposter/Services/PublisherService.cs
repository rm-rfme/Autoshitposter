using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Autoshitposter.Services;

/// <summary>
/// Background service: every 30 seconds publishes all due posts across all active channels.
/// </summary>
public class PublisherService(
    IServiceScopeFactory      scopeFactory,
    ITelegramBotClient        bot,
    PublisherState            publisherState,
    ILogger<PublisherService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Сервис публикации запущен");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (publisherState.IsGloballyPaused)
            {
                logger.LogDebug("Публикация приостановлена (глобально), пропускаем тик");
                continue;
            }

            try { await PublishDuePostsAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Необработанная ошибка в тике публикации");
            }
        }
    }

    private async Task PublishDuePostsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var due = await db.Posts
            .Where(p => p.Status == PostStatus.Queued && p.ScheduledAt <= DateTime.UtcNow)
            .Include(p => p.Channel)
            .OrderBy(p => p.ScheduledAt)
            .ToListAsync(ct);

        if (due.Count == 0) return;

        logger.LogInformation("Публикуем {Count} пост(ов)", due.Count);

        foreach (var post in due)
        {
            // Skip channels that have publishing paused
            if (post.Channel != null && publisherState.IsChannelPaused(post.Channel.Id))
            {
                logger.LogDebug("Канал {ChannelId} на паузе — пропускаем пост {PostId}",
                    post.Channel.Id, post.Id);
                continue;
            }

            try
            {
                await SendPostAsync(post, ct);
                post.Status      = PostStatus.Published;
                post.PublishedAt = DateTime.UtcNow;
                logger.LogInformation("Пост {Id} опубликован в канал {Channel}",
                    post.Id, post.Channel?.TelegramChannelId ?? "unknown");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ошибка публикации поста {Id}", post.Id);
                post.Status = PostStatus.Failed;
            }

            await db.SaveChangesAsync(ct);
        }
    }

    private Task SendPostAsync(Post post, CancellationToken ct)
    {
        if (post.Channel is null)
        {
            logger.LogWarning("Пост {Id} не привязан к каналу — пропускаем", post.Id);
            return Task.CompletedTask;
        }

        var chatId  = post.Channel.TelegramChannelId;
        var fileId  = new InputFileId(post.FileId);
        var caption = BuildCaption(post);

        return post.MediaType switch
        {
            MediaType.Photo     => bot.SendPhoto    (chatId, fileId, caption: caption, cancellationToken: ct),
            MediaType.Video     => bot.SendVideo    (chatId, fileId, caption: caption, cancellationToken: ct),
            MediaType.Animation => bot.SendAnimation(chatId, fileId, caption: caption, cancellationToken: ct),
            MediaType.Sticker   => bot.SendSticker  (chatId, fileId,                  cancellationToken: ct),
            MediaType.VideoNote => bot.SendVideoNote(chatId, fileId,                  cancellationToken: ct),
            _                   => bot.SendPhoto    (chatId, fileId, caption: caption, cancellationToken: ct),
        };
    }

    private static string? BuildCaption(Post post)
    {
        if (post.SkipFooter) return post.Caption;

        var footer = post.Channel?.Footer;
        if (string.IsNullOrEmpty(footer)) return post.Caption;

        return string.IsNullOrEmpty(post.Caption)
            ? footer
            : $"{post.Caption}\n\n{footer}";
    }
}
