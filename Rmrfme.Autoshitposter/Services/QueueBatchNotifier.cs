using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;

namespace Autoshitposter.Services;

/// <summary>
/// Singleton. Batches "post added to queue" notifications so that bulk uploads (10, 100 files)
/// produce a single summary message instead of N individual ones.
/// Waits 2 seconds after the last addition before sending.
/// </summary>
public sealed class QueueBatchNotifier(
    ITelegramBotClient          bot,
    IServiceScopeFactory        scopeFactory,
    ILogger<QueueBatchNotifier> logger) : IDisposable
{
    private readonly object _lock = new();

    private int    _count;
    private long   _chatId;
    private int    _channelId;
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Registers that a post was added for the given channel.
    /// If no new calls arrive within 2 seconds, sends a summary to the owner's DM.
    /// </summary>
    public void Schedule(long ownerChatId, int channelId)
    {
        lock (_lock)
        {
            _chatId    = ownerChatId;
            _channelId = channelId;
            _count++;

            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();

            var cts = _cts;
            _ = Task.Delay(TimeSpan.FromSeconds(2), cts.Token)
                .ContinueWith(
                    t => { if (t.IsCompletedSuccessfully) _ = FlushAsync(); },
                    TaskScheduler.Default);
        }
    }

    private async Task FlushAsync()
    {
        int  count;
        long chatId;
        int  channelId;
        lock (_lock)
        {
            count     = _count;
            chatId    = _chatId;
            channelId = _channelId;
            _count    = 0;
        }

        if (count == 0) return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var channel = await db.ManagedChannels
                .Include(c => c.Schedule)
                .FirstOrDefaultAsync(c => c.Id == channelId);

            var totalQueued = await db.Posts
                .CountAsync(p => p.ManagedChannelId == channelId && p.Status == PostStatus.Queued);

            var lastSlotUtc = await db.Posts
                .Where(p => p.ManagedChannelId == channelId && p.Status == PostStatus.Queued)
                .MaxAsync(p => (DateTime?)p.ScheduledAt);

            var tz       = channel?.Schedule != null
                ? TimeZoneInfo.FindSystemTimeZoneById(channel.Schedule.TimeZone)
                : TimeZoneInfo.Utc;
            var tzName   = channel?.Schedule?.TimeZone ?? "UTC";
            var lastLocal = lastSlotUtc.HasValue
                ? TimeZoneInfo.ConvertTimeFromUtc(lastSlotUtc.Value, tz)
                : DateTime.UtcNow;

            var channelLabel = channel?.Title ?? channel?.TelegramChannelId ?? $"#{channelId}";

            var text = count == 1
                ? $"✅ Пост добавлен в очередь [{channelLabel}]\n" +
                  $"📬 Всего в очереди: {totalQueued}\n" +
                  $"📅 Очередь до: {lastLocal:dd.MM.yyyy HH:mm} ({tzName})"
                : $"✅ Добавлено {count} постов в очередь [{channelLabel}]\n" +
                  $"📬 Всего в очереди: {totalQueued}\n" +
                  $"📅 Очередь до: {lastLocal:dd.MM.yyyy HH:mm} ({tzName})";

            await bot.SendMessage(chatId, text);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ошибка отправки пакетного уведомления очереди");
        }
    }

    public void Dispose() => _cts?.Dispose();
}
