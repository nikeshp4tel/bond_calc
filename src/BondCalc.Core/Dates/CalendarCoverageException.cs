namespace BondCalc.Core.Dates;

/// <summary>
/// A business-day question was asked about a date outside a calendar's maintained coverage (ADR 0005).
/// The API maps it to 422 <c>calendar-coverage-exceeded</c>.
/// </summary>
public sealed class CalendarCoverageException : Exception
{
    public CalendarCoverageException(string calendarId, DateOnly date, DateRange coverage)
        : base($"Date {date:yyyy-MM-dd} is outside the coverage {coverage} of calendar {calendarId}.")
    {
        CalendarId = calendarId;
        Date = date;
        Coverage = coverage;
    }

    public string CalendarId { get; }

    public DateOnly Date { get; }

    public DateRange Coverage { get; }
}
