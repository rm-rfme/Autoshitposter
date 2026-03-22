using Autoshitposter.Domain;

namespace Autoshitposter.Options;

/// <summary>
/// Bootstrap schedule config. Used once on first startup to seed the ChannelSchedule
/// for the bootstrap channel. Ignored once a managed channel exists.
/// </summary>
public class ScheduleOptions
{
    public string Timezone { get; set; } = "UTC";

    /// <summary>Window start in HH:mm local time.</summary>
    public string WindowStart { get; set; } = "08:00";

    /// <summary>Window end in HH:mm local time (inclusive).</summary>
    public string WindowEnd { get; set; } = "22:00";

    /// <summary>"Hours" or "Minutes".</summary>
    public string IntervalMode { get; set; } = "Hours";

    /// <summary>Step between slots in hours (or minutes if IntervalMode=Minutes).</summary>
    public int IntervalValue { get; set; } = 4;

    /// <summary>"Fixed" or "Random". Only used when IntervalMode=Hours.</summary>
    public string? HourMinuteMode { get; set; } = "Fixed";

    /// <summary>Minute within each hour. Only used when HourMinuteMode=Fixed.</summary>
    public int? FixedMinute { get; set; } = 0;

    public ChannelSchedule ToEntity(int managedChannelId) => new()
    {
        ManagedChannelId = managedChannelId,
        TimeZone         = Timezone,
        WindowStart      = TimeOnly.Parse(WindowStart),
        WindowEnd        = TimeOnly.Parse(WindowEnd),
        IntervalMode     = Enum.Parse<IntervalMode>(IntervalMode, ignoreCase: true),
        IntervalValue    = IntervalValue,
        HourMinuteMode   = HourMinuteMode is null
            ? null
            : Enum.Parse<HourMinuteMode>(HourMinuteMode, ignoreCase: true),
        FixedMinute      = FixedMinute,
        IsEnabled        = true,
    };
}
