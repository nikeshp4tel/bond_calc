using BondCalc.Core.Dates;
using BondCalc.Core.Instruments;

namespace BondCalc.Core.CashFlows;

/// <summary>Accrued interest at a settlement date (docs/design/pseudocode.md section 3). Unrounded.</summary>
/// <param name="Accrued">Accrued interest in the bond's face-value units.</param>
/// <param name="AccruedDays">Days from the previous coupon date to settlement under the day count.</param>
/// <param name="DayCountId">The day count used.</param>
/// <param name="PreviousCouponDate">Start of the current period (unadjusted; the dated date in the first period).</param>
/// <param name="NextCouponDate">End of the current period (unadjusted).</param>
/// <param name="NextPaymentDate">The business-day adjusted payment date of the next coupon.</param>
/// <param name="CouponAmount">
/// Coupon paid at the end of the current period. Equals the regular coupon (rate x face / frequency)
/// except in an odd period, where it is the regular coupon times the period's accrual fraction.
/// </param>
/// <param name="Period">The current coupon period.</param>
public sealed record AccruedInterestResult(
    decimal Accrued,
    int AccruedDays,
    string DayCountId,
    DateOnly PreviousCouponDate,
    DateOnly NextCouponDate,
    DateOnly NextPaymentDate,
    decimal CouponAmount,
    CouponPeriod Period);

public static class AccruedInterest
{
    /// <summary>
    /// accrued = regular coupon x dayCounter.AccrualFraction(period start, settlement).
    /// Settlement on a coupon date starts the next period, so accrued is zero.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Settlement is before the accrual start or on/after maturity.</exception>
    public static AccruedInterestResult Calculate(
        BondTerms bond, CouponSchedule schedule, IDayCounter dayCounter, int frequency, DateOnly settlement)
    {
        ArgumentNullException.ThrowIfNull(bond);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(dayCounter);

        CouponPeriod period = schedule.PeriodContaining(settlement)
            ?? throw new ArgumentOutOfRangeException(
                nameof(settlement),
                settlement,
                $"Settlement {settlement:yyyy-MM-dd} must be on or after the accrual start and before maturity.");

        decimal regularCoupon = bond.CouponRate * bond.FaceValue / frequency;
        decimal fraction = dayCounter.AccrualFraction(period.AccrualStart, settlement, period, frequency);
        decimal couponAmount = period.IsRegular
            ? regularCoupon
            : regularCoupon * dayCounter.AccrualFraction(period.AccrualStart, period.AccrualEnd, period, frequency);

        return new AccruedInterestResult(
            Accrued: regularCoupon * fraction,
            AccruedDays: dayCounter.DayCount(period.AccrualStart, settlement),
            DayCountId: dayCounter.Id,
            PreviousCouponDate: period.AccrualStart,
            NextCouponDate: period.AccrualEnd,
            NextPaymentDate: period.PaymentDate,
            CouponAmount: couponAmount,
            Period: period);
    }
}
