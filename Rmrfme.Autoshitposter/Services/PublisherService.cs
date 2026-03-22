using Autoshitposter.Data;
using Autoshitposter.Domain;
using Autoshitposter.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace Autoshitposter.Services;

/// <summary>
/// Фоновый сервис: каждые 30 секунд проверяет очередь и публикует подошедшие посты в канал.
/// </summary>
public class PublisherService(
    IServiceScopeFactory      scopeFactory,
    ITelegramBotClient        bot,
    PublisherState            publisherState,
    IOptions<BotOptions>      botOptions,
    ILogger<PublisherService> logger) : BackgroundService
{
    private readonly BotOptions _botOptions = botOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        logger.LogInformation("Сервис публикации запущен");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(ct))
        {
            if (publisherState.IsPaused)
            {
                logger.LogDebug("Публикация приостановлена, пропускаем тик");
                continue;
            }

            try
            {
                await PublishDuePostsAsync(ct);
            }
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
            .OrderBy(p => p.ScheduledAt)
            .ToListAsync(ct);

        if (due.Count == 0) return;

        logger.LogInformation("Публикуем {Count} пост(ов)", due.Count);

        foreach (var post in due)
        {
            try
            {
                await SendPostAsync(post, ct);

                post.Status    = PostStatus.Published;
                post.PublishedAt = DateTime.UtcNow;
                logger.LogInformation("Пост {Id} опубликован в {Channel}", post.Id, _botOptions.TargetChannelId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ошибка публикации поста {Id}", post.Id);
                post.Status = PostStatus.Failed;
            }

            // Сохраняем результат сразу, чтобы не опубликовать пост повторно при следующем тике
            await db.SaveChangesAsync(ct);
        }
    }

    private Task SendPostAsync(Post post, CancellationToken ct)
    {
        var chatId  = _botOptions.TargetChannelId;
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

    private string? BuildCaption(Post post)
    {
        var footer = _botOptions.PostFooter;
        if (string.IsNullOrEmpty(footer))
            return post.Caption;

        return string.IsNullOrEmpty(post.Caption)
            ? footer
            : $"{post.Caption}\n\n{footer}";
    }
}
