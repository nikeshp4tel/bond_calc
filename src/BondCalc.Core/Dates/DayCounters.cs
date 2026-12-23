namespace BondCalc.Core.Dates;

/// <summary>
/// ACT/ACT ICMA (ICMA Rule 251): actual days over actual days in the coupon period. Odd periods are split across
/// their notional regular periods, each piece contributing its days over that notional period's days.
/// </summary>
public sealed class ActualActualIcma : IDayCounter
{
    public const string Identifier = "ACT/ACT-ICMA";

    public string Id => Identifier;

    public int DayCount(DateOnly start, DateOnly end) => DateRules.ActualDays(start, end);

    public decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency)
    {
        ArgumentNullException.ThrowIfNull(period);
        DayCounters.CheckInterval(start, end, period);

        decimal fraction = 0m;
        IReadOnlyList<DateOnly> n = period.NotionalDates;
        for (int i = 0; i < n.Count - 1; i++)
        {
            DateOnly from = start > n[i] ? start : n[i];
            DateOnly to = end < n[i + 1] ? end : n[i + 1];
            if (to > from)
            {
                fraction += (decimal)DateRules.ActualDays(from, to) / DateRules.ActualDays(n[i], n[i + 1]);
            }
        }

        return fraction;
    }
}

/// <summary>
/// 30/360 US bond basis (MSRB Rule G-33; ISDA 2006 section 4.16(f) "30/360, Bond Basis"):
/// D1 = 31 becomes 30; D2 = 31 becomes 30 when D1 (after that change) is 30. No February month-end rule.
/// Days = 360 (Y2 - Y1) + 30 (M2 - M1) + (D2 - D1).
/// </summary>
public sealed class Thirty360UsBondBasis : IDayCounter
{
    public const string Identifier = "30/360-US";

    public string Id => Identifier;

    public int DayCount(DateOnly start, DateOnly end)
    {
        int d1 = start.Day;
        int d2 = end.Day;
        if (d1 == 31)
        {
            d1 = 30;
        }

        if (d2 == 31 && d1 == 30)
        {
            d2 = 30;
        }

        return (360 * (end.Year - start.Year)) + (30 * (end.Month - start.Month)) + (d2 - d1);
    }

    public decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency) =>
        DayCounters.SimpleFraction(DayCount(start, end), 360, frequency, start, end, period);
}

/// <summary>ACT/360: actual days over a 360-day year.</summary>
public sealed class Actual360 : IDayCounter
{
    public const string Identifier = "ACT/360";

    public string Id => Identifier;

    public int DayCount(DateOnly start, DateOnly end) => DateRules.ActualDays(start, end);

    public decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency) =>
        DayCounters.SimpleFraction(DayCount(start, end), 360, frequency, start, end, period);
}

/// <summary>ACT/365 Fixed: actual days over a 365-day year.</summary>
public sealed class Actual365Fixed : IDayCounter
{
    public const string Identifier = "ACT/365F";

    public string Id => Identifier;

    public int DayCount(DateOnly start, DateOnly end) => DateRules.ActualDays(start, end);

    public decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency) =>
        DayCounters.SimpleFraction(DayCount(start, end), 365, frequency, start, end, period);
}

/// <summary>Looks up day counters by id.</summary>
public static class DayCounters
{
    private static readonly Dictionary<string, IDayCounter> ById = new IDayCounter[]
    {
        new ActualActualIcma(), new Thirty360UsBondBasis(), new Actual360(), new Actual365Fixed(),
    }.ToDictionary(dc => dc.Id, StringComparer.Ordinal);

    /// <summary>The supported ids.</summary>
    public static IReadOnlyCollection<string> Ids => ById.Keys;

    /// <exception cref="ArgumentException">The id is not supported.</exception>
    public static IDayCounter Get(string id) =>
        ById.TryGetValue(id, out IDayCounter? dc) ? dc : throw new ArgumentException($"Unknown day count '{id}'.", nameof(id));

    internal static decimal SimpleFraction(int days, int daysPerYear, int frequency, DateOnly start, DateOnly end, CouponPeriod period)
    {
        ArgumentNullException.ThrowIfNull(period);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frequency);
        CheckInterval(start, end, period);

        // Fraction of a year times coupons per year = fraction of one regular coupon.
        return (decimal)days * frequency / daysPerYear;
    }

    internal static void CheckInterval(DateOnly start, DateOnly end, CouponPeriod period)
    {
        if (start > end || start < period.AccrualStart || end > period.AccrualEnd)
        {
            throw new ArgumentOutOfRangeException(
                nameof(end),
                $"Interval {start:yyyy-MM-dd}..{end:yyyy-MM-dd} is not within period {period.AccrualStart:yyyy-MM-dd}..{period.AccrualEnd:yyyy-MM-dd}.");
        }
    }
}
