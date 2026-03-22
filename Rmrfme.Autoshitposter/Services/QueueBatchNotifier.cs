using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;
using Telegram.Bot;

namespace Autoshitposter.Services;

/// <summary>
/// Синглтон, который группирует уведомления о постановке медиа в очередь.
/// При пакетной загрузке (10, 100 файлов) вместо N сообщений шлётся одно
/// итоговое — через 2 секунды после последнего добавления.
/// </summary>
public sealed class QueueBatchNotifier(
    ITelegramBotClient         bot,
    IServiceScopeFactory       scopeFactory,
    ILogger<QueueBatchNotifier> logger) : IDisposable
{
    private readonly object _lock = new();

    private int    _count;
    private long   _chatId;
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Регистрирует факт добавления поста для указанного чата.
    /// Если в течение 2 секунд не будет новых вызовов — отправит итоговое сообщение.
    /// </summary>
    public void Schedule(long chatId)
    {
        lock (_lock)
        {
            _chatId = chatId;
            _count++;

            // Сбрасываем предыдущий таймер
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
        lock (_lock)
        {
            count   = _count;
            chatId  = _chatId;
            _count  = 0;
        }

        if (count == 0) return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db    = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sched = await db.ChannelSchedules.FirstOrDefaultAsync();

            var totalQueued = await db.Posts
                .CountAsync(p => p.Status == PostStatus.Queued);
            var lastSlotUtc = await db.Posts
                .Where(p => p.Status == PostStatus.Queued)
                .MaxAsync(p => (DateTime?)p.ScheduledAt);

            var tz        = sched != null ? TimeZoneInfo.FindSystemTimeZoneById(sched.TimeZone) : TimeZoneInfo.Utc;
            var lastLocal = lastSlotUtc.HasValue
                ? TimeZoneInfo.ConvertTimeFromUtc(lastSlotUtc.Value, tz)
                : DateTime.UtcNow;
            var tzName    = sched?.TimeZone ?? "UTC";

            var text = count == 1
                ? $"✅ Пост добавлен в очередь\n" +
                  $"📬 Всего в очереди: {totalQueued}\n" +
                  $"📅 Очередь до: {lastLocal:dd.MM.yyyy HH:mm} ({tzName})"
                : $"✅ Добавлено {count} постов в очередь\n" +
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
