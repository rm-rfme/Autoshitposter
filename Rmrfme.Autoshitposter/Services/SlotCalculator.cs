using Autoshitposter.Domain;

namespace Autoshitposter.Services;

/// <summary>
/// Чистая статическая логика генерации слотов. Без обращения к БД, без состояния.
/// </summary>
public static class SlotCalculator
{
    /// <summary>
    /// Возвращает список кандидатов-слотов (локальное время) для заданного дня.
    /// В режиме Hours/Random каждый вызов может давать разные минуты — это намеренно:
    /// конкретная минута фиксируется в момент постановки поста в очередь.
    /// </summary>
    public static List<DateTime> GenerateSlotsForDay(ChannelSchedule s, DateOnly date)
    {
        var windowStart = date.ToDateTime(s.WindowStart);
        var windowEnd   = date.ToDateTime(s.WindowEnd);
        var slots       = new List<DateTime>();

        if (s.IntervalMode == IntervalMode.Hours)
        {
            var baseHour = windowStart;
            while (baseHour <= windowEnd)
            {
                int minute = s.HourMinuteMode == HourMinuteMode.Fixed
                    ? s.FixedMinute ?? 0
                    : Random.Shared.Next(0, 60);

                var slot = new DateTime(baseHour.Year, baseHour.Month, baseHour.Day,
                                        baseHour.Hour, minute, 0);

                if (slot >= windowStart && slot <= windowEnd)
                    slots.Add(slot);

                baseHour = baseHour.AddHours(s.IntervalValue);
            }
        }
        else // Режим Minutes: фиксированный шаг в минутах
        {
            var current = windowStart;
            while (current <= windowEnd)
            {
                slots.Add(current);
                current = current.AddMinutes(s.IntervalValue);
            }
        }

        return slots;
    }
}
