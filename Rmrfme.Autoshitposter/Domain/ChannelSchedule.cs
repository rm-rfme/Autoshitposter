namespace Autoshitposter.Domain;

public class ChannelSchedule
{
    public int Id { get; set; }

    /// <summary>IANA timezone, e.g. "Europe/Moscow".</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Daily active window start (local time).</summary>
    public TimeOnly WindowStart { get; set; } = new(8, 0);

    /// <summary>Daily active window end (local time, inclusive).</summary>
    public TimeOnly WindowEnd { get; set; } = new(22, 0);

    public IntervalMode IntervalMode { get; set; } = IntervalMode.Hours;

    /// <summary>Step between slots: hours or minutes depending on IntervalMode.</summary>
    public int IntervalValue { get; set; } = 4;

    /// <summary>Only relevant when IntervalMode == Hours.</summary>
    public HourMinuteMode? HourMinuteMode { get; set; } = Domain.HourMinuteMode.Fixed;

    /// <summary>Fixed minute within each hour. Only when HourMinuteMode == Fixed.</summary>
    public int? FixedMinute { get; set; } = 0;

    public bool IsEnabled { get; set; } = true;
}

public enum IntervalMode { Hours, Minutes }

public enum HourMinuteMode { Fixed, Random }
