namespace BondCalc.Core.Math;

/// <summary>
/// Transcendental functions in <see cref="decimal"/> arithmetic (ADR 0003).
/// The BCL only offers <c>double</c> versions; these keep the whole calculation path in decimal.
/// Results are deterministic approximations with about 27-28 significant digits; nothing here rounds
/// to a business precision (the API edge does that).
/// </summary>
public static class DecimalMath
{
    /// <summary>ln 2 to the full precision of <see cref="decimal"/>.</summary>
    public const decimal Ln2 = 0.6931471805599453094172321215m;

    /// <summary>Euler's number e to the full precision of <see cref="decimal"/>.</summary>
    public const decimal E = 2.7182818284590452353602874714m;

    /// <summary>sqrt(2), used as the upper bound of the range reduction in <see cref="Ln"/>.</summary>
    private const decimal Sqrt2 = 1.4142135623730950488016887242m;

    /// <summary>1 / sqrt(2), the lower bound of the range reduction in <see cref="Ln"/>.</summary>
    private const decimal InvSqrt2 = 0.7071067811865475244008443621m;

    private const int MaxSeriesTerms = 200;

    /// <summary>
    /// x raised to an integer power by square-and-multiply. Negative exponents return 1 / x^|n|.
    /// </summary>
    /// <exception cref="DivideByZeroException">x is zero and n is negative.</exception>
    public static decimal PowInt(decimal x, int n)
    {
        if (n == 0)
        {
            return 1m;
        }

        if (n < 0)
        {
            // Avoid negating int.MinValue.
            return 1m / (PowInt(x, -(n + 1)) * x);
        }

        decimal result = 1m;
        decimal b = x;
        int e = n;
        while (true)
        {
            if ((e & 1) == 1)
            {
                result *= b;
            }

            e >>= 1;
            if (e == 0)
            {
                return result;
            }

            b *= b;
        }
    }

    /// <summary>
    /// Natural logarithm. Range reduction x = m * 2^k with m in [1/sqrt2, sqrt2], then
    /// ln m = 2 * atanh((m - 1) / (m + 1)) by its odd power series.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">x is not positive.</exception>
    public static decimal Ln(decimal x)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(x);

        if (x == 1m)
        {
            return 0m;
        }

        // Range reduction. Values near 1 (discount bases 1.00 to 1.10) need no reduction, so they keep
        // full relative precision. Halving and doubling are exact in decimal while digits remain.
        int k = 0;
        decimal m = x;
        while (m > Sqrt2)
        {
            m /= 2m;
            k++;
        }

        while (m < InvSqrt2)
        {
            m *= 2m;
            k--;
        }

        // atanh series: z + z^3/3 + z^5/5 + ...; |z| <= 0.172, so each term shrinks by z^2 <= 0.0295.
        decimal z = (m - 1m) / (m + 1m);
        decimal z2 = z * z;
        decimal power = z;
        decimal sum = z;
        for (int i = 1; i < MaxSeriesTerms; i++)
        {
            power *= z2;
            decimal term = power / (2 * i + 1);
            if (term == 0m)
            {
                break;
            }

            decimal next = sum + term;
            if (next == sum)
            {
                break;
            }

            sum = next;
        }

        return (2m * sum) + (k * Ln2);
    }

    /// <summary>
    /// e^x. Range reduction x = n + r with n an integer and |r| &lt; 1:
    /// e^x = e^n * e^r, with e^n by <see cref="PowInt"/> and e^r by its Taylor series.
    /// </summary>
    /// <exception cref="OverflowException">The result exceeds the range of decimal (x above about 66.5).</exception>
    public static decimal Exp(decimal x)
    {
        if (x == 0m)
        {
            return 1m;
        }

        if (x < 0m)
        {
            // Below about -66 the result is smaller than decimal can represent.
            if (x < -66m)
            {
                return 0m;
            }

            return 1m / Exp(-x);
        }

        if (x > 66.5m)
        {
            throw new OverflowException($"Exp({x}) exceeds the range of decimal.");
        }

        decimal whole = decimal.Truncate(x);
        decimal r = x - whole;

        // Taylor series for e^r, 0 <= r < 1: terms fall below 1e-28 by about the 27th term.
        decimal sum = 1m;
        decimal term = 1m;
        for (int i = 1; i < MaxSeriesTerms; i++)
        {
            term = term * r / i;
            if (term == 0m)
            {
                break;
            }

            decimal next = sum + term;
            if (next == sum)
            {
                break;
            }

            sum = next;
        }

        return whole == 0m ? sum : PowInt(E, (int)whole) * sum;
    }

    /// <summary>
    /// x^t for x &gt; 0 and any decimal t: PowInt(x, floor(t)) * Exp(frac(t) * Ln(x)),
    /// so only the fractional part of the exponent goes through series arithmetic.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">x is negative, or x is zero and t is not positive.</exception>
    public static decimal Pow(decimal x, decimal t)
    {
        if (t == 0m)
        {
            return 1m;
        }

        if (x == 0m)
        {
            if (t > 0m)
            {
                return 0m;
            }

            throw new ArgumentOutOfRangeException(nameof(t), t, "0 raised to a non-positive power is undefined.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(x);

        decimal whole = decimal.Floor(t);
        decimal frac = t - whole;
        if (whole < int.MinValue || whole > int.MaxValue)
        {
            throw new OverflowException($"Exponent {t} is out of range.");
        }

        decimal integerPart = PowInt(x, (int)whole);
        return frac == 0m ? integerPart : integerPart * Exp(frac * Ln(x));
    }
}
