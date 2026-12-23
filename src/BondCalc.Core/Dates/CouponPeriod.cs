namespace BondCalc.Core.Dates;

/// <summary>
/// One coupon period of a schedule. Accrual uses the unadjusted dates (US street convention);
/// <see cref="PaymentDate"/> is the business-day adjusted date the coupon is paid.
/// </summary>
/// <param name="AccrualStart">Unadjusted start (the dated date for the first period).</param>
/// <param name="AccrualEnd">Unadjusted end, the coupon date.</param>
/// <param name="PaymentDate">AccrualEnd adjusted by the profile's payment convention.</param>
/// <param name="NotionalDates">
/// The regular (quasi-coupon) dates that cover the period, ascending, from the last regular date on or before
/// <see cref="AccrualStart"/> to the first on or after <see cref="AccrualEnd"/>. A regular period has exactly
/// [AccrualStart, AccrualEnd]; an odd period has notional dates that differ from its accrual dates, and a long
/// odd period spans more than one notional period. ACT/ACT ICMA splits accrual across these.
/// </param>
public sealed record CouponPeriod(
    DateOnly AccrualStart,
    DateOnly AccrualEnd,
    DateOnly PaymentDate,
    IReadOnlyList<DateOnly> NotionalDates)
{
    /// <summary>True when the accrual dates are one regular coupon period.</summary>
    public bool IsRegular =>
        NotionalDates.Count == 2 && NotionalDates[0] == AccrualStart && NotionalDates[1] == AccrualEnd;

    /// <summary>True when <paramref name="date"/> lies in [AccrualStart, AccrualEnd).</summary>
    public bool Contains(DateOnly date) => date >= AccrualStart && date < AccrualEnd;
}
