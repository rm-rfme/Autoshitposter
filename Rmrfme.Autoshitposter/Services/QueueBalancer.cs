using Autoshitposter.Data;
using Autoshitposter.Domain;
using Microsoft.EntityFrameworkCore;

namespace Autoshitposter.Services;

/// <summary>
/// Redistributes all queued posts for a channel using a modified time interval.
/// Does NOT change the stored schedule — only moves posts to new slots.
/// </summary>
public class QueueBalancer(AppDbContext db)
{
    /// <summary>
    /// Stretch: double the effective interval between posts.
    /// E.g. 5 posts every hour → 5 posts every 2 hours.
    /// Returns the number of posts rescheduled.
    /// </summary>
    public Task<int> StretchAsync(int channelId, CancellationToken ct = default)
        => RedistributeAsync(channelId, factor: 2.0, ct);

    /// <summary>
    /// Compress: halve the effective interval between posts.
    /// E.g. 200 posts over 40 days → 200 posts over 20 days.
    /// Returns the number of posts rescheduled.
    /// </summary>
    public Task<int> CompressAsync(int channelId, CancellationToken ct = default)
        => RedistributeAsync(channelId, factor: 0.5, ct);

    /// <summary>
    /// Core redistribution algorithm.
    /// factor > 1.0 = stretch (slower), factor < 1.0 = compress (faster).
    /// </summary>
    private async Task<int> RedistributeAsync(int channelId, double factor, CancellationToken ct)
    {
        var schedule = await db.ChannelSchedules.FindAsync([channelId], ct);
        if (schedule is null) return 0;

        var posts = await db.Posts
            .Where(p => p.ManagedChannelId == channelId && p.Status == PostStatus.Queued)
            .OrderBy(p => p.ScheduledAt)
            .ToListAsync(ct);

        if (posts.Count == 0) return 0;

        var tz       = TimeZoneInfo.FindSystemTimeZoneById(schedule.TimeZone);
        var nowLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz);

        // Build a virtual schedule with the multiplied interval
        var virtualSchedule = CloneWithFactor(schedule, factor);

        // Generate enough slots to cover all posts (search up to 90 days)
        var newSlots = GenerateSlots(virtualSchedule, nowLocal, posts.Count, tz);

        if (newSlots.Count < posts.Count)
        {
            // Fallback: generate remaining slots as simple offsets
            var last = newSlots.LastOrDefault(DateTime.UtcNow);
            while (newSlots.Count < posts.Count)
                newSlots.Add(last.AddHours(virtualSchedule.IntervalValue));
        }

        for (int i = 0; i < posts.Count; i++)
            posts[i].ScheduledAt = newSlots[i];

        await db.SaveChangesAsync(ct);
        return posts.Count;
    }

    /// <summary>
    /// Generates the first `count` available slots starting after `afterLocal`.
    /// Returns UTC DateTimes.
    /// </summary>
    private static List<DateTime> GenerateSlots(
        ChannelSchedule schedule, DateTime afterLocal, int count, TimeZoneInfo tz)
    {
        var slots = new List<DateTime>(count);

        for (int day = 0; day <= 90 && slots.Count < count; day++)
        {
            var date = DateOnly.FromDateTime(afterLocal.AddDays(day));
            foreach (var localSlot in SlotCalculator.GenerateSlotsForDay(schedule, date))
            {
                if (localSlot <= afterLocal) continue;
                slots.Add(TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(localSlot, DateTimeKind.Unspecified), tz));
                if (slots.Count >= count) break;
            }
        }

        return slots;
    }

    private static ChannelSchedule CloneWithFactor(ChannelSchedule s, double factor)
    {
        // Compute new interval, clamped to sensible limits
        double newIntervalHours = s.IntervalMode == IntervalMode.Hours
            ? Math.Clamp(s.IntervalValue * factor, 0.25, 48)
            : s.IntervalValue * factor;

        return new ChannelSchedule
        {
            ManagedChannelId = s.ManagedChannelId,
            TimeZone         = s.TimeZone,
            WindowStart      = s.WindowStart,
            WindowEnd        = s.WindowEnd,
            IsEnabled        = s.IsEnabled,
            HourMinuteMode   = s.HourMinuteMode,
            FixedMinute      = s.FixedMinute,
            IntervalMode     = s.IntervalMode == IntervalMode.Hours && newIntervalHours < 1
                ? IntervalMode.Minutes
                : s.IntervalMode,
            IntervalValue = s.IntervalMode == IntervalMode.Hours && newIntervalHours < 1
                ? (int)Math.Round(newIntervalHours * 60)
                : (int)Math.Round(s.IntervalMode == IntervalMode.Hours
                    ? newIntervalHours
                    : s.IntervalValue * factor),
        };
    }
}
