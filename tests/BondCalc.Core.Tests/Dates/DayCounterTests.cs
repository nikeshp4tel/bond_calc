using BondCalc.Core.Dates;
using static BondCalc.Core.Tests.TestData;

namespace BondCalc.Core.Tests.Dates;

public class DayCounterTests
{
    private static CouponPeriod Regular(string start, string end) => new(D(start), D(end), D(end), [D(start), D(end)]);

    // 30/360 US bond basis worked by hand: 360*(Y2-Y1) + 30*(M2-M1) + (D2-D1) after the D1/D2 = 31 rules.
    [Theory]
    [InlineData("2026-01-15", "2026-07-15", 180)]  // whole half year
    [InlineData("2026-01-15", "2026-03-31", 76)]   // D2 = 31 kept because D1 = 15: 60 + 16
    [InlineData("2026-01-31", "2026-03-31", 60)]   // D1 31 -> 30, then D2 31 -> 30: 60 + 0
    [InlineData("2026-01-30", "2026-03-31", 60)]   // D1 = 30, so D2 31 -> 30
    [InlineData("2026-03-30", "2026-03-31", 0)]    // D1 = 30, D2 -> 30
    [InlineData("2026-02-28", "2026-03-01", 3)]    // no February rule in bond basis: 30 + (1 - 28)
    [InlineData("2024-02-29", "2024-08-31", 182)]  // D1 = 29, D2 = 31 kept: 180 + 2 (SIA/QuantLib "USA" would give 180)
    [InlineData("2025-12-15", "2026-02-15", 60)]   // year boundary: 360 - 330 + 0
    public void Thirty360UsBondBasis_DayCount(string start, string end, int expected) =>
        Assert.Equal(expected, new Thirty360UsBondBasis().DayCount(D(start), D(end)));

    [Fact]
    public void Thirty360_AccrualFraction_IsDaysOver180ForSemiannual()
    {
        var dc = new Thirty360UsBondBasis();
        CouponPeriod period = Regular("2026-01-15", "2026-07-15");
        Assert.Equal(76m / 180m, dc.AccrualFraction(D("2026-01-15"), D("2026-03-31"), period, 2));
        Assert.Equal(1m, dc.AccrualFraction(D("2026-01-15"), D("2026-07-15"), period, 2));
    }

    [Fact]
    public void ActActIcma_RegularPeriod_IsActualOverActual()
    {
        var dc = new ActualActualIcma();
        CouponPeriod period = Regular("2025-11-15", "2026-05-15"); // 181 days
        Assert.Equal(61, dc.DayCount(D("2025-11-15"), D("2026-01-15")));
        Assert.Equal(61m / 181m, dc.AccrualFraction(D("2025-11-15"), D("2026-01-15"), period, 2));
        Assert.Equal(1m, dc.AccrualFraction(D("2025-11-15"), D("2026-05-15"), period, 2));
        Assert.Equal(0m, dc.AccrualFraction(D("2025-11-15"), D("2025-11-15"), period, 2));
    }

    [Fact]
    public void ActActIcma_LongOddPeriod_SplitsAcrossNotionalPeriods()
    {
        // Long first period 2025-10-01 -> 2026-05-15 with notional periods
        // 2025-05-15 -> 2025-11-15 (184 days) and 2025-11-15 -> 2026-05-15 (181 days).
        var dc = new ActualActualIcma();
        var period = new CouponPeriod(D("2025-10-01"), D("2026-05-15"), D("2026-05-15"), [D("2025-05-15"), D("2025-11-15"), D("2026-05-15")]);

        // 2025-10-01 -> 2025-11-15 is 45 days of 184, then 2025-11-15 -> 2026-01-15 is 61 days of 181.
        Assert.Equal((45m / 184m) + (61m / 181m), dc.AccrualFraction(D("2025-10-01"), D("2026-01-15"), period, 2));
        // Whole period: 45/184 + 1.
        Assert.Equal((45m / 184m) + 1m, dc.AccrualFraction(D("2025-10-01"), D("2026-05-15"), period, 2));
    }

    [Fact]
    public void Actual360_And_Actual365Fixed()
    {
        CouponPeriod period = Regular("2026-01-15", "2026-07-15");
        // 2026-01-15 -> 2026-03-15 is 31 + 28 = 59 actual days; semiannual coupon fraction = days * 2 / basis.
        Assert.Equal(59, new Actual360().DayCount(D("2026-01-15"), D("2026-03-15")));
        Assert.Equal(59m * 2m / 360m, new Actual360().AccrualFraction(D("2026-01-15"), D("2026-03-15"), period, 2));
        Assert.Equal(59m * 2m / 365m, new Actual365Fixed().AccrualFraction(D("2026-01-15"), D("2026-03-15"), period, 2));
    }

    [Fact]
    public void AccrualFraction_OutsidePeriod_Throws()
    {
        CouponPeriod period = Regular("2026-01-15", "2026-07-15");
        Assert.Throws<ArgumentOutOfRangeException>(() => new ActualActualIcma().AccrualFraction(D("2026-01-14"), D("2026-02-01"), period, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Thirty360UsBondBasis().AccrualFraction(D("2026-01-15"), D("2026-07-16"), period, 2));
    }

    [Theory]
    [InlineData("ACT/ACT-ICMA", typeof(ActualActualIcma))]
    [InlineData("30/360-US", typeof(Thirty360UsBondBasis))]
    [InlineData("ACT/360", typeof(Actual360))]
    [InlineData("ACT/365F", typeof(Actual365Fixed))]
    public void Registry_FindsById(string id, Type expected) => Assert.IsType(expected, DayCounters.Get(id));

    [Fact]
    public void Registry_UnknownId_Throws() => Assert.Throws<ArgumentException>(() => DayCounters.Get("ACT/ACT-ISDA"));
}
