using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.ReplyMarkups;

namespace Autoshitposter.Services;

/// <summary>
/// Handles all incoming Telegram updates: messages, callback buttons, my_chat_member events.
/// Scoped — one instance per request.
/// </summary>
public class BotUpdateHandler(
    AppDbContext              db,
    ScheduleService           schedule,
    QueueBalancer             balancer,
    ITelegramBotClient        bot,
    PublisherState            publisherState,
    QueueBatchNotifier        batchNotifier,
    UserSessionService        sessions,
    ILogger<BotUpdateHandler> logger)
{
    // Serialize slot assignment + DB save for concurrent batch uploads
    private static readonly SemaphoreSlim PhotoLock = new(1, 1);

    private const int QueuePageSize = 10;

    // ── Entry point ───────────────────────────────────────────────────────────

    public async Task HandleAsync(WebhookUpdate update, CancellationToken ct)
    {
        if (update.Message is { } msg)
        {
            await TouchUserAsync(msg.From, ct);
            await HandleMessageAsync(msg, ct);
            return;
        }

        if (update.CallbackQuery is { } cb)
        {
            await TouchUserAsync(cb.From, ct);
            await HandleCallbackAsync(cb, ct);
            return;
        }

        if (update.MyChatMember is { } mcm)
        {
            await HandleMyChatMemberAsync(mcm, ct);
        }
    }

    // ── User registration / last-seen ─────────────────────────────────────────

    private async Task TouchUserAsync(WebhookUser? from, CancellationToken ct)
    {
        if (from is null) return;

        var user = await db.BotUsers.FindAsync([from.Id], ct);
        if (user is null)
        {
            db.BotUsers.Add(new BotUser
            {
                Id        = from.Id,
                Username  = from.Username,
                FirstName = from.FirstName,
            });
        }
        else
        {
            user.LastSeenAt = DateTime.UtcNow;
            user.Username   = from.Username;
            user.FirstName  = from.FirstName;
        }

        await db.SaveChangesAsync(ct);
    }

    // ── my_chat_member: bot added/removed as admin ─────────────────────────────

    private async Task HandleMyChatMemberAsync(WebhookChatMemberUpdated mcm, CancellationToken ct)
    {
        var chat = mcm.Chat;
        if (chat.Id >= 0) return; // not a channel/group

        var status = mcm.NewChatMember.Status;
        var userId = mcm.From.Id;

        if (status == "administrator")
        {
            // Bot was made admin — auto-register channel
            var existing = await db.ManagedChannels
                .FirstOrDefaultAsync(c => c.TelegramChannelId == chat.Id.ToString(), ct);

            if (existing is null)
            {
                // Ensure user exists
                if (!await db.BotUsers.AnyAsync(u => u.Id == userId, ct))
                {
                    db.BotUsers.Add(new BotUser
                    {
                        Id        = userId,
                        Username  = mcm.From.Username,
                        FirstName = mcm.From.FirstName,
                    });
                    await db.SaveChangesAsync(ct);
                }

                var channel = new ManagedChannel
                {
                    TelegramChannelId = chat.Id.ToString(),
                    Title             = chat.Title,
                    OwnerUserId       = userId,
                    IsActive          = true,
                };
                db.ManagedChannels.Add(channel);
                await db.SaveChangesAsync(ct);

                // Create default schedule
                db.ChannelSchedules.Add(new ChannelSchedule
                {
                    ManagedChannelId = channel.Id,
                    TimeZone         = "UTC",
                    WindowStart      = new TimeOnly(9, 0),
                    WindowEnd        = new TimeOnly(22, 0),
                    IntervalMode     = IntervalMode.Hours,
                    IntervalValue    = 4,
                    HourMinuteMode   = HourMinuteMode.Fixed,
                    FixedMinute      = 0,
                    IsEnabled        = true,
                });
                await db.SaveChangesAsync(ct);

                // Notify the user
                var session = sessions.GetOrCreate(userId);
                session.SelectedChannelId = channel.Id;

                var chatTitle = chat.Title ?? chat.Username ?? chat.Id.ToString();
                await TrySendAsync(userId,
                    $"✅ Канал *{chatTitle}* подключён!\n\n" +
                    $"Теперь пересылайте медиа боту — посты будут публиковаться по расписанию.\n\n" +
                    $"Используйте /admin для управления очередью.",
                    parseMode: Telegram.Bot.Types.Enums.ParseMode.Markdown,
                    ct: ct);

                logger.LogInformation("Канал {ChannelId} добавлен пользователем {UserId}", chat.Id, userId);
            }
        }
        else if (status is "kicked" or "left" or "restricted")
        {
            // Bot removed or kicked — mark channel inactive
            var channel = await db.ManagedChannels
                .FirstOrDefaultAsync(c => c.TelegramChannelId == chat.Id.ToString(), ct);

            if (channel != null)
            {
                channel.IsActive = false;
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Канал {ChannelId} деактивирован (бот удалён)", chat.Id);
            }
        }
    }

    // ── Message routing ───────────────────────────────────────────────────────

    private async Task HandleMessageAsync(WebhookMessage message, CancellationToken ct)
    {
        var userId  = message.From?.Id;
        var chatId  = message.Chat.Id;

        if (userId is null) return;

        var session = sessions.GetOrCreate(userId.Value);

        // Handle pending multi-step actions first
        if (session.Pending is { } pending && message.Text is { } inputText)
        {
            await HandlePendingActionAsync(session, pending, inputText.Trim(), chatId, ct);
            return;
        }

        var cmd = ExtractCommand(message.Text);
        if (cmd != null)
        {
            await HandleCommandAsync(cmd, userId.Value, chatId, session, ct);
            return;
        }

        // Media: queue it
        var media = ExtractMedia(message);
        if (media is null) return;

        var channelId = await ResolveSelectedChannelAsync(userId.Value, session, chatId, ct);
        if (channelId is null) return;

        var (fileId, mediaType) = media.Value;

        // Extract source channel for reposts tracking
        string? sourceChannelId    = null;
        string? sourceChannelTitle = null;
        if (message.ForwardOrigin?.Type == "channel" && message.ForwardOrigin.Chat != null)
        {
            sourceChannelId    = message.ForwardOrigin.Chat.Id.ToString();
            sourceChannelTitle = message.ForwardOrigin.Chat.Title
                                 ?? message.ForwardOrigin.Chat.Username;
        }
        else if (message.ForwardFromChat != null)
        {
            sourceChannelId    = message.ForwardFromChat.Id.ToString();
            sourceChannelTitle = message.ForwardFromChat.Title ?? message.ForwardFromChat.Username;
        }

        await QueueMediaAsync(chatId, channelId.Value, fileId, mediaType,
            message.Caption, sourceChannelId, sourceChannelTitle, ct);
    }

    // ── Pending multi-step action handler ─────────────────────────────────────

    private async Task HandlePendingActionAsync(
        UserSession session, PendingAction pending,
        string input, long chatId, CancellationToken ct)
    {
        session.Pending = null;

        switch (pending.Type)
        {
            case PendingActionType.EditFooter:
            {
                var channelId = session.SelectedChannelId;
                if (channelId is null) return;

                var channel = await db.ManagedChannels.FindAsync([channelId.Value], ct);
                if (channel is null) return;

                var newFooter = input == "-" ? null : input;
                channel.Footer = newFooter;
                await db.SaveChangesAsync(ct);

                var preview = string.IsNullOrEmpty(newFooter) ? "_(без футера)_" : $"`{newFooter}`";
                await TrySendAsync(chatId,
                    $"✅ Футер обновлён: {preview}",
                    parseMode: Telegram.Bot.Types.Enums.ParseMode.Markdown, ct: ct);
                await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
                return;
            }

            case PendingActionType.EditCaption:
            {
                if (pending.PostId is null) return;

                var post = await db.Posts.FindAsync([pending.PostId.Value], ct);
                if (post is null || post.Status != PostStatus.Queued)
                {
                    await TrySendAsync(chatId, "Пост не найден или уже опубликован.", ct: ct);
                    return;
                }

                post.Caption = input == "-" ? null : input;
                await db.SaveChangesAsync(ct);

                await TrySendAsync(chatId, "✅ Подпись обновлена.", ct: ct);
                await SendPostCardAsync(chatId, post.Id, ct);
                return;
            }

            case PendingActionType.ConnectChannel:
            {
                // User typed a channel username/ID manually
                var channelInput = input.StartsWith('@') ? input : "@" + input;
                await TrySendAsync(chatId,
                    $"ℹ️ Добавьте бота администратором в канал {channelInput} — " +
                    "он подключится автоматически.", ct: ct);
                return;
            }
        }
    }

    // ── Command dispatcher ────────────────────────────────────────────────────

    private async Task HandleCommandAsync(
        string cmd, long userId, long chatId, UserSession session, CancellationToken ct)
    {
        switch (cmd)
        {
            case "/start":
                await HandleStartAsync(userId, chatId, session, ct);
                return;

            case "/help":
                await TrySendAsync(chatId, Texts.Help, ct: ct);
                return;

            case "/admin" or "/menu":
                await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
                return;

            case "/channels":
                await SendChannelListAsync(userId, chatId, ct);
                return;

            case "/connect":
                session.Pending = new PendingAction { Type = PendingActionType.ConnectChannel };
                await TrySendAsync(chatId,
                    "Добавьте бота администратором в ваш канал.\n\n" +
                    "После добавления канал подключится автоматически. " +
                    "Также можно написать @username канала:", ct: ct);
                return;

            case "/queue":
                await SendQueuePageAsync(chatId, session.SelectedChannelId, 0, ct);
                return;

            case "/stats":
                await SendStatsAsync(chatId, session.SelectedChannelId, ct);
                return;

            case "/pause":
                if (session.SelectedChannelId.HasValue)
                    publisherState.PauseChannel(session.SelectedChannelId.Value);
                await TrySendAsync(chatId, "⏸ Публикация приостановлена.", ct: ct);
                return;

            case "/resume":
                if (session.SelectedChannelId.HasValue)
                    publisherState.ResumeChannel(session.SelectedChannelId.Value);
                await TrySendAsync(chatId, "▶️ Публикация возобновлена.", ct: ct);
                return;
        }
    }

    private async Task HandleStartAsync(
        long userId, long chatId, UserSession session, CancellationToken ct)
    {
        var channels = await db.ManagedChannels
            .Where(c => c.OwnerUserId == userId && c.IsActive)
            .ToListAsync(ct);

        if (channels.Count == 0)
        {
            await TrySendAsync(chatId, Texts.StartNoChannels, ct: ct);
            return;
        }

        if (channels.Count == 1 && session.SelectedChannelId is null)
            session.SelectedChannelId = channels[0].Id;

        await TrySendAsync(chatId, Texts.Start, ct: ct);
        await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
    }

    // ── Media queuing ─────────────────────────────────────────────────────────

    private async Task QueueMediaAsync(
        long chatId, int channelId,
        string fileId, MediaType mediaType, string? caption,
        string? sourceChannelId, string? sourceChannelTitle,
        CancellationToken ct)
    {
        await PhotoLock.WaitAsync(ct);
        try
        {
            var scheduledAt = await schedule.NextSlotAsync(channelId, ct);

            var post = new Post
            {
                FileId             = fileId,
                MediaType          = mediaType,
                Caption            = caption,
                ScheduledAt        = scheduledAt,
                ManagedChannelId   = channelId,
                SourceChannelId    = sourceChannelId,
                SourceChannelTitle = sourceChannelTitle,
            };

            db.Posts.Add(post);
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Пост {Id} ({Type}) поставлен в очередь на {At:u}",
                post.Id, mediaType, scheduledAt);

            batchNotifier.Schedule(chatId, channelId);
        }
        finally
        {
            PhotoLock.Release();
        }
    }

    // ── Callback dispatcher ───────────────────────────────────────────────────

    private async Task HandleCallbackAsync(WebhookCallbackQuery cb, CancellationToken ct)
    {
        var data      = cb.Data ?? "";
        var chatId    = cb.Message?.Chat.Id ?? cb.From.Id;
        var messageId = cb.Message?.MessageId;
        var userId    = cb.From.Id;
        var session   = sessions.GetOrCreate(userId);

        bool canEditText = messageId.HasValue && !IsMediaMessage(cb.Message);

        try
        {
            // ── Admin menu ──
            if (data == "admin")
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                if (canEditText) await EditAdminMenuAsync(chatId, messageId!.Value, session.SelectedChannelId, ct);
                else { await DeleteMsgAsync(chatId, messageId, ct); await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct); }
                return;
            }

            // ── Queue pages ──
            if (data == "queue" || data.StartsWith("queue:page:"))
            {
                var page = data == "queue" ? 0 : int.Parse(data["queue:page:".Length..]);
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                if (canEditText) await EditQueuePageAsync(chatId, messageId!.Value, session.SelectedChannelId, page, ct);
                else { await DeleteMsgAsync(chatId, messageId, ct); await SendQueuePageAsync(chatId, session.SelectedChannelId, page, ct); }
                return;
            }

            // ── Pause / Resume ──
            if (data == "pause")
            {
                if (session.SelectedChannelId.HasValue)
                    publisherState.PauseChannel(session.SelectedChannelId.Value);
                await bot.AnswerCallbackQuery(cb.Id, text: "⏸ Приостановлено", cancellationToken: ct);
                if (canEditText) await EditAdminMenuAsync(chatId, messageId!.Value, session.SelectedChannelId, ct);
                return;
            }

            if (data == "resume")
            {
                if (session.SelectedChannelId.HasValue)
                    publisherState.ResumeChannel(session.SelectedChannelId.Value);
                await bot.AnswerCallbackQuery(cb.Id, text: "▶️ Возобновлено", cancellationToken: ct);
                if (canEditText) await EditAdminMenuAsync(chatId, messageId!.Value, session.SelectedChannelId, ct);
                return;
            }

            // ── Stats ──
            if (data == "stats")
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                if (canEditText) await EditStatsAsync(chatId, messageId!.Value, session.SelectedChannelId, ct);
                else { await DeleteMsgAsync(chatId, messageId, ct); await SendStatsAsync(chatId, session.SelectedChannelId, ct); }
                return;
            }

            // ── Source stats ──
            if (data == "source_stats")
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                await DeleteMsgAsync(chatId, messageId, ct);
                await SendSourceStatsAsync(chatId, session.SelectedChannelId, ct);
                return;
            }

            // ── Channel list / select ──
            if (data == "channels")
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                await DeleteMsgAsync(chatId, messageId, ct);
                await SendChannelListAsync(userId, chatId, ct);
                return;
            }

            if (data.StartsWith("channel_select:") && int.TryParse(data["channel_select:".Length..], out var selId))
            {
                var ch = await db.ManagedChannels
                    .FirstOrDefaultAsync(c => c.Id == selId && c.OwnerUserId == userId, ct);
                if (ch != null)
                {
                    session.SelectedChannelId = selId;
                    await bot.AnswerCallbackQuery(cb.Id, text: $"✅ {ch.Title ?? ch.TelegramChannelId}", cancellationToken: ct);
                    await DeleteMsgAsync(chatId, messageId, ct);
                    await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
                }
                else
                {
                    await bot.AnswerCallbackQuery(cb.Id, text: "Канал не найден", cancellationToken: ct);
                }
                return;
            }

            // ── Queue balancing ──
            if (data == "queue_stretch")
            {
                await bot.AnswerCallbackQuery(cb.Id, text: "⏳ Растягиваю…", cancellationToken: ct);
                if (session.SelectedChannelId.HasValue)
                {
                    var count = await balancer.StretchAsync(session.SelectedChannelId.Value, ct);
                    await DeleteMsgAsync(chatId, messageId, ct);
                    await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
                    await TrySendAsync(chatId, $"↔️ Растянул {count} постов — интервал увеличен вдвое.", ct: ct);
                }
                return;
            }

            if (data == "queue_compress")
            {
                await bot.AnswerCallbackQuery(cb.Id, text: "⏳ Сжимаю…", cancellationToken: ct);
                if (session.SelectedChannelId.HasValue)
                {
                    var count = await balancer.CompressAsync(session.SelectedChannelId.Value, ct);
                    await DeleteMsgAsync(chatId, messageId, ct);
                    await SendAdminMenuAsync(chatId, session.SelectedChannelId, ct);
                    await TrySendAsync(chatId, $"↔️ Сжал {count} постов — интервал уменьшен вдвое.", ct: ct);
                }
                return;
            }

            // ── Footer edit ──
            if (data == "footer_edit")
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                var channelId = session.SelectedChannelId;
                if (channelId.HasValue)
                {
                    var ch = await db.ManagedChannels.FindAsync([channelId.Value], ct);
                    var current = string.IsNullOrEmpty(ch?.Footer) ? "_(нет)_" : $"`{ch.Footer}`";
                    session.Pending = new PendingAction { Type = PendingActionType.EditFooter };
                    await TrySendAsync(chatId,
                        $"Текущий футер: {current}\n\nОтправьте новый текст футера. " +
                        "Напишите `-` чтобы убрать футер.",
                        parseMode: Telegram.Bot.Types.Enums.ParseMode.Markdown, ct: ct);
                }
                return;
            }

            // ── Post card ──
            if (data.StartsWith("post_view:") && Guid.TryParse(data["post_view:".Length..], out var viewId))
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                await SendPostCardAsync(chatId, viewId, ct);
                return;
            }

            // ── Delete post ──
            if (data.StartsWith("post_del:") && Guid.TryParse(data["post_del:".Length..], out var delId))
            {
                await HandleDeletePostAsync(cb, chatId, messageId, delId, session, ct);
                return;
            }

            // ── Send now ──
            if (data.StartsWith("post_send_now:") && Guid.TryParse(data["post_send_now:".Length..], out var sendNowId))
            {
                await HandleSendNowAsync(cb, chatId, messageId, sendNowId, session, ct);
                return;
            }

            // ── Toggle footer ──
            if (data.StartsWith("post_toggle_footer:") && Guid.TryParse(data["post_toggle_footer:".Length..], out var tfId))
            {
                await HandleToggleFooterAsync(cb, chatId, messageId, tfId, ct);
                return;
            }

            // ── Edit caption ──
            if (data.StartsWith("post_edit_caption:") && Guid.TryParse(data["post_edit_caption:".Length..], out var ecId))
            {
                await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
                var post = await db.Posts.FindAsync([ecId], ct);
                if (post is { Status: PostStatus.Queued })
                {
                    session.Pending = new PendingAction
                    {
                        Type   = PendingActionType.EditCaption,
                        PostId = ecId,
                    };
                    var current = string.IsNullOrEmpty(post.Caption) ? "_(нет)_" : $"`{post.Caption}`";
                    await TrySendAsync(chatId,
                        $"Текущая подпись: {current}\n\nОтправьте новую подпись. Напишите `-` чтобы убрать.",
                        parseMode: Telegram.Bot.Types.Enums.ParseMode.Markdown, ct: ct);
                }
                return;
            }

            await bot.AnswerCallbackQuery(cb.Id, cancellationToken: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Ошибка при обработке callback {Data}", data);
            await bot.AnswerCallbackQuery(cb.Id, text: "Произошла ошибка", cancellationToken: ct);
        }
    }

    // ── Post actions ──────────────────────────────────────────────────────────

    private async Task HandleDeletePostAsync(
        WebhookCallbackQuery cb, long chatId, int? messageId, Guid postId,
        UserSession session, CancellationToken ct)
    {
        var post = await db.Posts.FindAsync([postId], ct);
        if (post is { Status: PostStatus.Queued })
        {
            post.Status = PostStatus.Failed;
            await db.SaveChangesAsync(ct);
            await bot.AnswerCallbackQuery(cb.Id, text: "🗑 Удалено", cancellationToken: ct);
            logger.LogInformation("Пост {Id} удалён", postId);
        }
        else
        {
            await bot.AnswerCallbackQuery(cb.Id, text: "Пост уже удалён", cancellationToken: ct);
        }

        await DeleteMsgAsync(chatId, messageId, ct);
        await SendQueuePageAsync(chatId, session.SelectedChannelId, 0, ct);
    }

    private async Task HandleSendNowAsync(
        WebhookCallbackQuery cb, long chatId, int? messageId, Guid postId,
        UserSession session, CancellationToken ct)
    {
        var post = await db.Posts
            .Include(p => p.Channel)
            .FirstOrDefaultAsync(p => p.Id == postId, ct);

        if (post is null || post.Status != PostStatus.Queued)
        {
            await bot.AnswerCallbackQuery(cb.Id, text: "Пост не найден", cancellationToken: ct);
            return;
        }

        if (post.Channel is null)
        {
            await bot.AnswerCallbackQuery(cb.Id, text: "Нет привязанного канала", cancellationToken: ct);
            return;
        }

        // Publish immediately
        try
        {
            await PublishPostNowAsync(post, ct);
            post.Status      = PostStatus.Published;
            post.PublishedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ошибка немедленной публикации поста {Id}", postId);
            await bot.AnswerCallbackQuery(cb.Id, text: "Ошибка публикации", cancellationToken: ct);
            return;
        }

        // Shift: remove the gap by compressing subsequent posts forward
        var subsequent = await db.Posts
            .Where(p => p.ManagedChannelId == post.ManagedChannelId
                        && p.Status == PostStatus.Queued
                        && p.ScheduledAt > post.ScheduledAt)
            .OrderBy(p => p.ScheduledAt)
            .ToListAsync(ct);

        if (subsequent.Count > 0 && post.ManagedChannelId.HasValue)
        {
            var sched = await schedule.GetScheduleAsync(post.ManagedChannelId.Value, ct);
            if (sched != null)
            {
                var tz       = TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone);
                var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);
                var newSlots = GenerateSlots(sched, nowLocal, subsequent.Count, tz);

                for (int i = 0; i < Math.Min(subsequent.Count, newSlots.Count); i++)
                    subsequent[i].ScheduledAt = newSlots[i];
            }
        }

        await db.SaveChangesAsync(ct);
        await bot.AnswerCallbackQuery(cb.Id, text: "✅ Опубликовано", cancellationToken: ct);
        logger.LogInformation("Пост {Id} опубликован немедленно", postId);

        await DeleteMsgAsync(chatId, messageId, ct);
        await SendQueuePageAsync(chatId, session.SelectedChannelId, 0, ct);
    }

    private async Task HandleToggleFooterAsync(
        WebhookCallbackQuery cb, long chatId, int? messageId, Guid postId,
        CancellationToken ct)
    {
        var post = await db.Posts.FindAsync([postId], ct);
        if (post is { Status: PostStatus.Queued })
        {
            post.SkipFooter = !post.SkipFooter;
            await db.SaveChangesAsync(ct);
            await bot.AnswerCallbackQuery(cb.Id,
                text: post.SkipFooter ? "Футер убран" : "Футер добавлен",
                cancellationToken: ct);

            await DeleteMsgAsync(chatId, messageId, ct);
            await SendPostCardAsync(chatId, postId, ct);
        }
        else
        {
            await bot.AnswerCallbackQuery(cb.Id, text: "Пост не найден", cancellationToken: ct);
        }
    }

    // ── Admin menu ────────────────────────────────────────────────────────────

    private async Task SendAdminMenuAsync(long chatId, int? channelId, CancellationToken ct)
    {
        var (text, kb) = await BuildAdminMenuAsync(channelId, ct);
        await TrySendAsync(chatId, text, replyMarkup: kb, ct: ct);
    }

    private async Task EditAdminMenuAsync(long chatId, int messageId, int? channelId, CancellationToken ct)
    {
        var (text, kb) = await BuildAdminMenuAsync(channelId, ct);
        try { await bot.EditMessageText(chatId, messageId, text, replyMarkup: kb, cancellationToken: ct); }
        catch { /* message may be unchanged */ }
    }

    private async Task<(string text, InlineKeyboardMarkup keyboard)> BuildAdminMenuAsync(
        int? channelId, CancellationToken ct)
    {
        if (channelId is null)
            return ("⚠️ Нет выбранного канала. Используйте /channels", NoChannelKeyboard());

        var channel = await db.ManagedChannels
            .Include(c => c.Schedule)
            .FirstOrDefaultAsync(c => c.Id == channelId.Value, ct);

        if (channel is null)
            return ("⚠️ Канал не найден.", NoChannelKeyboard());

        var slots = await db.Posts
            .Where(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued)
            .OrderBy(p => p.ScheduledAt)
            .Select(p => p.ScheduledAt)
            .ToListAsync(ct);

        var tz     = channel.Schedule != null
            ? TimeZoneInfo.FindSystemTimeZoneById(channel.Schedule.TimeZone)
            : TimeZoneInfo.Utc;
        var count  = slots.Count;
        var status = publisherState.IsChannelPaused(channelId.Value) ? "⏸ Приостановлена" : "✅ Активна";
        var label  = channel.Title ?? channel.TelegramChannelId;

        string body;
        if (count == 0)
        {
            body = $"📊 [{label}]\n\nОчередь пуста — постов нет.\n\nПубликация: {status}";
        }
        else
        {
            var next = TimeZoneInfo.ConvertTimeFromUtc(slots.First(), tz);
            var last = TimeZoneInfo.ConvertTimeFromUtc(slots.Last(),  tz);
            var tzName = channel.Schedule?.TimeZone ?? "UTC";

            // Estimate days
            var daysLeft = (slots.Last() - DateTime.UtcNow).TotalDays;
            var daysText = daysLeft >= 1
                ? $" (~{(int)daysLeft}д)"
                : "";

            body =
                $"📊 [{label}]\n\n" +
                $"Постов в очереди: {count}{daysText}\n" +
                $"Следующий: {next:dd.MM HH:mm}\n" +
                $"Последний: {last:dd.MM HH:mm} ({tzName})\n\n" +
                $"Публикация: {status}";
        }

        var isPaused  = publisherState.IsChannelPaused(channelId.Value);
        var pauseBtn  = isPaused
            ? InlineKeyboardButton.WithCallbackData("▶️ Возобновить", "resume")
            : InlineKeyboardButton.WithCallbackData("⏸ Пауза",        "pause");

        var footer    = string.IsNullOrEmpty(channel.Footer) ? "_(нет)_" : $"«{channel.Footer}»";
        var kb = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData($"📋 Очередь ({count})", "queue") },
            new[] { pauseBtn,
                    InlineKeyboardButton.WithCallbackData("🔄 Обновить", "admin") },
            new[] { InlineKeyboardButton.WithCallbackData("↔️ Растянуть", "queue_stretch"),
                    InlineKeyboardButton.WithCallbackData("↔️ Сжать",     "queue_compress") },
            new[] { InlineKeyboardButton.WithCallbackData($"✏️ Футер {footer}", "footer_edit") },
            new[] { InlineKeyboardButton.WithCallbackData("📈 Статистика",        "stats"),
                    InlineKeyboardButton.WithCallbackData("📡 По источникам",     "source_stats") },
            new[] { InlineKeyboardButton.WithCallbackData("🔀 Каналы",            "channels") },
        });

        return (body, kb);
    }

    private static InlineKeyboardMarkup NoChannelKeyboard() =>
        new([[InlineKeyboardButton.WithCallbackData("📡 Мои каналы", "channels")]]);

    // ── Queue list with pagination ─────────────────────────────────────────────

    private async Task SendQueuePageAsync(long chatId, int? channelId, int page, CancellationToken ct)
    {
        var (text, kb) = await BuildQueuePageAsync(channelId, page, ct);
        await TrySendAsync(chatId, text, replyMarkup: kb, ct: ct);
    }

    private async Task EditQueuePageAsync(long chatId, int messageId, int? channelId, int page, CancellationToken ct)
    {
        var (text, kb) = await BuildQueuePageAsync(channelId, page, ct);
        try { await bot.EditMessageText(chatId, messageId, text, replyMarkup: kb, cancellationToken: ct); }
        catch { }
    }

    private async Task<(string text, InlineKeyboardMarkup keyboard)> BuildQueuePageAsync(
        int? channelId, int page, CancellationToken ct)
    {
        var backBtn = InlineKeyboardButton.WithCallbackData("← Назад", "admin");

        if (channelId is null)
            return ("⚠️ Нет выбранного канала.", new([[backBtn]]));

        var totalCount = await db.Posts
            .CountAsync(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued, ct);

        if (totalCount == 0)
        {
            return ("📋 Очередь пуста.", new([[backBtn]]));
        }

        var posts = await db.Posts
            .Where(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued)
            .OrderBy(p => p.ScheduledAt)
            .Skip(page * QueuePageSize)
            .Take(QueuePageSize)
            .Select(p => new { p.Id, p.ScheduledAt, p.MediaType, p.SkipFooter, p.SourceChannelTitle })
            .ToListAsync(ct);

        if (posts.Count == 0)
        {
            page = 0;
            posts = await db.Posts
                .Where(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued)
                .OrderBy(p => p.ScheduledAt)
                .Take(QueuePageSize)
                .Select(p => new { p.Id, p.ScheduledAt, p.MediaType, p.SkipFooter, p.SourceChannelTitle })
                .ToListAsync(ct);
        }

        var sched = await schedule.GetScheduleAsync(channelId.Value, ct);
        var tz    = sched != null
            ? TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone)
            : TimeZoneInfo.Utc;

        var totalPages = (int)Math.Ceiling(totalCount / (double)QueuePageSize);
        var startIdx   = page * QueuePageSize + 1;

        var rows = new List<InlineKeyboardButton[]>();

        // Post rows
        rows.AddRange(posts.Select((p, i) =>
        {
            var localTime  = TimeZoneInfo.ConvertTimeFromUtc(p.ScheduledAt, tz).ToString("dd.MM HH:mm");
            var icon       = MediaIcon(p.MediaType);
            var footerMark = p.SkipFooter ? "🚫" : "";
            var sourceInfo = p.SourceChannelTitle != null ? $" [{p.SourceChannelTitle}]" : "";
            var label      = $"{icon} {localTime}{footerMark}{sourceInfo}";
            return new[] { InlineKeyboardButton.WithCallbackData(label, $"post_view:{p.Id}") };
        }));

        // Pagination row
        var navRow = new List<InlineKeyboardButton>();
        if (page > 0)
            navRow.Add(InlineKeyboardButton.WithCallbackData("◀️", $"queue:page:{page - 1}"));

        navRow.Add(InlineKeyboardButton.WithCallbackData(
            $"{startIdx}–{startIdx + posts.Count - 1} / {totalCount}", "queue"));

        if (page < totalPages - 1)
            navRow.Add(InlineKeyboardButton.WithCallbackData("▶️", $"queue:page:{page + 1}"));

        rows.Add(navRow.ToArray());
        rows.Add([backBtn]);

        var header = totalPages > 1
            ? $"📋 Очередь — стр. {page + 1}/{totalPages} ({totalCount} постов):"
            : $"📋 Очередь ({totalCount} постов):";

        return (header, new InlineKeyboardMarkup(rows));
    }

    // ── Post card ─────────────────────────────────────────────────────────────

    private async Task SendPostCardAsync(long chatId, Guid postId, CancellationToken ct)
    {
        var post = await db.Posts
            .Include(p => p.Channel)
            .FirstOrDefaultAsync(p => p.Id == postId, ct);

        if (post is null || post.Status != PostStatus.Queued)
        {
            await TrySendAsync(chatId, "Пост не найден или уже опубликован.", ct: ct);
            return;
        }

        var sched     = post.ManagedChannelId.HasValue
            ? await schedule.GetScheduleAsync(post.ManagedChannelId.Value, ct)
            : null;
        var tz        = sched != null
            ? TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone)
            : TimeZoneInfo.Utc;
        var localTime = TimeZoneInfo.ConvertTimeFromUtc(post.ScheduledAt, tz);
        var shortId   = post.Id.ToString()[..8];
        var tzName    = sched?.TimeZone ?? "UTC";

        var footerLabel = post.SkipFooter
            ? "✅ Без футера"
            : $"🔁 Убрать футер";

        var sourceText = post.SourceChannelTitle != null
            ? $"\n📡 Источник: {post.SourceChannelTitle}"
            : "";

        var kb = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("🚀 Отправить сейчас", $"post_send_now:{post.Id}") },
            new[] { InlineKeyboardButton.WithCallbackData("✏️ Изменить подпись",  $"post_edit_caption:{post.Id}"),
                    InlineKeyboardButton.WithCallbackData(footerLabel,             $"post_toggle_footer:{post.Id}") },
            new[] { InlineKeyboardButton.WithCallbackData("🗑 Удалить",            $"post_del:{post.Id}") },
            new[] { InlineKeyboardButton.WithCallbackData("← К очереди",          "queue"),
                    InlineKeyboardButton.WithCallbackData("🏠 В меню",             "admin") },
        });

        switch (post.MediaType)
        {
            case MediaType.Photo:
            case MediaType.Video:
            case MediaType.Animation:
            {
                var captionParts = new List<string>
                {
                    $"🕒 {localTime:dd.MM.yyyy HH:mm} ({tzName})"
                };
                if (!string.IsNullOrWhiteSpace(post.Caption))
                    captionParts.Add($"💬 {post.Caption}");
                if (post.SkipFooter)
                    captionParts.Add("🚫 _без футера_");
                captionParts.Add($"🆔 {shortId}…{sourceText}");
                var cap = string.Join("\n", captionParts);

                if (post.MediaType == MediaType.Photo)
                    await bot.SendPhoto(chatId, new InputFileId(post.FileId),
                        caption: cap, replyMarkup: kb, cancellationToken: ct);
                else if (post.MediaType == MediaType.Video)
                    await bot.SendVideo(chatId, new InputFileId(post.FileId),
                        caption: cap, replyMarkup: kb, cancellationToken: ct);
                else
                    await bot.SendAnimation(chatId, new InputFileId(post.FileId),
                        caption: cap, replyMarkup: kb, cancellationToken: ct);
                break;
            }

            case MediaType.Sticker:
                await bot.SendSticker(chatId, new InputFileId(post.FileId),
                    replyMarkup: kb, cancellationToken: ct);
                break;

            case MediaType.VideoNote:
                await bot.SendVideoNote(chatId, new InputFileId(post.FileId),
                    replyMarkup: kb, cancellationToken: ct);
                break;
        }
    }

    // ── Stats ─────────────────────────────────────────────────────────────────

    private async Task SendStatsAsync(long chatId, int? channelId, CancellationToken ct)
    {
        var (text, kb) = await BuildStatsAsync(channelId, ct);
        await TrySendAsync(chatId, text, replyMarkup: kb, ct: ct);
    }

    private async Task EditStatsAsync(long chatId, int messageId, int? channelId, CancellationToken ct)
    {
        var (text, kb) = await BuildStatsAsync(channelId, ct);
        try { await bot.EditMessageText(chatId, messageId, text, replyMarkup: kb, cancellationToken: ct); }
        catch { }
    }

    private async Task<(string text, InlineKeyboardMarkup kb)> BuildStatsAsync(
        int? channelId, CancellationToken ct)
    {
        var backBtn = InlineKeyboardButton.WithCallbackData("← Назад", "admin");

        if (channelId is null)
            return ("⚠️ Нет выбранного канала.", new([[backBtn]]));

        var channel = await db.ManagedChannels
            .Include(c => c.Schedule)
            .FirstOrDefaultAsync(c => c.Id == channelId.Value, ct);

        if (channel is null)
            return ("⚠️ Канал не найден.", new([[backBtn]]));

        var queued    = await db.Posts.CountAsync(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued, ct);
        var published = await db.Posts.CountAsync(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Published, ct);
        var failed    = await db.Posts.CountAsync(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Failed, ct);

        var lastSlotUtc = await db.Posts
            .Where(p => p.ManagedChannelId == channelId.Value && p.Status == PostStatus.Queued)
            .MaxAsync(p => (DateTime?)p.ScheduledAt, ct);

        var tz     = channel.Schedule != null
            ? TimeZoneInfo.FindSystemTimeZoneById(channel.Schedule.TimeZone)
            : TimeZoneInfo.Utc;
        var tzName = channel.Schedule?.TimeZone ?? "UTC";
        var label  = channel.Title ?? channel.TelegramChannelId;

        string queueEnd;
        if (lastSlotUtc.HasValue)
        {
            var lastLocal = TimeZoneInfo.ConvertTimeFromUtc(lastSlotUtc.Value, tz);
            var daysLeft  = (lastSlotUtc.Value - DateTime.UtcNow).TotalDays;
            queueEnd = $"{lastLocal:dd.MM.yyyy HH:mm} ({tzName}) — {daysLeft:F1} дн.";
        }
        else
        {
            queueEnd = "очередь пуста";
        }

        var schedInfo = channel.Schedule != null
            ? $"Расписание: {channel.Schedule.WindowStart:HH\\:mm}–{channel.Schedule.WindowEnd:HH\\:mm}, " +
              $"каждые {channel.Schedule.IntervalValue} {(channel.Schedule.IntervalMode == IntervalMode.Hours ? "ч" : "мин")}"
            : "нет расписания";

        var footerInfo = string.IsNullOrEmpty(channel.Footer) ? "нет" : $"«{channel.Footer}»";

        var text =
            $"📈 Статистика [{label}]\n\n" +
            $"В очереди: {queued}\n" +
            $"Опубликовано: {published}\n" +
            $"Ошибок: {failed}\n\n" +
            $"Конец очереди: {queueEnd}\n\n" +
            $"{schedInfo}\n" +
            $"Футер: {footerInfo}";

        var kb = new InlineKeyboardMarkup(new[]
        {
            new[] { InlineKeyboardButton.WithCallbackData("📡 По источникам", "source_stats") },
            new[] { backBtn },
        });

        return (text, kb);
    }

    // ── Source channel stats ──────────────────────────────────────────────────

    private async Task SendSourceStatsAsync(long chatId, int? channelId, CancellationToken ct)
    {
        var backBtn = InlineKeyboardButton.WithCallbackData("← Назад", "stats");

        if (channelId is null)
        {
            await TrySendAsync(chatId, "⚠️ Нет выбранного канала.",
                replyMarkup: new InlineKeyboardMarkup([[backBtn]]), ct: ct);
            return;
        }

        var sourceCounts = await db.Posts
            .Where(p => p.ManagedChannelId == channelId.Value
                        && p.SourceChannelId != null
                        && (p.Status == PostStatus.Queued || p.Status == PostStatus.Published))
            .GroupBy(p => new { p.SourceChannelId, p.SourceChannelTitle })
            .Select(g => new
            {
                g.Key.SourceChannelId,
                g.Key.SourceChannelTitle,
                Total   = g.Count(),
                Queued  = g.Count(p => p.Status == PostStatus.Queued),
                Pubbed  = g.Count(p => p.Status == PostStatus.Published),
            })
            .OrderByDescending(x => x.Total)
            .Take(20)
            .ToListAsync(ct);

        if (sourceCounts.Count == 0)
        {
            await TrySendAsync(chatId,
                "📡 Нет данных об источниках.\n\nИсточники сохраняются при пересылке постов из каналов.",
                replyMarkup: new InlineKeyboardMarkup([[backBtn]]), ct: ct);
            return;
        }

        var lines = sourceCounts.Select((s, i) =>
        {
            var name = s.SourceChannelTitle ?? s.SourceChannelId ?? "Unknown";
            return $"{i + 1}. {name} — {s.Total} постов (в очереди: {s.Queued}, опубл: {s.Pubbed})";
        });

        await TrySendAsync(chatId,
            $"📡 Статистика по источникам:\n\n{string.Join("\n", lines)}",
            replyMarkup: new InlineKeyboardMarkup([[backBtn]]), ct: ct);
    }

    // ── Channel list ──────────────────────────────────────────────────────────

    private async Task SendChannelListAsync(long userId, long chatId, CancellationToken ct)
    {
        var channels = await db.ManagedChannels
            .Where(c => c.OwnerUserId == userId && c.IsActive)
            .OrderBy(c => c.Id)
            .ToListAsync(ct);

        if (channels.Count == 0)
        {
            await TrySendAsync(chatId, Texts.StartNoChannels, ct: ct);
            return;
        }

        var rows = channels.Select(c =>
        {
            var label = c.Title ?? c.TelegramChannelId;
            return new[] { InlineKeyboardButton.WithCallbackData($"📢 {label}", $"channel_select:{c.Id}") };
        }).Append([InlineKeyboardButton.WithCallbackData("← Назад", "admin")]).ToArray();

        await TrySendAsync(chatId, "📡 Ваши каналы — выберите для управления:",
            replyMarkup: new InlineKeyboardMarkup(rows), ct: ct);
    }

    // ── Channel resolution ────────────────────────────────────────────────────

    /// <summary>
    /// Returns the channel ID to use for queuing.
    /// If no channel selected: prompts the user. Returns null if no channels available.
    /// </summary>
    private async Task<int?> ResolveSelectedChannelAsync(
        long userId, UserSession session, long chatId, CancellationToken ct)
    {
        if (session.SelectedChannelId.HasValue)
            return session.SelectedChannelId;

        var channels = await db.ManagedChannels
            .Where(c => c.OwnerUserId == userId && c.IsActive)
            .ToListAsync(ct);

        if (channels.Count == 0)
        {
            await TrySendAsync(chatId, Texts.StartNoChannels, ct: ct);
            return null;
        }

        if (channels.Count == 1)
        {
            session.SelectedChannelId = channels[0].Id;
            return channels[0].Id;
        }

        await SendChannelListAsync(userId, chatId, ct);
        return null;
    }

    // ── Publish post immediately (for "send now") ─────────────────────────────

    private Task PublishPostNowAsync(Post post, CancellationToken ct)
    {
        var chatId  = post.Channel!.TelegramChannelId;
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

    // ── Slot generation helper (reused from QueueBalancer logic) ─────────────

    private static List<DateTime> GenerateSlots(
        ChannelSchedule s, DateTime afterLocal, int count, TimeZoneInfo tz)
    {
        var slots = new List<DateTime>(count);
        for (int day = 0; day <= 90 && slots.Count < count; day++)
        {
            var date = DateOnly.FromDateTime(afterLocal.AddDays(day));
            foreach (var localSlot in SlotCalculator.GenerateSlotsForDay(s, date))
            {
                if (localSlot <= afterLocal) continue;
                slots.Add(TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(localSlot, DateTimeKind.Unspecified), tz));
                if (slots.Count >= count) break;
            }
        }
        return slots;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string? ExtractCommand(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.StartsWith('/')) return null;
        return text.Trim().Split('@')[0].ToLowerInvariant().Split(' ')[0];
    }

    private static (string fileId, MediaType type)? ExtractMedia(WebhookMessage msg)
    {
        if (msg.Photo is { Length: > 0 } photos)
            return (photos.MaxBy(p => p.FileSize)!.FileId, MediaType.Photo);
        if (msg.Animation  is { } anim)  return (anim.FileId,   MediaType.Animation);
        if (msg.Video      is { } video) return (video.FileId,  MediaType.Video);
        if (msg.Sticker    is { } stkr)  return (stkr.FileId,   MediaType.Sticker);
        if (msg.VideoNote  is { } vn)    return (vn.FileId,     MediaType.VideoNote);
        return null;
    }

    private static bool IsMediaMessage(WebhookMessage? msg) =>
        msg is not null && (
            msg.Photo?.Length > 0 ||
            msg.Video      != null ||
            msg.Animation  != null ||
            msg.Sticker    != null ||
            msg.VideoNote  != null);

    private static string MediaIcon(MediaType type) => type switch
    {
        MediaType.Video     => "🎬",
        MediaType.Animation => "🎞",
        MediaType.Sticker   => "🎭",
        MediaType.VideoNote => "⭕",
        _                   => "🖼",
    };

    private async Task DeleteMsgAsync(long chatId, int? messageId, CancellationToken ct)
    {
        if (!messageId.HasValue) return;
        try { await bot.DeleteMessage(chatId, messageId.Value, cancellationToken: ct); }
        catch { }
    }

    private async Task TrySendAsync(
        long chatId, string text,
        InlineKeyboardMarkup? replyMarkup = null,
        Telegram.Bot.Types.Enums.ParseMode? parseMode = null,
        CancellationToken ct = default)
    {
        try
        {
            await bot.SendMessage(chatId, text,
                replyMarkup:   replyMarkup,
                parseMode:     parseMode ?? Telegram.Bot.Types.Enums.ParseMode.None,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось отправить сообщение в чат {ChatId}", chatId);
        }
    }

    // ── Static texts ──────────────────────────────────────────────────────────

    private static class Texts
    {
        public const string Start =
            "Привет! Я бот для отложенного постинга.\n\n" +
            "Пересылайте медиа (фото, видео, GIF, стикер, кружок) — " +
            "посты встанут в очередь и опубликуются по расписанию.\n\n" +
            "Управление: /admin";

        public const string StartNoChannels =
            "👋 Привет!\n\n" +
            "Чтобы начать — добавьте меня администратором в ваш Telegram-канал.\n\n" +
            "После этого канал подключится автоматически и вы сможете управлять очередью.";

        public const string Help =
            "Как пользоваться:\n\n" +
            "1. Добавьте бота администратором в канал — он подключится автоматически.\n" +
            "2. Пересылайте медиа боту — посты встанут в очередь.\n" +
            "3. Подпись к фото/видео сохраняется.\n\n" +
            "Команды:\n" +
            "/admin — главное меню управления\n" +
            "/channels — список ваших каналов\n" +
            "/queue — очередь постов\n" +
            "/stats — статистика\n" +
            "/pause — приостановить публикацию\n" +
            "/resume — возобновить публикацию\n" +
            "/help — эта справка\n\n" +
            "Возможности:\n" +
            "• Просмотр всей очереди с постраничной навигацией\n" +
            "• Растянуть/сжать очередь (кнопки ↔️ в меню)\n" +
            "• Отправить пост сейчас прямо из карточки\n" +
            "• Редактировать подпись и футер для каждого поста\n" +
            "• Статистика по источникам репостов";
    }
}
