using BondCalc.Core.Dates;
using static BondCalc.Core.Tests.TestData;

namespace BondCalc.Core.Tests.Dates;

public class BusinessCalendarTests
{
    private readonly HolidayListCalendar _cal = TestCalendar();

    [Fact]
    public void TestDates_HaveTheWeekdaysTheTestsAssume()
    {
        Assert.Equal(DayOfWeek.Friday, D("2026-12-25").DayOfWeek);
        Assert.Equal(DayOfWeek.Friday, D("2027-01-01").DayOfWeek);
        Assert.Equal(DayOfWeek.Friday, D("2026-07-03").DayOfWeek);
        Assert.Equal(DayOfWeek.Saturday, D("2026-01-31").DayOfWeek);
        Assert.Equal(DayOfWeek.Sunday, D("2026-11-15").DayOfWeek);
    }

    [Theory]
    [InlineData("2026-12-24", true)]
    [InlineData("2026-12-25", false)] // holiday
    [InlineData("2026-12-26", false)] // Saturday
    [InlineData("2026-12-27", false)] // Sunday
    [InlineData("2026-12-28", true)]
    public void IsBusinessDay(string date, bool expected) => Assert.Equal(expected, _cal.IsBusinessDay(D(date)));

    [Theory]
    // Christmas Friday: Following goes to Monday 28th, Preceding to Thursday 24th.
    [InlineData("2026-12-25", BusinessDayConvention.Following, "2026-12-28")]
    [InlineData("2026-12-25", BusinessDayConvention.Preceding, "2026-12-24")]
    [InlineData("2026-12-25", BusinessDayConvention.ModifiedFollowing, "2026-12-28")]
    [InlineData("2026-12-25", BusinessDayConvention.Unadjusted, "2026-12-25")]
    // Saturday 31 Jan 2026: Following crosses into February, so Modified Following goes back to Friday 30th.
    [InlineData("2026-01-31", BusinessDayConvention.Following, "2026-02-02")]
    [InlineData("2026-01-31", BusinessDayConvention.ModifiedFollowing, "2026-01-30")]
    // A business day is never moved.
    [InlineData("2026-12-24", BusinessDayConvention.Following, "2026-12-24")]
    [InlineData("2026-12-24", BusinessDayConvention.Preceding, "2026-12-24")]
    // Thursday 31 Dec 2026 is a business day; Saturday 2 Jan 2027 after New Year Friday rolls to Monday 4th.
    [InlineData("2027-01-02", BusinessDayConvention.Following, "2027-01-04")]
    [InlineData("2027-01-02", BusinessDayConvention.Preceding, "2026-12-31")]
    public void Adjust(string date, BusinessDayConvention convention, string expected) =>
        Assert.Equal(D(expected), _cal.Adjust(D(date), convention));

    [Theory]
    [InlineData("2026-12-23", 1, "2026-12-24")]  // Wednesday T+1 = Thursday
    [InlineData("2026-12-24", 1, "2026-12-28")]  // Thursday T+1 skips Christmas Friday and the weekend
    [InlineData("2026-12-31", 1, "2027-01-04")]  // skips New Year Friday and the weekend
    [InlineData("2026-07-02", 1, "2026-07-06")]  // skips observed Independence Day Friday
    [InlineData("2026-12-26", 1, "2026-12-28")]  // from a Saturday: next business day
    [InlineData("2026-12-24", 0, "2026-12-24")]
    [InlineData("2026-12-28", -1, "2026-12-24")]
    [InlineData("2026-12-21", 5, "2026-12-29")]  // Mon + 5: Tue, Wed, Thu, (Fri hol), Mon, Tue
    public void AddBusinessDays(string date, int days, string expected) =>
        Assert.Equal(D(expected), _cal.AddBusinessDays(D(date), days));

    [Fact]
    public void QuestionsOutsideCoverage_Throw()
    {
        var ex = Assert.Throws<CalendarCoverageException>(() => _cal.IsBusinessDay(D("2028-01-03")));
        Assert.Equal("TEST", ex.CalendarId);
        Assert.Equal(D("2028-01-03"), ex.Date);
        Assert.Equal(D("2027-12-31"), ex.Coverage.To);

        Assert.Throws<CalendarCoverageException>(() => _cal.IsBusinessDay(D("2025-12-31")));
        Assert.Throws<CalendarCoverageException>(() => _cal.Adjust(D("2028-01-01"), BusinessDayConvention.Following));
        Assert.Throws<CalendarCoverageException>(() => _cal.AddBusinessDays(D("2025-12-31"), 1));
    }

    [Fact]
    public void AddBusinessDays_RollingPastCoverageEnd_Throws()
    {
        // Friday 31 Dec 2027 is covered; T+1 is Monday 3 Jan 2028, which is not.
        Assert.Equal(DayOfWeek.Friday, D("2027-12-31").DayOfWeek);
        Assert.Throws<CalendarCoverageException>(() => _cal.AddBusinessDays(D("2027-12-31"), 1));
    }

    [Fact]
    public void IsWeekend_NeedsNoCoverage()
    {
        Assert.True(_cal.IsWeekend(D("2040-01-01"))); // a Sunday
        Assert.Equal(DayOfWeek.Sunday, D("2040-01-01").DayOfWeek);
    }

    [Fact]
    public void Constructor_RejectsHolidayOutsideCoverage()
    {
        Assert.Throws<ArgumentException>(() => new HolidayListCalendar(
            "BAD", new DateRange(D("2026-01-01"), D("2026-12-31")), [DayOfWeek.Saturday, DayOfWeek.Sunday], [D("2027-01-01")]));
    }

    [Fact]
    public void DateRange_RejectsReversedBounds()
    {
        Assert.Throws<ArgumentException>(() => new DateRange(D("2026-12-31"), D("2026-01-01")));
    }
}
