using BondCalc.Core.CashFlows;
using BondCalc.Core.Dates;
using BondCalc.Core.Instruments;
using static BondCalc.Core.Tests.TestData;

namespace BondCalc.Core.Tests.CashFlows;

/// <summary>
/// Accrued interest worked by hand. Each expected value is written as the arithmetic it comes from:
/// regular coupon x (accrued days / days in the coupon period) for ACT/ACT ICMA, or
/// regular coupon x (30/360 days / 180) for semiannual 30/360. Day counts are spelled out in comments.
/// QuantLib golden comparisons come in a later slice (ADR 0002).
/// </summary>
public class AccruedInterestTests
{
    private const decimal Tolerance = 1e-25m;
    private static readonly IDayCounter Icma = new ActualActualIcma();
    private static readonly IDayCounter Thirty = new Thirty360UsBondBasis();

    // Treasury-style: 4.25 % semiannual, issued 17 Nov 2025, dated 15 Nov 2025, maturing 15 Nov 2035.
    // Regular coupon = 4.25 % x 100 / 2 = 2.125.
    private static readonly BondTerms Ust = new(D("2025-11-17"), D("2035-11-15"), 0.0425m, 100m, "UST", DatedDate: D("2025-11-15"));

    private static AccruedInterestResult Accrued(BondTerms bond, string settlement, IDayCounter? dc = null, bool eom = true)
    {
        CouponSchedule schedule = ScheduleBuilder.Build(bond, 2, eom, WeekendsOnly(), BusinessDayConvention.Following);
        return AccruedInterest.Calculate(bond, schedule, dc ?? Icma, 2, D(settlement));
    }

    private static void Near(decimal expected, decimal actual) =>
        Assert.True(System.Math.Abs(expected - actual) <= Tolerance, $"expected {expected}, actual {actual}");

    [Fact]
    public void ActActIcma_RegularPeriod()
    {
        // Period 2025-11-15 -> 2026-05-15 has 181 days (15+31+31+28+31+30+15).
        // Settlement 2026-01-15: 61 days accrued (15 to Nov 30, 31 in Dec, 15 in Jan).
        AccruedInterestResult r = Accrued(Ust, "2026-01-15");

        Near(2.125m * 61m / 181m, r.Accrued); // 0.7161602209944751381215469613...
        Assert.Equal(61, r.AccruedDays);
        Assert.Equal("ACT/ACT-ICMA", r.DayCountId);
        Assert.Equal(D("2025-11-15"), r.PreviousCouponDate);
        Assert.Equal(D("2026-05-15"), r.NextCouponDate);
        Assert.Equal(D("2026-05-15"), r.NextPaymentDate); // a Friday
        Assert.Equal(2.125m, r.CouponAmount);
    }

    [Fact]
    public void FinalRegularPeriod()
    {
        // Period 2035-05-15 -> 2035-11-15 has 184 days; 2035-08-15 is 92 days in: exactly half a coupon.
        AccruedInterestResult r = Accrued(Ust, "2035-08-15");
        Assert.Equal(1.0625m, r.Accrued);
        Assert.Equal(92, r.AccruedDays);
        Assert.Equal(D("2035-11-15"), r.NextCouponDate);
    }

    [Fact]
    public void SettlementOnCouponDate_IsZero_AndStartsTheNextPeriod()
    {
        AccruedInterestResult r = Accrued(Ust, "2026-11-15");
        Assert.Equal(0m, r.Accrued);
        Assert.Equal(0, r.AccruedDays);
        Assert.Equal(D("2026-11-15"), r.PreviousCouponDate);
        Assert.Equal(D("2027-05-15"), r.NextCouponDate);
    }

    [Fact]
    public void NextPaymentDate_IsBusinessDayAdjusted()
    {
        // The 2026-11-15 coupon (a Sunday) is paid Monday 2026-11-16; accrual still runs to the 15th.
        AccruedInterestResult r = Accrued(Ust, "2026-10-01");
        Assert.Equal(D("2026-11-15"), r.NextCouponDate);
        Assert.Equal(D("2026-11-16"), r.NextPaymentDate);
    }

    [Fact]
    public void SettlementOnDatedDate_IsZero()
    {
        AccruedInterestResult r = Accrued(Ust, "2025-11-15");
        Assert.Equal(0m, r.Accrued);
        Assert.Equal(D("2025-11-15"), r.PreviousCouponDate);
    }

    [Fact]
    public void AccruesFromDatedDate_NotIssueDate()
    {
        // Settling on the issue date (17 Nov) still owes 2 days of interest from the dated date (15 Nov).
        AccruedInterestResult r = Accrued(Ust, "2025-11-17");
        Near(2.125m * 2m / 181m, r.Accrued);
        Assert.Equal(2, r.AccruedDays);
    }

    [Theory]
    [InlineData("2025-11-14")] // before the dated date
    [InlineData("2035-11-15")] // at maturity
    [InlineData("2036-01-01")] // after maturity
    public void SettlementOutsideTheBond_Throws(string settlement) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => Accrued(Ust, settlement));

    [Fact]
    public void Thirty360_Corporate()
    {
        // 6 % semiannual corporate, coupons 15 Jan / 15 Jul, face 1000: regular coupon 30.
        // 30/360 from 2026-01-15 to 2026-03-31: D2 = 31 is kept (D1 = 15), so 2 x 30 + 16 = 76 days of 180.
        var corp = new BondTerms(D("2025-07-15"), D("2030-07-15"), 0.06m, 1000m, "US-CORP");
        AccruedInterestResult r = Accrued(corp, "2026-03-31", Thirty, eom: false);

        Near(30m * 76m / 180m, r.Accrued); // 12.666...
        Assert.Equal(76, r.AccruedDays);
        Assert.Equal("30/360-US", r.DayCountId);
        Assert.Equal(30m, r.CouponAmount);
    }

    [Fact]
    public void Thirty360_MonthEndCoupons()
    {
        // 5 % semiannual, coupons 31 May / 30 Nov (month end), face 100: regular coupon 2.5.
        // 30/360 from 2026-05-31 to 2026-08-31: D1 31 -> 30, then D2 31 -> 30: 3 x 30 = 90 days of 180.
        var corp = new BondTerms(D("2025-11-30"), D("2030-11-30"), 0.05m, 100m, "US-CORP");
        AccruedInterestResult r = Accrued(corp, "2026-08-31", Thirty, eom: true);

        Assert.Equal(D("2026-05-31"), r.PreviousCouponDate);
        Assert.Equal(1.25m, r.Accrued);
        Assert.Equal(90, r.AccruedDays);
    }

    [Fact]
    public void ShortOddFirstCoupon()
    {
        // Dated 2026-01-10, first coupon 2026-05-15. Notional period 2025-11-15 -> 2026-05-15 = 181 days.
        // Settlement 2026-03-10: 59 days (21 + 28 + 10). The first coupon pays 125/181 of a regular coupon
        // (2026-01-10 -> 2026-05-15 = 21 + 28 + 31 + 30 + 15 = 125 days).
        var bond = new BondTerms(D("2026-01-10"), D("2028-11-15"), 0.0425m, 100m, "UST", FirstCouponDate: D("2026-05-15"));
        AccruedInterestResult r = Accrued(bond, "2026-03-10");

        Near(2.125m * 59m / 181m, r.Accrued);
        Assert.Equal(59, r.AccruedDays);
        Near(2.125m * 125m / 181m, r.CouponAmount);
        Assert.Equal(D("2026-01-10"), r.PreviousCouponDate);
    }

    [Fact]
    public void LongOddFirstCoupon_BeforeAndAfterTheNotionalDate()
    {
        // Dated 2025-10-01, first coupon 2026-05-15. Notional periods:
        //   2025-05-15 -> 2025-11-15 = 184 days (16+30+31+31+30+31+15), and 2025-11-15 -> 2026-05-15 = 181 days.
        var bond = new BondTerms(D("2025-10-01"), D("2028-05-15"), 0.0425m, 100m, "UST", FirstCouponDate: D("2026-05-15"));

        // Before the notional date: 2025-10-01 -> 2025-11-01 = 31 days of the 184-day notional period.
        Near(2.125m * 31m / 184m, Accrued(bond, "2025-11-01").Accrued);

        // After it: 45 days (2025-10-01 -> 2025-11-15) of 184, plus 61 days (2025-11-15 -> 2026-01-15) of 181.
        AccruedInterestResult r = Accrued(bond, "2026-01-15");
        Near(2.125m * ((45m / 184m) + (61m / 181m)), r.Accrued);
        Assert.Equal(106, r.AccruedDays);
        Near(2.125m * ((45m / 184m) + 1m), r.CouponAmount);
    }

    [Fact]
    public void OddLastPeriod()
    {
        // Penultimate coupon 2027-05-15, maturity 2027-08-01. Notional period 2027-05-15 -> 2027-11-15 = 184 days.
        // Settlement 2027-07-01: 47 days (16 + 30 + 1). Final coupon: 78 days (16 + 30 + 31 + 1) of 184.
        var bond = new BondTerms(D("2026-05-15"), D("2027-08-01"), 0.0425m, 100m, "UST", PenultimateCouponDate: D("2027-05-15"));
        AccruedInterestResult r = Accrued(bond, "2027-07-01");

        Near(2.125m * 47m / 184m, r.Accrued);
        Near(2.125m * 78m / 184m, r.CouponAmount);
        Assert.Equal(D("2027-08-01"), r.NextCouponDate);
    }

    [Fact]
    public void LeapDay_EndOfMonthBond()
    {
        // Month-end bond maturing 2028-02-29: coupons on 31 Aug and the last day of February.
        // Period 2023-08-31 -> 2024-02-29 = 182 days (30 + 31 + 30 + 31 + 31 + 29).
        var bond = new BondTerms(D("2023-08-31"), D("2028-02-29"), 0.0425m, 100m, "UST");

        // 2024-02-28: 181 of 182 days.
        AccruedInterestResult before = Accrued(bond, "2024-02-28");
        Assert.Equal(D("2024-02-29"), before.NextCouponDate);
        Near(2.125m * 181m / 182m, before.Accrued);

        // On 29 Feb itself: a coupon date, so zero; the next period ends 2024-08-31.
        AccruedInterestResult on = Accrued(bond, "2024-02-29");
        Assert.Equal(0m, on.Accrued);
        Assert.Equal(D("2024-08-31"), on.NextCouponDate);

        // 2024-03-01: 1 day of 2024-02-29 -> 2024-08-31 = 184 days (31 + 30 + 31 + 30 + 31 + 31).
        Near(2.125m * 1m / 184m, Accrued(bond, "2024-03-01").Accrued);
    }

    [Fact]
    public void ZeroCouponBond_HasNoAccrued()
    {
        var zero = new BondTerms(D("2025-11-15"), D("2035-11-15"), 0m, 100m, "UST");
        AccruedInterestResult r = Accrued(zero, "2026-01-15");
        Assert.Equal(0m, r.Accrued);
        Assert.Equal(0m, r.CouponAmount);
        Assert.Equal(61, r.AccruedDays);
    }

    [Fact]
    public void AccruedOverAPeriod_NeverExceedsTheCoupon()
    {
        // Property: in every regular period, accrued rises from 0 towards (but below) the coupon, never decreasing.
        CouponSchedule schedule = ScheduleBuilder.Build(Ust, 2, true, WeekendsOnly(), BusinessDayConvention.Following);
        foreach (CouponPeriod p in schedule.Periods.Take(4))
        {
            decimal previous = -1m;
            for (DateOnly d = p.AccrualStart; d < p.AccrualEnd; d = d.AddDays(1))
            {
                decimal a = AccruedInterest.Calculate(Ust, schedule, Icma, 2, d).Accrued;
                Assert.True(a > previous && a < 2.125m, $"{d:yyyy-MM-dd}: {a}");
                previous = a;
            }
        }
    }
}
