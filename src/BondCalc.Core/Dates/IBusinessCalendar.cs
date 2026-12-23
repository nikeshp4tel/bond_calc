namespace BondCalc.Core.Dates;

/// <summary>
/// A business-day calendar with a declared coverage range (ADR 0005). Every business-day question about a
/// date outside <see cref="Coverage"/> throws <see cref="CalendarCoverageException"/>.
/// </summary>
public interface IBusinessCalendar
{
    string Id { get; }

    /// <summary>The dates for which the holiday list is maintained.</summary>
    DateRange Coverage { get; }

    /// <summary>True when the date falls on a weekend day. Needs no coverage (used for the payment-date fallback).</summary>
    bool IsWeekend(DateOnly date);

    /// <exception cref="CalendarCoverageException">The date is outside coverage.</exception>
    bool IsBusinessDay(DateOnly date);

    /// <exception cref="CalendarCoverageException">Any date examined is outside coverage.</exception>
    DateOnly Adjust(DateOnly date, BusinessDayConvention convention);

    /// <summary>
    /// Moves <paramref name="days"/> business days forward (or backward when negative). The start date itself
    /// need not be a business day; with <paramref name="days"/> = 0 it is returned unchanged.
    /// </summary>
    /// <exception cref="CalendarCoverageException">Any date examined, including the start, is outside coverage.</exception>
    DateOnly AddBusinessDays(DateOnly date, int days);
}
