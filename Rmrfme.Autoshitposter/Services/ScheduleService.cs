using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autoshitposter.Services;

/// <summary>
/// Читает ChannelSchedule из БД и находит следующий свободный слот публикации.
/// Scoped — один экземпляр на запрос.
/// </summary>
public class ScheduleService(AppDbContext db)
{
    private ChannelSchedule? _cached;

    public async Task<ChannelSchedule> GetScheduleAsync(CancellationToken ct = default)
        => _cached ??= await db.ChannelSchedules.SingleAsync(ct);

    public TimeZoneInfo GetTimezone(ChannelSchedule schedule)
        => TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone);

    /// <summary>
    /// Возвращает UTC-время ближайшего свободного слота (поиск до 30 дней вперёд).
    ///
    /// Логика определения занятости слота:
    ///   Режим Hours   → весь час считается занятым, если в нём уже есть пост в очереди.
    ///   Режим Minutes → слот занят, если ближайший пост в очереди находится в пределах intervalValue/2 минут.
    ///
    /// ВАЖНО: вызывающий код должен держать блокировку (PhotoLock в BotUpdateHandler)
    /// на весь период NextSlotAsync + SaveChanges, чтобы конкурентные запросы не получили одинаковый слот.
    /// </summary>
    public async Task<DateTime> NextSlotAsync(CancellationToken ct = default)
    {
        var schedule  = await GetScheduleAsync(ct);
        var tz        = GetTimezone(schedule);
        var nowLocal  = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

        var occupiedLocal = (await db.Posts
                .Where(p => p.Status == PostStatus.Queued)
                .Select(p => p.ScheduledAt)
                .ToListAsync(ct))
            .Select(u => TimeZoneInfo.ConvertTimeFromUtc(u, tz))
            .ToList();

        for (var day = 0; day <= 30; day++)
        {
            var date       = DateOnly.FromDateTime(nowLocal.AddDays(day));
            var candidates = SlotCalculator.GenerateSlotsForDay(schedule, date);

            foreach (var localSlot in candidates)
            {
                if (localSlot <= nowLocal) continue;

                bool isFree = schedule.IntervalMode == IntervalMode.Hours
                    ? !occupiedLocal.Any(o =>
                          o.Year == localSlot.Year && o.Month == localSlot.Month &&
                          o.Day  == localSlot.Day  && o.Hour  == localSlot.Hour)
                    : !occupiedLocal.Any(o =>
                          Math.Abs((o - localSlot).TotalMinutes) < schedule.IntervalValue / 2.0);

                if (!isFree) continue;

                return TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(localSlot, DateTimeKind.Unspecified), tz);
            }
        }

        // Крайний fallback: 25 часов вперёд — за пределами любого нормального 30-дневного окна
        return DateTime.UtcNow.AddHours(25);
    }
}
