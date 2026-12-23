namespace BondCalc.Core.Dates;

/// <summary>Business-day conventions applied to any "is business day" predicate.</summary>
public static class BusinessDayAdjustment
{
    // A calendar with no business day in a fortnight is malformed; stop rather than loop.
    private const int MaxRollDays = 14;

    public static DateOnly Adjust(DateOnly date, BusinessDayConvention convention, Func<DateOnly, bool> isBusinessDay)
    {
        ArgumentNullException.ThrowIfNull(isBusinessDay);
        switch (convention)
        {
            case BusinessDayConvention.Unadjusted:
                return date;
            case BusinessDayConvention.Following:
                return Roll(date, 1, isBusinessDay);
            case BusinessDayConvention.Preceding:
                return Roll(date, -1, isBusinessDay);
            case BusinessDayConvention.ModifiedFollowing:
                DateOnly following = Roll(date, 1, isBusinessDay);
                return following.Month == date.Month ? following : Roll(date, -1, isBusinessDay);
            default:
                throw new ArgumentOutOfRangeException(nameof(convention), convention, "Unknown business-day convention.");
        }
    }

    private static DateOnly Roll(DateOnly date, int direction, Func<DateOnly, bool> isBusinessDay)
    {
        DateOnly d = date;
        for (int i = 0; i <= MaxRollDays; i++)
        {
            if (isBusinessDay(d))
            {
                return d;
            }

            d = d.AddDays(direction);
        }

        throw new InvalidOperationException($"No business day within {MaxRollDays} days of {date:yyyy-MM-dd}.");
    }
}
