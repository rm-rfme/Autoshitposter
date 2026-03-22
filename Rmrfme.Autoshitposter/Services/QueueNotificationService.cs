using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;

namespace Autoshitposter.Services;

/// <summary>
/// Background service. Every 15 minutes checks each active channel's queue
/// and sends threshold notifications to the channel owner:
///   3 days / 2 days / 1 day / 12h / 6h / 2h / 1h remaining, plus "queue empty".
///
/// A notification fires once per "queue cycle". If new posts are added and the
/// queue extends by more than 1 day, previous notifications are considered stale
/// and will fire again the next time the queue drains to that threshold.
/// </summary>
public class QueueNotificationService(
    IServiceScopeFactory             scopeFactory,
    ITelegramBotClient               bot,
    ILogger<QueueNotificationService> logger) : BackgroundService
{
    private static readonly (NotificationType Type, TimeSpan Threshold)[] Thresholds =
    [
        (NotificationType.Days3,   TimeSpan.FromDays(3)),
        (NotificationType.Days2,   TimeSpan.FromDays(2)),
        (NotificationType.Days1,   TimeSpan.FromDays(1)),
        (NotificationType.Hours12, TimeSpan.FromHours(12)),
        (NotificationType.Hours6,  TimeSpan.FromHours(6)),
        (NotificationType.Hours2,  TimeSpan.FromHours(2)),
        (NotificationType.Hours1,  TimeSpan.FromHours(1)),
    ];

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Wait a bit after startup so other services initialize
        await Task.Delay(TimeSpan.FromSeconds(30), ct);

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await CheckAllChannelsAsync(ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ошибка в сервисе уведомлений очереди");
            }
        }
    }

    private async Task CheckAllChannelsAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var channels = await db.ManagedChannels
            .Where(c => c.IsActive)
            .Include(c => c.Schedule)
            .ToListAsync(ct);

        foreach (var channel in channels)
        {
            try { await CheckChannelAsync(db, channel, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Ошибка проверки уведомлений для канала {Id}", channel.Id);
            }
        }
    }

    private async Task CheckChannelAsync(AppDbContext db, ManagedChannel channel, CancellationToken ct)
    {
        var lastSlotUtc = await db.Posts
            .Where(p => p.ManagedChannelId == channel.Id && p.Status == PostStatus.Queued)
            .MaxAsync(p => (DateTime?)p.ScheduledAt, ct);

        var sentNotifications = await db.SentNotifications
            .Where(n => n.ManagedChannelId == channel.Id)
            .ToListAsync(ct);

        if (lastSlotUtc is null)
        {
            await CheckEmptyAsync(db, channel, sentNotifications, ct);
            return;
        }

        // Queue is not empty — check threshold notifications
        var remaining = lastSlotUtc.Value - DateTime.UtcNow;

        // Clear any stale notifications (queue extended significantly since last notification)
        var staleIds = sentNotifications
            .Where(n => n.Type != NotificationType.QueueEmpty
                        && lastSlotUtc.Value > n.QueueEndWhenSent + TimeSpan.FromDays(1))
            .Select(n => n.Id)
            .ToList();

        if (staleIds.Count > 0)
        {
            db.SentNotifications.RemoveRange(
                sentNotifications.Where(n => staleIds.Contains(n.Id)));
            await db.SaveChangesAsync(ct);
            sentNotifications = sentNotifications.Where(n => !staleIds.Contains(n.Id)).ToList();
            logger.LogInformation(
                "Канал {Id}: очищено {Count} устаревших уведомлений (очередь продлена)",
                channel.Id, staleIds.Count);
        }

        // Remove "queue empty" notification since queue is not empty
        var emptyNotif = sentNotifications.FirstOrDefault(n => n.Type == NotificationType.QueueEmpty);
        if (emptyNotif != null)
        {
            db.SentNotifications.Remove(emptyNotif);
            await db.SaveChangesAsync(ct);
            sentNotifications = sentNotifications.Where(n => n.Id != emptyNotif.Id).ToList();
        }

        foreach (var (type, threshold) in Thresholds)
        {
            if (remaining > threshold) continue;
            if (sentNotifications.Any(n => n.Type == type)) continue;

            var tz        = channel.Schedule != null
                ? TimeZoneInfo.FindSystemTimeZoneById(channel.Schedule.TimeZone)
                : TimeZoneInfo.Utc;
            var lastLocal = TimeZoneInfo.ConvertTimeFromUtc(lastSlotUtc.Value, tz);
            var label     = channel.Title ?? channel.TelegramChannelId;

            var text = FormatThresholdNotification(type, remaining, label, lastLocal,
                channel.Schedule?.TimeZone ?? "UTC");

            await SendToOwnerAsync(channel.OwnerUserId, text, ct);
            logger.LogInformation("Канал {Id}: отправлено уведомление {Type}", channel.Id, type);

            db.SentNotifications.Add(new SentNotification
            {
                ManagedChannelId = channel.Id,
                Type             = type,
                QueueEndWhenSent = lastSlotUtc.Value,
            });
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task CheckEmptyAsync(
        AppDbContext db, ManagedChannel channel,
        List<SentNotification> sent, CancellationToken ct)
    {
        if (sent.Any(n => n.Type == NotificationType.QueueEmpty)) return;

        var label = channel.Title ?? channel.TelegramChannelId;
        var text  = $"⚠️ *Очередь пуста!* [{label}]\n\n" +
                    "Посты в этом канале закончились — публикация остановлена до пополнения очереди.\n\n" +
                    "Перешлите медиа боту, чтобы добавить новые посты.";

        await SendToOwnerAsync(channel.OwnerUserId, text, ct);
        logger.LogInformation("Канал {Id}: очередь пуста — уведомление отправлено", channel.Id);

        db.SentNotifications.Add(new SentNotification
        {
            ManagedChannelId = channel.Id,
            Type             = NotificationType.QueueEmpty,
            QueueEndWhenSent = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
    }

    private static string FormatThresholdNotification(
        NotificationType type, TimeSpan remaining,
        string channelLabel, DateTime lastLocal, string tz)
    {
        var humanRemaining = type switch
        {
            NotificationType.Days3   => "3 дня",
            NotificationType.Days2   => "2 дня",
            NotificationType.Days1   => "1 день",
            NotificationType.Hours12 => "12 часов",
            NotificationType.Hours6  => "6 часов",
            NotificationType.Hours2  => "2 часа",
            NotificationType.Hours1  => "1 час",
            _                        => remaining.ToString(@"d\д\ h\ч"),
        };

        return $"⏳ Очередь заканчивается через {humanRemaining}! [{channelLabel}]\n\n" +
               $"Последний пост: {lastLocal:dd.MM.yyyy HH:mm} ({tz})\n\n" +
               "Добавьте новые посты, чтобы не прерывать публикацию.";
    }

    private async Task SendToOwnerAsync(long ownerId, string text, CancellationToken ct)
    {
        try
        {
            await bot.SendMessage(ownerId, text,
                parseMode: Telegram.Bot.Types.Enums.ParseMode.Markdown,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Не удалось отправить уведомление пользователю {Id}", ownerId);
        }
    }
}
