using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autoshitposter.Services;

/// <summary>
/// Reads ChannelSchedule from DB and finds the next free publishing slot.
/// Scoped — one instance per request.
/// </summary>
public class ScheduleService(AppDbContext db)
{
    private readonly Dictionary<int, ChannelSchedule> _cache = new();

    public async Task<ChannelSchedule?> GetScheduleAsync(int channelId, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(channelId, out var cached)) return cached;
        var schedule = await db.ChannelSchedules.FindAsync([channelId], ct);
        if (schedule != null) _cache[channelId] = schedule;
        return schedule;
    }

    public TimeZoneInfo GetTimezone(ChannelSchedule schedule)
        => TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone);

    /// <summary>
    /// Returns the UTC time of the nearest free slot for the given channel (searches up to 30 days ahead).
    ///
    /// Hours mode   — the whole hour is occupied if any queued post already lives in it.
    /// Minutes mode — a slot is occupied if any queued post is within intervalValue/2 minutes.
    ///
    /// IMPORTANT: the caller must hold PhotoLock across NextSlotAsync + SaveChanges so concurrent
    /// batch uploads don't receive the same slot.
    /// </summary>
    public async Task<DateTime> NextSlotAsync(int channelId, CancellationToken ct = default)
    {
        var schedule = await GetScheduleAsync(channelId, ct)
                       ?? throw new InvalidOperationException($"No schedule for channel {channelId}");

        var tz       = GetTimezone(schedule);
        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

        var occupiedLocal = (await db.Posts
                .Where(p => p.ManagedChannelId == channelId && p.Status == PostStatus.Queued)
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

        return DateTime.UtcNow.AddHours(25);
    }
}
