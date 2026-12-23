using BondCalc.Core.Dates;
using static BondCalc.Core.Tests.TestData;

namespace BondCalc.Core.Tests.Dates;

public class DateRulesTests
{
    [Theory]
    [InlineData("2024-02-29", true)]
    [InlineData("2023-02-28", true)]
    [InlineData("2024-02-28", false)]
    [InlineData("2026-04-30", true)]
    [InlineData("2026-05-30", false)]
    [InlineData("2026-12-31", true)]
    public void IsEndOfMonth(string date, bool expected) => Assert.Equal(expected, DateRules.IsEndOfMonth(D(date)));

    [Theory]
    // Without the end-of-month rule the day is kept, clamped to the month length.
    [InlineData("2026-08-31", -6, false, "2026-02-28")]
    [InlineData("2027-02-28", 6, false, "2027-08-28")]
    [InlineData("2026-11-15", -6, false, "2026-05-15")]
    // With the rule, a month-end date stays at month end.
    [InlineData("2027-02-28", 6, true, "2027-08-31")]
    [InlineData("2028-02-29", -12, true, "2027-02-28")]
    [InlineData("2027-02-28", 12, true, "2028-02-29")]
    [InlineData("2026-04-30", -6, true, "2025-10-31")]
    // The rule only applies to month-end dates.
    [InlineData("2026-08-30", -6, true, "2026-02-28")]
    [InlineData("2026-11-15", -6, true, "2026-05-15")]
    public void AddMonths(string date, int months, bool eom, string expected) =>
        Assert.Equal(D(expected), DateRules.AddMonths(D(date), months, eom));

    [Theory]
    [InlineData("2025-11-15", "2026-05-15", 181)] // 15 Nov to 15 May, no leap day: 15+31+31+28+31+30+15
    [InlineData("2023-11-15", "2024-05-15", 182)] // same span including 29 Feb 2024
    [InlineData("2026-01-01", "2027-01-01", 365)]
    [InlineData("2024-01-01", "2025-01-01", 366)]
    [InlineData("2026-03-10", "2026-03-10", 0)]
    public void ActualDays(string start, string end, int expected) =>
        Assert.Equal(expected, DateRules.ActualDays(D(start), D(end)));
}
