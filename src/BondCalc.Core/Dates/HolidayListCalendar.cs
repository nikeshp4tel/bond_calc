namespace BondCalc.Core.Dates;

/// <summary>
/// A calendar built from a weekend set, an explicit holiday list and a coverage range (ADR 0005).
/// The data comes from <c>BondCalc.ReferenceData</c>; this type only answers questions about it.
/// </summary>
public sealed class HolidayListCalendar : IBusinessCalendar
{
    private readonly HashSet<DayOfWeek> _weekend;
    private readonly HashSet<DateOnly> _holidays;

    public HolidayListCalendar(string id, DateRange coverage, IEnumerable<DayOfWeek> weekend, IEnumerable<DateOnly> holidays)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(weekend);
        ArgumentNullException.ThrowIfNull(holidays);

        Id = id;
        Coverage = coverage;
        _weekend = [.. weekend];
        _holidays = [.. holidays];

        foreach (DateOnly holiday in _holidays)
        {
            if (!coverage.Contains(holiday))
            {
                throw new ArgumentException($"Holiday {holiday:yyyy-MM-dd} is outside the coverage {coverage} of calendar {id}.", nameof(holidays));
            }
        }
    }

    public string Id { get; }

    public DateRange Coverage { get; }

    /// <summary>The holidays, in date order.</summary>
    public IReadOnlyList<DateOnly> Holidays => [.. _holidays.Order()];

    public bool IsWeekend(DateOnly date) => _weekend.Contains(date.DayOfWeek);

    public bool IsBusinessDay(DateOnly date)
    {
        EnsureCovered(date);
        return !IsWeekend(date) && !_holidays.Contains(date);
    }

    public DateOnly Adjust(DateOnly date, BusinessDayConvention convention) =>
        BusinessDayAdjustment.Adjust(date, convention, IsBusinessDay);

    public DateOnly AddBusinessDays(DateOnly date, int days)
    {
        EnsureCovered(date);
        int step = System.Math.Sign(days);
        int remaining = System.Math.Abs(days);
        DateOnly d = date;
        while (remaining > 0)
        {
            d = d.AddDays(step);
            if (IsBusinessDay(d))
            {
                remaining--;
            }
        }

        return d;
    }

    private void EnsureCovered(DateOnly date)
    {
        if (!Coverage.Contains(date))
        {
            throw new CalendarCoverageException(Id, date, Coverage);
        }
    }
}
