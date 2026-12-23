namespace BondCalc.Core.Dates;

/// <summary>The coupon periods of a bond, in date order.</summary>
/// <param name="Periods">Consecutive periods from the accrual start date to maturity.</param>
/// <param name="PaymentCalendarCoverageEnd">
/// When some payment dates fell outside the calendar's coverage and were adjusted for weekends only
/// (ADR 0005 fallback), the calendar's coverage end; otherwise null. The API turns this into a warning.
/// </param>
public sealed record CouponSchedule(IReadOnlyList<CouponPeriod> Periods, DateOnly? PaymentCalendarCoverageEnd)
{
    /// <summary>The period with AccrualStart &lt;= date &lt; AccrualEnd, or null.</summary>
    public CouponPeriod? PeriodContaining(DateOnly date)
    {
        foreach (CouponPeriod p in Periods)
        {
            if (p.Contains(date))
            {
                return p;
            }
        }

        return null;
    }
}
