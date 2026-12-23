namespace BondCalc.Core.Dates;

/// <summary>Calendar-free date arithmetic used by schedules and day counters.</summary>
public static class DateRules
{
    /// <summary>True when <paramref name="date"/> is the last day of its month.</summary>
    public static bool IsEndOfMonth(DateOnly date) => date.Day == DateTime.DaysInMonth(date.Year, date.Month);

    /// <summary>Last day of the month containing <paramref name="date"/>.</summary>
    public static DateOnly EndOfMonth(DateOnly date) => new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    /// <summary>
    /// Adds whole months. The day is clamped to the month length (31 Aug - 6 months = 28/29 Feb).
    /// With <paramref name="endOfMonth"/>, a month-end <paramref name="date"/> always maps to a month end
    /// (28 Feb 2027 + 6 months = 31 Aug 2027).
    /// </summary>
    public static DateOnly AddMonths(DateOnly date, int months, bool endOfMonth)
    {
        DateOnly result = date.AddMonths(months);
        return endOfMonth && IsEndOfMonth(date) ? EndOfMonth(result) : result;
    }

    /// <summary>Actual calendar days from <paramref name="start"/> to <paramref name="end"/>.</summary>
    public static int ActualDays(DateOnly start, DateOnly end) => end.DayNumber - start.DayNumber;
}
