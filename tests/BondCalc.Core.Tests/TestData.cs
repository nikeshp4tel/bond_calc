using BondCalc.Core.Dates;

namespace BondCalc.Core.Tests;

internal static class TestData
{
    public static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Saturday/Sunday weekends, no holidays, wide coverage: isolates date logic from holiday data.</summary>
    public static HolidayListCalendar WeekendsOnly(string from = "2000-01-01", string to = "2100-12-31") =>
        new("WEEKENDS", new DateRange(D(from), D(to)), [DayOfWeek.Saturday, DayOfWeek.Sunday], []);

    /// <summary>
    /// A small test calendar (not production data): coverage 2026-01-01..2027-12-31 with
    /// Christmas 2026-12-25 (Friday), New Year 2027-01-01 (Friday) and Independence Day observed 2026-07-03 (Friday).
    /// </summary>
    public static HolidayListCalendar TestCalendar() =>
        new(
            "TEST",
            new DateRange(D("2026-01-01"), D("2027-12-31")),
            [DayOfWeek.Saturday, DayOfWeek.Sunday],
            [D("2026-07-03"), D("2026-12-25"), D("2027-01-01")]);
}
