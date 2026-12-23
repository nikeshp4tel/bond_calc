using BondCalc.Core.Instruments;

namespace BondCalc.Core.Dates;

/// <summary>
/// Builds coupon schedules backward from maturity (or from the penultimate coupon date), applying the
/// end-of-month rule, with optional odd first and last periods (docs/design/pseudocode.md section 2).
/// </summary>
public static class ScheduleBuilder
{
    private static readonly int[] SupportedFrequencies = [1, 2, 4, 12];

    /// <param name="bond">Bond terms.</param>
    /// <param name="frequency">Coupons per year: 1, 2, 4 or 12.</param>
    /// <param name="endOfMonth">Month-end coupon dates stay at month end when rolling.</param>
    /// <param name="calendar">Calendar for payment dates.</param>
    /// <param name="paymentAdjustment">Business-day convention for payment dates.</param>
    /// <exception cref="ArgumentException">The terms are inconsistent (dates out of order, unsupported frequency).</exception>
    public static CouponSchedule Build(
        BondTerms bond, int frequency, bool endOfMonth, IBusinessCalendar calendar, BusinessDayConvention paymentAdjustment)
    {
        ArgumentNullException.ThrowIfNull(bond);
        ArgumentNullException.ThrowIfNull(calendar);
        if (Array.IndexOf(SupportedFrequencies, frequency) < 0)
        {
            throw new ArgumentException($"Coupon frequency {frequency} is not supported (1, 2, 4 or 12).", nameof(frequency));
        }

        int step = 12 / frequency;
        DateOnly start = bond.AccrualStartDate;
        DateOnly maturity = bond.MaturityDate;
        DateOnly? first = bond.FirstCouponDate;
        DateOnly? penultimate = bond.PenultimateCouponDate;
        Validate(start, maturity, first, penultimate);

        // Coupon dates after the accrual start, descending, then reversed.
        List<DateOnly> dates = [maturity];
        DateOnly anchor = penultimate ?? maturity;
        if (penultimate is { } p)
        {
            dates.Add(p);
        }

        // Each date is computed from the anchor (not from the previous date) so clamped days do not drift.
        // A first coupon on the anchor itself (a single-coupon bond) needs no backward roll.
        for (int k = 1; first != anchor; k++)
        {
            DateOnly d = DateRules.AddMonths(anchor, -k * step, endOfMonth);
            if (first is { } f && d <= f)
            {
                if (d != f)
                {
                    throw new ArgumentException(
                        $"First coupon date {f:yyyy-MM-dd} is not on the regular coupon cycle of {anchor:yyyy-MM-dd}.");
                }

                break;
            }

            if (d <= start)
            {
                break;
            }

            dates.Add(d);
        }

        if (first is { } firstCoupon && firstCoupon < dates[^1])
        {
            dates.Add(firstCoupon);
        }

        dates.Reverse();

        var periods = new List<CouponPeriod>(dates.Count);
        bool fellBack = false;
        DateOnly previous = start;
        for (int i = 0; i < dates.Count; i++)
        {
            DateOnly end = dates[i];
            IReadOnlyList<DateOnly> notional;
            if (i == dates.Count - 1 && penultimate is not null)
            {
                // Odd final period: regular dates forward from the penultimate coupon date.
                notional = NotionalForward(previous, end, step, endOfMonth);
            }
            else if (i == 0)
            {
                // First period (possibly odd): the regular grid around it.
                notional = NotionalBackward(anchor, previous, end, step, endOfMonth);
            }
            else
            {
                notional = [previous, end];
            }

            DateOnly payment = AdjustPayment(end, calendar, paymentAdjustment, ref fellBack);
            periods.Add(new CouponPeriod(previous, end, payment, notional));
            previous = end;
        }

        return new CouponSchedule(periods, fellBack ? calendar.Coverage.To : null);
    }

    private static void Validate(DateOnly start, DateOnly maturity, DateOnly? first, DateOnly? penultimate)
    {
        if (maturity <= start)
        {
            throw new ArgumentException($"Maturity {maturity:yyyy-MM-dd} must be after the accrual start {start:yyyy-MM-dd}.");
        }

        if (first is { } f && (f <= start || f > maturity))
        {
            throw new ArgumentException($"First coupon date {f:yyyy-MM-dd} must be after the accrual start and no later than maturity.");
        }

        if (penultimate is { } p && (p <= (first ?? start) || p >= maturity))
        {
            throw new ArgumentException($"Penultimate coupon date {p:yyyy-MM-dd} must be after the first coupon date (or accrual start) and before maturity.");
        }
    }

    // Grid dates anchor - k*step (k >= 0) covering [start, end]: from the last grid date on or before start
    // to the first on or after end, ascending. The anchor is on or after end.
    private static List<DateOnly> NotionalBackward(DateOnly anchor, DateOnly start, DateOnly end, int step, bool endOfMonth)
    {
        List<DateOnly> descending = [anchor];
        for (int k = 1; descending[^1] > start; k++)
        {
            descending.Add(DateRules.AddMonths(anchor, -k * step, endOfMonth));
        }

        int firstOnOrAfterEnd = descending.FindLastIndex(d => d >= end);
        List<DateOnly> dates = descending[firstOnOrAfterEnd..];
        dates.Reverse();
        return dates;
    }

    // Regular dates stepping forward from a period's start until on or after its end (odd final period).
    private static List<DateOnly> NotionalForward(DateOnly start, DateOnly end, int step, bool endOfMonth)
    {
        List<DateOnly> dates = [start];
        for (int k = 1; dates[^1] < end; k++)
        {
            dates.Add(DateRules.AddMonths(start, k * step, endOfMonth));
        }

        return dates;
    }

    // ADR 0005: inside coverage the calendar decides; outside it, fall back to weekends only and report it.
    private static DateOnly AdjustPayment(DateOnly date, IBusinessCalendar calendar, BusinessDayConvention convention, ref bool fellBack)
    {
        bool outside = false;
        DateOnly adjusted = BusinessDayAdjustment.Adjust(date, convention, d =>
        {
            if (calendar.Coverage.Contains(d))
            {
                return calendar.IsBusinessDay(d);
            }

            outside = true;
            return !calendar.IsWeekend(d);
        });

        fellBack |= outside;
        return adjusted;
    }
}
