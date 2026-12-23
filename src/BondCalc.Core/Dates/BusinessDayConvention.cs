namespace BondCalc.Core.Dates;

/// <summary>How a date that is not a business day is moved to one.</summary>
public enum BusinessDayConvention
{
    /// <summary>Leave the date as it is.</summary>
    Unadjusted,

    /// <summary>The next business day.</summary>
    Following,

    /// <summary>The next business day, unless that is in the next month; then the previous business day.</summary>
    ModifiedFollowing,

    /// <summary>The previous business day.</summary>
    Preceding,
}
