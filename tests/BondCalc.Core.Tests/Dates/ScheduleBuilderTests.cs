using BondCalc.Core.Dates;
using BondCalc.Core.Instruments;
using static BondCalc.Core.Tests.TestData;

namespace BondCalc.Core.Tests.Dates;

public class ScheduleBuilderTests
{
    private static BondTerms Bond(string issue, string maturity, string? dated = null, string? first = null, string? penultimate = null) =>
        new(D(issue), D(maturity), 0.0425m, 100m, "UST",
            dated is null ? null : D(dated), first is null ? null : D(first), penultimate is null ? null : D(penultimate));

    private static CouponSchedule Build(BondTerms bond, bool eom = true, IBusinessCalendar? cal = null, BusinessDayConvention conv = BusinessDayConvention.Following) =>
        ScheduleBuilder.Build(bond, 2, eom, cal ?? WeekendsOnly(), conv);

    private static string[] Ends(CouponSchedule s) => [.. s.Periods.Select(p => p.AccrualEnd.ToString("yyyy-MM-dd"))];

    [Fact]
    public void RegularSemiannual_BackwardFromMaturity()
    {
        CouponSchedule s = Build(Bond("2025-11-17", "2028-11-15", dated: "2025-11-15"));

        Assert.Equal(["2026-05-15", "2026-11-15", "2027-05-15", "2027-11-15", "2028-05-15", "2028-11-15"], Ends(s));
        Assert.Equal(D("2025-11-15"), s.Periods[0].AccrualStart); // accrues from the dated date, not the issue date
        Assert.All(s.Periods, p => Assert.True(p.IsRegular));
        Assert.Null(s.PaymentCalendarCoverageEnd);
    }

    [Fact]
    public void PeriodsAreContiguous()
    {
        CouponSchedule s = Build(Bond("2025-11-15", "2035-11-15"));
        Assert.Equal(20, s.Periods.Count);
        for (int i = 1; i < s.Periods.Count; i++)
        {
            Assert.Equal(s.Periods[i - 1].AccrualEnd, s.Periods[i].AccrualStart);
        }
    }

    [Fact]
    public void OffCycleStart_WithoutFirstCouponDate_GivesShortFirstPeriod()
    {
        CouponSchedule s = Build(Bond("2026-01-10", "2027-11-15"));

        Assert.Equal(["2026-05-15", "2026-11-15", "2027-05-15", "2027-11-15"], Ends(s));
        CouponPeriod first = s.Periods[0];
        Assert.False(first.IsRegular);
        Assert.Equal([D("2025-11-15"), D("2026-05-15")], first.NotionalDates);
    }

    [Fact]
    public void ExplicitShortFirstCoupon()
    {
        CouponSchedule s = Build(Bond("2026-01-10", "2027-11-15", first: "2026-05-15"));

        Assert.Equal(["2026-05-15", "2026-11-15", "2027-05-15", "2027-11-15"], Ends(s));
        Assert.Equal([D("2025-11-15"), D("2026-05-15")], s.Periods[0].NotionalDates);
    }

    [Fact]
    public void ExplicitLongFirstCoupon()
    {
        // Dated 2025-10-01, first coupon 2026-05-15: the 2025-11-15 regular date is skipped.
        CouponSchedule s = Build(Bond("2025-10-01", "2027-05-15", first: "2026-05-15"));

        Assert.Equal(["2026-05-15", "2026-11-15", "2027-05-15"], Ends(s));
        CouponPeriod first = s.Periods[0];
        Assert.Equal(D("2025-10-01"), first.AccrualStart);
        Assert.Equal([D("2025-05-15"), D("2025-11-15"), D("2026-05-15")], first.NotionalDates);
        Assert.False(first.IsRegular);
    }

    [Fact]
    public void FirstCouponOffTheMaturityCycle_Throws()
    {
        // First coupon on the 20th while maturity is on the 15th is not a regular cycle date.
        Assert.Throws<ArgumentException>(() => Build(Bond("2026-02-01", "2027-05-15", first: "2026-05-20")));
    }

    [Fact]
    public void FirstCouponAtMaturity_GivesSingleOddPeriod()
    {
        CouponSchedule s = Build(Bond("2026-02-01", "2026-05-15", first: "2026-05-15"));

        CouponPeriod only = Assert.Single(s.Periods);
        Assert.Equal(D("2026-02-01"), only.AccrualStart);
        Assert.Equal([D("2025-11-15"), D("2026-05-15")], only.NotionalDates);
    }

    [Fact]
    public void OddLastPeriod_FromPenultimateCouponDate()
    {
        // Short final period: penultimate 2027-05-15, maturity 2027-08-01.
        CouponSchedule s = Build(Bond("2026-05-15", "2027-08-01", penultimate: "2027-05-15"));

        Assert.Equal(["2026-11-15", "2027-05-15", "2027-08-01"], Ends(s));
        CouponPeriod last = s.Periods[^1];
        Assert.Equal([D("2027-05-15"), D("2027-11-15")], last.NotionalDates);
        Assert.False(last.IsRegular);
        Assert.True(s.Periods[0].IsRegular);
    }

    [Fact]
    public void EndOfMonthRule_KeepsMonthEnds()
    {
        // Maturity 29 Feb 2028 (month end). With the rule, coupons fall on 31 Aug and the last day of February.
        CouponSchedule s = Build(Bond("2026-02-28", "2028-02-29"), eom: true);

        Assert.Equal(["2026-08-31", "2027-02-28", "2027-08-31", "2028-02-29"], Ends(s));
        Assert.All(s.Periods, p => Assert.True(p.IsRegular));
    }

    [Fact]
    public void WithoutEndOfMonthRule_DaysAreClampedFromTheAnchor()
    {
        // From 29 Feb 2028 without the rule: 29 Aug, 28 Feb 2027 (clamped), 29 Aug 2026 (no drift to the 28th).
        CouponSchedule s = Build(Bond("2026-02-28", "2028-02-29"), eom: false);

        Assert.Equal(["2026-08-29", "2027-02-28", "2027-08-29", "2028-02-29"], Ends(s));
        // 2026-02-28 is the regular date before 2026-08-29 (29 Feb 2026 does not exist), so all periods are regular.
        Assert.All(s.Periods, p => Assert.True(p.IsRegular));
    }

    [Fact]
    public void PaymentDates_AreAdjusted_AccrualDatesAreNot()
    {
        // 15 Nov 2026 is a Sunday: paid Monday 16th, but the period still ends on the 15th.
        CouponSchedule s = Build(Bond("2025-11-15", "2027-11-15"));
        CouponPeriod p = s.Periods.Single(x => x.AccrualEnd == D("2026-11-15"));
        Assert.Equal(DayOfWeek.Sunday, p.AccrualEnd.DayOfWeek);
        Assert.Equal(D("2026-11-16"), p.PaymentDate);
        Assert.Equal(D("2026-11-15"), s.Periods.Single(x => x.AccrualStart == D("2026-11-15")).AccrualStart);
    }

    [Fact]
    public void PaymentDates_OutsideCoverage_FallBackToWeekendsOnly()
    {
        // Test calendar covers 2026-2027. Payment dates from 2028 are adjusted for weekends only and flagged.
        CouponSchedule s = Build(Bond("2026-05-15", "2029-11-15"), cal: TestCalendar());

        Assert.Equal(D("2027-12-31"), s.PaymentCalendarCoverageEnd);
        // Inside coverage the calendar still decides: Sunday 15 Nov 2026 is paid Monday 16th.
        Assert.Equal(D("2026-11-16"), s.Periods.Single(p => p.AccrualEnd == D("2026-11-15")).PaymentDate);
        // Outside coverage, weekday coupon dates are unchanged.
        foreach (CouponPeriod p in s.Periods.Where(p => p.AccrualEnd.Year >= 2028))
        {
            DateOnly expected = p.AccrualEnd.DayOfWeek switch
            {
                DayOfWeek.Saturday => p.AccrualEnd.AddDays(2),
                DayOfWeek.Sunday => p.AccrualEnd.AddDays(1),
                _ => p.AccrualEnd,
            };
            Assert.Equal(expected, p.PaymentDate);
        }
    }

    [Fact]
    public void PaymentDates_InsideCoverage_AreNotFlagged()
    {
        CouponSchedule s = Build(Bond("2026-05-15", "2027-11-15"), cal: TestCalendar());
        Assert.Null(s.PaymentCalendarCoverageEnd);
    }

    [Fact]
    public void WeekendOnlyFallback_StillRollsWeekendPaymentDates()
    {
        // 2032-02-15 is a Sunday, outside the test calendar: rolled to Monday 16th with the fallback flag.
        Assert.Equal(DayOfWeek.Sunday, D("2032-02-15").DayOfWeek);
        CouponSchedule s = Build(Bond("2031-08-15", "2032-08-15"), cal: TestCalendar());
        Assert.Equal(D("2032-02-16"), s.Periods[0].PaymentDate);
        Assert.Equal(D("2027-12-31"), s.PaymentCalendarCoverageEnd);
    }

    [Theory]
    [InlineData("2026-01-01", "2026-01-01", null, null)]          // maturity not after start
    [InlineData("2026-01-01", "2027-01-01", "2025-12-01", null)]  // first coupon before start
    [InlineData("2026-01-01", "2027-01-01", "2027-02-01", null)]  // first coupon after maturity
    [InlineData("2026-01-01", "2027-01-01", null, "2027-01-01")]  // penultimate not before maturity
    [InlineData("2026-01-01", "2027-01-01", "2026-07-01", "2026-06-01")] // penultimate before first coupon
    public void InconsistentTerms_Throw(string issue, string maturity, string? first, string? penultimate) =>
        Assert.Throws<ArgumentException>(() => Build(Bond(issue, maturity, first: first, penultimate: penultimate)));

    [Fact]
    public void UnsupportedFrequency_Throws() =>
        Assert.Throws<ArgumentException>(() => ScheduleBuilder.Build(Bond("2026-01-01", "2027-01-01"), 3, true, WeekendsOnly(), BusinessDayConvention.Following));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(4, 8)]
    [InlineData(12, 24)]
    public void OtherFrequencies(int frequency, int expectedPeriods)
    {
        CouponSchedule s = ScheduleBuilder.Build(Bond("2026-01-15", "2028-01-15"), frequency, false, WeekendsOnly(), BusinessDayConvention.Following);
        Assert.Equal(expectedPeriods, s.Periods.Count);
        Assert.All(s.Periods, p => Assert.True(p.IsRegular));
    }
}
