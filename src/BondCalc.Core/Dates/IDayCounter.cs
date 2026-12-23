namespace BondCalc.Core.Dates;

/// <summary>A day-count convention.</summary>
public interface IDayCounter
{
    /// <summary>Stable identifier used in market profiles and responses, e.g. <c>ACT/ACT-ICMA</c>.</summary>
    string Id { get; }

    /// <summary>Days from <paramref name="start"/> to <paramref name="end"/> under this convention.</summary>
    int DayCount(DateOnly start, DateOnly end);

    /// <summary>
    /// The fraction of one regular coupon that accrues from <paramref name="start"/> to <paramref name="end"/>,
    /// both within <paramref name="period"/> (accrued = regular coupon x fraction). For a full regular period
    /// this is 1 under ACT/ACT ICMA; for odd periods it can be below or above 1.
    /// </summary>
    /// <param name="frequency">Coupons per year (2 for semiannual).</param>
    decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency);
}
