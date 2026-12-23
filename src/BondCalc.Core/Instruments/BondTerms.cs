namespace BondCalc.Core.Instruments;

/// <summary>
/// Terms of a fixed-coupon bullet (or zero-coupon) bond, as passed in each request.
/// </summary>
/// <param name="CouponRate">Annual coupon as a fraction (0.0425 for 4.25 %); 0 for a zero-coupon bond.</param>
/// <param name="FaceValue">Face (par) amount; accrued and coupons are in the same units.</param>
/// <param name="DatedDate">Interest accrues from this date when given; otherwise from <paramref name="IssueDate"/>.</param>
/// <param name="FirstCouponDate">First coupon date when the first period is odd (short or long).</param>
/// <param name="PenultimateCouponDate">Last coupon date before maturity when the final period is odd.</param>
public sealed record BondTerms(
    DateOnly IssueDate,
    DateOnly MaturityDate,
    decimal CouponRate,
    decimal FaceValue,
    string MarketProfileId,
    DateOnly? DatedDate = null,
    DateOnly? FirstCouponDate = null,
    DateOnly? PenultimateCouponDate = null)
{
    /// <summary>The date interest starts to accrue: the dated date if given, else the issue date.</summary>
    public DateOnly AccrualStartDate => DatedDate ?? IssueDate;
}
