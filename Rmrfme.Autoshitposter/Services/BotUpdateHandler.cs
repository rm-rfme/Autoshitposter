using Autoshitposter.Data;
using Autoshitposter.Domain;
using Autoshitposter.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace Autoshitposter.Services;

/// <summary>
/// Обрабатывает все входящие Telegram-апдейты: медиа-сообщения, команды, callback-кнопки.
/// Scoped — один экземпляр на запрос.
/// </summary>
public class BotUpdateHandler(
    AppDbContext              db,
    ScheduleService           schedule,
    ITelegramBotClient        bot,
    PublisherState            publisherState,
    QueueBatchNotifier        batchNotifier,
    IOptions<BotOptions>      options,
    ILogger<BotUpdateHandler> logger)
{
    // Сериализуем выдачу слотов + сохранение в БД, чтобы пакетные загрузки
    // не получили одинаковое время публикации из-за конкурентных запросов.
    private static readonly SemaphoreSlim PhotoLock = new(1, 1);

    private BotOptions Opts => options.Value;

    // ── Точка входа ───────────────────────────────────────────────────────────

    public async Task HandleAsync(WebhookUpdate update, CancellationToken ct)
    {
        if (update.Message is { } msg)
        {
            if (msg.From?.Id != Opts.OwnerId)
            {
                logger.LogDebug("Сообщение от незнакомого пользователя {Id} — игнорируем", msg.From?.Id);
                return;
            }
            await HandleMessageAsync(msg, ct);
            return;
        }

        if (update.CallbackQuery is { } cb)
        {
            if (cb.From.Id != Opts.OwnerId)
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                return;
            }
            await HandleCallbackAsync(cb, ct);
        }
    }

    // ── Роутинг входящих сообщений ────────────────────────────────────────────

    private async Task HandleMessageAsync(WebhookMessage message, CancellationToken ct)
    {
        // Команды обрабатываем всегда, даже если в сообщении есть медиа
        var cmd = ExtractCommand(message.Text);
        if (cmd != null)
        {
            await HandleCommandAsync(cmd, message.Chat.Id, ct);
            return;
        }

        // Извлекаем медиа-элемент. Если в сообщении только текст — молча игнорируем.
        var media = ExtractMedia(message);
        if (media is null) return;

        var (fileId, mediaType) = media.Value;
        await QueueMediaAsync(message.Chat.Id, fileId, mediaType, message.Caption, ct);
    }

    // ── Обработка команд ──────────────────────────────────────────────────────

    private async Task HandleCommandAsync(string cmd, long chatId, CancellationToken ct)
    {
        switch (cmd)
        {
            case "/start":
                await bot.SendMessage(chatId, Texts.Start, cancellationToken: ct);
                break;
            case "/help":
                await bot.SendMessage(chatId, Texts.Help, cancellationToken: ct);
                break;
            case "/admin" or "/menu":
                await SendAdminMenuAsync(chatId, ct);
                break;
            case "/queue":
                await SendQueueListAsync(chatId, ct);
                break;
            case "/stats":
                await SendStatsAsync(chatId, ct);
                break;
            case "/pause":
                publisherState.Pause();
                await bot.SendMessage(chatId, "⏸ Публикация приостановлена.", cancellationToken: ct);
                logger.LogInformation("Публикация приостановлена командой /pause");
                break;
            case "/resume":
                publisherState.Resume();
                await bot.SendMessage(chatId, "▶️ Публикация возобновлена.", cancellationToken: ct);
                logger.LogInformation("Публикация возобновлена командой /resume");
                break;
        }
    }

    // ── Постановка медиа в очередь ────────────────────────────────────────────

    private async Task QueueMediaAsync(
        long chatId, string fileId, MediaType mediaType, string? caption,
        CancellationToken ct)
    {
        // Захватываем блокировку: выдача слота и сохранение поста — атомарно,
        // чтобы при пакетной загрузке нескольких файлов слоты не совпадали.
        await PhotoLock.WaitAsync(ct);
        try
        {
            var scheduledAt = await schedule.NextSlotAsync(ct);

            var post = new Post
            {
                FileId    = fileId,
                MediaType = mediaType,
                Caption   = caption,
                ScheduledAt = scheduledAt,
            };

            db.Posts.Add(post);
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Пост {Id} ({Type}) поставлен в очередь на {At:u}",
                post.Id, mediaType, scheduledAt);

            // Откладываем уведомление: при пакетной загрузке несколько постов
            // объединятся в одно сообщение через 2 секунды.
            batchNotifier.Schedule(chatId);
        }
        finally
        {
            PhotoLock.Release();
        }
    }

    // ── Обработка callback-кнопок ─────────────────────────────────────────────

    private async Task HandleCallbackAsync(WebhookCallbackQuery cb, CancellationToken ct)
    {
        var data      = cb.Data ?? "";
        var chatId    = cb.Message?.Chat.Id ?? cb.From.Id;
        var messageId = cb.Message?.MessageId;

        // EditMessageText не работает для медиа-сообщений (фото, видео, стикеры).
        // Если callback пришёл из карточки поста — отправляем новое сообщение.
        bool canEditAsText = messageId.HasValue && !IsMediaMessage(cb.Message);

        try
        {
            switch (data)
            {
                case "admin":
                    await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                    if (canEditAsText)
                        await EditAdminMenuAsync(chatId, messageId!.Value, ct);
                    else
                    {
                        await DeleteSourceMessageAsync(chatId, messageId, ct);
                        await SendAdminMenuAsync(chatId, ct);
                    }
                    return;

                case "queue":
                    await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                    if (canEditAsText)
                        await EditQueueListAsync(chatId, messageId!.Value, ct);
                    else
                    {
                        await DeleteSourceMessageAsync(chatId, messageId, ct);
                        await SendQueueListAsync(chatId, ct);
                    }
                    return;

                case "pause":
                    publisherState.Pause();
                    await bot.AnswerCallbackQuery(cb.Id, text: "⏸ Приостановлено", cancellationToken: ct);
                    if (canEditAsText) await EditAdminMenuAsync(chatId, messageId!.Value, ct);
                    logger.LogInformation("Публикация приостановлена через меню");
                    return;

                case "resume":
                    publisherState.Resume();
                    await bot.AnswerCallbackQuery(cb.Id, text: "▶️ Возобновлено", cancellationToken: ct);
                    if (canEditAsText) await EditAdminMenuAsync(chatId, messageId!.Value, ct);
                    logger.LogInformation("Публикация возобновлена через меню");
                    return;
            }

            if (data.StartsWith("post:") && Guid.TryParse(data[5..], out var postId))
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                await SendPostCardAsync(chatId, postId, ct);
                return;
            }

            if (data.StartsWith("del:") && Guid.TryParse(data[4..], out var delId))
            {
                await HandleDeleteAsync(cb, chatId, messageId, delId, ct);
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Ошибка при обработке callback {Data}", data);
            await bot.AnswerCallbackQuery(cb.Id, text: "Произошла ошибка", cancellationToken: ct);
        }
    }

    // ── Удаление поста из очереди ─────────────────────────────────────────────

    private async Task HandleDeleteAsync(
        WebhookCallbackQuery cb,
        long chatId, int? messageId, Guid delId,
        CancellationToken ct)
    {
        var post = await db.Posts.FindAsync([delId], ct);

        if (post is { Status: PostStatus.Queued })
        {
            // Мягкое удаление: статус → Failed, из публикации исключается
            post.Status = PostStatus.Failed;
            await db.SaveChangesAsync(ct);
            await bot.AnswerCallbackQuery(cb.Id, text: "🗑 Удалено", cancellationToken: ct);
            logger.LogInformation("Пост {Id} удалён из очереди владельцем", delId);
        }
        else
        {
            await bot.AnswerCallbackQuery(cb.Id, text: "Пост уже удалён", cancellationToken: ct);
        }

        // Убираем карточку поста и показываем обновлённую очередь
        if (messageId.HasValue)
        {
            try { await bot.DeleteMessage(chatId, messageId.Value, cancellationToken: ct); }
            catch { /* сообщение уже удалено или нет прав — не критично */ }
        }

        await SendQueueListAsync(chatId, ct);
    }

    // ── Статистика (/stats) ───────────────────────────────────────────────────

    private async Task SendStatsAsync(long chatId, CancellationToken ct)
    {
        var (text, _) = await BuildAdminMenuContentAsync(ct);
        await bot.SendMessage(chatId, text, cancellationToken: ct);
    }

    // ── Главное меню /admin ───────────────────────────────────────────────────

    private async Task SendAdminMenuAsync(long chatId, CancellationToken ct)
    {
        var (text, kb) = await BuildAdminMenuAsync(ct);
        await bot.SendMessage(chatId, text, replyMarkup: kb, cancellationToken: ct);
    }

    private async Task EditAdminMenuAsync(long chatId, int messageId, CancellationToken ct)
    {
        var (text, kb) = await BuildAdminMenuAsync(ct);
        await bot.EditMessageText(chatId, messageId, text, replyMarkup: kb, cancellationToken: ct);
    }

    private async Task<(string text, InlineKeyboardMarkup keyboard)> BuildAdminMenuAsync(CancellationToken ct)
    {
        var (body, count) = await BuildAdminMenuContentAsync(ct);

        var pauseBtn = publisherState.IsPaused
            ? InlineKeyboardButton.WithCallbackData("▶️ Возобновить", "resume")
            : InlineKeyboardButton.WithCallbackData("⏸ Пауза",        "pause");

        var kb = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData($"📋 Очередь ({count})", "queue") },
            new[] { pauseBtn },
            new[] { InlineKeyboardButton.WithCallbackData("🔄 Обновить", "admin") },
        });

        return (body, kb);
    }

    /// <summary>
    /// Текст главного меню + количество постов в очереди.
    /// Переиспользуется и в /admin (с кнопками), и в /stats (без кнопок).
    /// </summary>
    private async Task<(string text, int count)> BuildAdminMenuContentAsync(CancellationToken ct)
    {
        var slots  = await db.Posts
            .Where(p => p.Status == PostStatus.Queued)
            .OrderBy(p => p.ScheduledAt)
            .Select(p => p.ScheduledAt)
            .ToListAsync(ct);

        var sched  = await schedule.GetScheduleAsync(ct);
        var tz     = TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone);
        var count  = slots.Count;
        var status = publisherState.IsPaused ? "⏸ Приостановлена" : "✅ Активна";

        string body;
        if (count == 0)
        {
            body = $"📊 Управление очередью\n\nОчередь пуста — постов нет.\n\nПубликация: {status}";
        }
        else
        {
            var next = TimeZoneInfo.ConvertTimeFromUtc(slots.First(), tz);
            var last = TimeZoneInfo.ConvertTimeFromUtc(slots.Last(),  tz);
            body =
                $"📊 Управление очередью\n\n" +
                $"Постов в очереди: {count}\n" +
                $"Следующий: {next:dd.MM HH:mm}\n" +
                $"Последний: {last:dd.MM HH:mm}\n\n" +
                $"Публикация: {status}";
        }

        return (body, count);
    }

    // ── Список очереди ────────────────────────────────────────────────────────

    private async Task SendQueueListAsync(long chatId, CancellationToken ct)
    {
        var (text, kb) = await BuildQueueListAsync(ct);
        await bot.SendMessage(chatId, text, replyMarkup: kb, cancellationToken: ct);
    }

    private async Task EditQueueListAsync(long chatId, int messageId, CancellationToken ct)
    {
        var (text, kb) = await BuildQueueListAsync(ct);
        await bot.EditMessageText(chatId, messageId, text, replyMarkup: kb, cancellationToken: ct);
    }

    private async Task<(string text, InlineKeyboardMarkup keyboard)> BuildQueueListAsync(CancellationToken ct)
    {
        var posts = await db.Posts
            .Where(p => p.Status == PostStatus.Queued)
            .OrderBy(p => p.ScheduledAt)
            .Take(10)
            .Select(p => new { p.Id, p.ScheduledAt, p.MediaType })
            .ToListAsync(ct);

        var sched = await schedule.GetScheduleAsync(ct);
        var tz    = TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone);

        if (posts.Count == 0)
        {
            var kb0 = new InlineKeyboardMarkup([[
                InlineKeyboardButton.WithCallbackData("← Назад", "admin")
            ]]);
            return ("📋 Очередь пуста.", kb0);
        }

        // Каждый пост — кнопка с локальным временем и иконкой типа медиа
        var rows = posts
            .Select(p =>
            {
                var localTime = TimeZoneInfo.ConvertTimeFromUtc(p.ScheduledAt, tz).ToString("dd.MM HH:mm");
                var icon      = MediaIcon(p.MediaType);
                return new[]
                {
                    InlineKeyboardButton.WithCallbackData($"{icon} {localTime}", $"post:{p.Id}")
                };
            })
            .Append([InlineKeyboardButton.WithCallbackData("← Назад", "admin")])
            .ToArray();

        var kb = new InlineKeyboardMarkup(rows);
        return ($"📋 Ближайшие {posts.Count} постов в очереди:", kb);
    }

    // ── Карточка конкретного поста ────────────────────────────────────────────

    private async Task SendPostCardAsync(long chatId, Guid postId, CancellationToken ct)
    {
        var post = await db.Posts.FindAsync([postId], ct);

        if (post is null || post.Status != PostStatus.Queued)
        {
            await bot.SendMessage(chatId, "Пост не найден или уже опубликован.", cancellationToken: ct);
            return;
        }

        var sched     = await schedule.GetScheduleAsync(ct);
        var tz        = TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone);
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(post.ScheduledAt, tz);
        var shortId   = post.Id.ToString()[..8];

        var kb = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("🗑 Удалить",    $"del:{post.Id}") },
            new[] { InlineKeyboardButton.WithCallbackData("← К очереди",  "queue") },
            new[] { InlineKeyboardButton.WithCallbackData("🏠 В меню",     "admin") },
        });

        // Для фото/видео/анимации — подпись поддерживается; для стикеров и кружков — нет.
        switch (post.MediaType)
        {
            case MediaType.Photo:
            case MediaType.Video:
            case MediaType.Animation:
            {
                var captionParts = new List<string>
                {
                    $"🕒 {localTime:dd.MM.yyyy HH:mm} ({sched.TimeZone})"
                };
                if (!string.IsNullOrWhiteSpace(post.Caption))
                    captionParts.Add($"💬 {post.Caption}");
                captionParts.Add($"🆔 {shortId}…");
                var caption = string.Join("\n", captionParts);

                if (post.MediaType == MediaType.Photo)
                    await bot.SendPhoto(chatId, new InputFileId(post.FileId),
                        caption: caption, replyMarkup: kb, cancellationToken: ct);
                else if (post.MediaType == MediaType.Video)
                    await bot.SendVideo(chatId, new InputFileId(post.FileId),
                        caption: caption, replyMarkup: kb, cancellationToken: ct);
                else
                    await bot.SendAnimation(chatId, new InputFileId(post.FileId),
                        caption: caption, replyMarkup: kb, cancellationToken: ct);
                break;
            }

            case MediaType.Sticker:
                // Стикеры не поддерживают caption — отправляем только с кнопками
                await bot.SendSticker(chatId, new InputFileId(post.FileId),
                    replyMarkup: kb, cancellationToken: ct);
                break;

            case MediaType.VideoNote:
                // Кружки не поддерживают caption — отправляем только с кнопками
                await bot.SendVideoNote(chatId, new InputFileId(post.FileId),
                    replyMarkup: kb, cancellationToken: ct);
                break;
        }
    }

    // ── Вспомогательные методы ────────────────────────────────────────────────

    /// <summary>
    /// Извлекает команду из текста (например "/admin@mybot" → "/admin").
    /// Возвращает null, если сообщение не является командой.
    /// </summary>
    private static string? ExtractCommand(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.StartsWith('/')) return null;
        return text.Trim().Split('@')[0].ToLowerInvariant();
    }

    /// <summary>
    /// Определяет тип медиа в сообщении и возвращает (fileId, тип).
    /// Возвращает null, если сообщение не содержит поддерживаемого медиа (чисто текстовое).
    /// </summary>
    private static (string fileId, MediaType type)? ExtractMedia(WebhookMessage msg)
    {
        // Фото: Telegram присылает несколько размеров — берём наибольший
        if (msg.Photo is { Length: > 0 } photos)
            return (photos.MaxBy(p => p.FileSize)!.FileId, MediaType.Photo);

        // Animation проверяем до Video: GIF-анимации Telegram присылает и как animation, и как document
        if (msg.Animation  is { } anim)   return (anim.FileId,    MediaType.Animation);
        if (msg.Video      is { } video)  return (video.FileId,   MediaType.Video);
        if (msg.Sticker    is { } stkr)   return (stkr.FileId,    MediaType.Sticker);
        if (msg.VideoNote  is { } vn)     return (vn.FileId,      MediaType.VideoNote);

        // Текст без медиа — игнорируем
        return null;
    }

    /// <summary>
    /// Тихо удаляет сообщение с карточкой поста (медиа).
    /// Ошибки игнорируются — сообщение могло уже быть удалено.
    /// </summary>
    private async Task DeleteSourceMessageAsync(long chatId, int? messageId, CancellationToken ct)
    {
        if (!messageId.HasValue) return;
        try { await bot.DeleteMessage(chatId, messageId.Value, cancellationToken: ct); }
        catch { /* уже удалено или нет прав */ }
    }

    /// <summary>
    /// Определяет, является ли сообщение медиа-сообщением.
    /// EditMessageText не работает для таких сообщений.
    /// </summary>
    private static bool IsMediaMessage(WebhookMessage? msg) =>
        msg is not null && (
            msg.Photo?.Length > 0 ||
            msg.Video      != null ||
            msg.Animation  != null ||
            msg.Sticker    != null ||
            msg.VideoNote  != null);

    /// <summary>Иконка типа медиа для отображения в списке очереди.</summary>
    private static string MediaIcon(MediaType type) => type switch
    {
        MediaType.Video     => "🎬",
        MediaType.Animation => "🎞",
        MediaType.Sticker   => "🎭",
        MediaType.VideoNote => "⭕",
        _                   => "🖼",
    };

    // ── Статичные тексты ──────────────────────────────────────────────────────

    private static class Texts
    {
        public const string Start =
            "Привет! Я бот для отложенного постинга.\n\n" +
            "Скинь мне фото, видео, GIF или стикер — поставлю в очередь и опубликую в канал по расписанию.\n\n" +
            "Управление: /admin";

        public const string Help =
            "Как пользоваться:\n\n" +
            "Отправь медиа (фото, видео, GIF, стикер, кружок) — пост встанет на ближайший свободный слот.\n" +
            "Подпись к фото/видео сохраняется.\n" +
            "Чисто текстовые сообщения игнорируются.\n\n" +
            "Команды:\n" +
            "/admin — главное меню управления\n" +
            "/queue — список ближайших постов\n" +
            "/stats — статистика очереди\n" +
            "/pause — приостановить публикацию\n" +
            "/resume — возобновить публикацию\n" +
            "/help — эта справка";
    }
}
