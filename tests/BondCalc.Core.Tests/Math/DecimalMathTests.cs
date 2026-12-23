using BondCalc.Core.Math;

namespace BondCalc.Core.Tests.Math;

/// <summary>
/// Expected constants are standard mathematical constants (ln 2, ln 10, e, 1/e, sqrt 2, sqrt 3, cube root of 2),
/// quoted to more digits than decimal holds and then parsed, so decimal rounds them once.
/// </summary>
public class DecimalMathTests
{
    private const decimal Tight = 1e-25m;      // ADR 0003 target is 1e-24 relative
    private const decimal DoubleLimit = 1e-14m; // agreement with System.Math (double) is limited to ~1e-15

    private static void AssertRelative(decimal expected, decimal actual, decimal tolerance)
    {
        decimal error = expected == 0m ? System.Math.Abs(actual) : System.Math.Abs((actual - expected) / expected);
        Assert.True(error <= tolerance, $"expected {expected}, actual {actual}, relative error {error} > {tolerance}");
    }

    private static decimal Parse(string s) => decimal.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2", 10, "1024")]
    [InlineData("1.5", 3, "3.375")]
    [InlineData("1.02", 2, "1.0404")]
    [InlineData("-3", 3, "-27")]
    [InlineData("7", 0, "1")]
    [InlineData("0", 5, "0")]
    [InlineData("2", -2, "0.25")]
    [InlineData("1.25", -1, "0.8")]
    public void PowInt_IsExactForTerminatingResults(string x, int n, string expected)
    {
        Assert.Equal(Parse(expected), DecimalMath.PowInt(Parse(x), n));
    }

    [Fact]
    public void PowInt_MatchesRepeatedMultiplication()
    {
        decimal x = 1.0215m;
        decimal product = 1m;
        for (int n = 1; n <= 60; n++)
        {
            product *= x;
            AssertRelative(product, DecimalMath.PowInt(x, n), 1e-26m);
        }
    }

    [Fact]
    public void PowInt_ZeroToNegativePower_Throws()
    {
        Assert.Throws<DivideByZeroException>(() => DecimalMath.PowInt(0m, -1));
    }

    [Theory]
    [InlineData("2", "0.693147180559945309417232121458176568")]
    [InlineData("10", "2.302585092994045684017991454684364208")]
    [InlineData("0.5", "-0.693147180559945309417232121458176568")]
    [InlineData("1024", "6.931471805599453094172321214581765681")]
    public void Ln_MatchesKnownConstants(string x, string expected)
    {
        AssertRelative(Parse(expected), DecimalMath.Ln(Parse(x)), Tight);
    }

    [Fact]
    public void Ln_OfE_IsOne()
    {
        AssertRelative(1m, DecimalMath.Ln(DecimalMath.E), Tight);
    }

    [Fact]
    public void Ln_OfOne_IsExactlyZero()
    {
        Assert.Equal(0m, DecimalMath.Ln(1m));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void Ln_OfNonPositive_Throws(string x)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Ln(Parse(x)));
    }

    [Theory]
    [InlineData("1", "2.718281828459045235360287471352662498")]
    [InlineData("-1", "0.367879441171442321595523770161460867")]
    [InlineData("0.693147180559945309417232121458176568", "2")]
    [InlineData("2.302585092994045684017991454684364208", "10")]
    public void Exp_MatchesKnownConstants(string x, string expected)
    {
        AssertRelative(Parse(expected), DecimalMath.Exp(Parse(x)), Tight);
    }

    [Fact]
    public void Exp_OfZero_IsExactlyOne()
    {
        Assert.Equal(1m, DecimalMath.Exp(0m));
    }

    [Fact]
    public void Exp_AboveDecimalRange_Throws()
    {
        Assert.Throws<OverflowException>(() => DecimalMath.Exp(67m));
    }

    [Fact]
    public void Exp_FarBelowRange_IsZero()
    {
        Assert.Equal(0m, DecimalMath.Exp(-100m));
    }

    [Theory]
    [InlineData("2", "0.5", "1.414213562373095048801688724209698079")]
    [InlineData("3", "0.5", "1.732050807568877293527446341505872367")]
    [InlineData("2", "0.333333333333333333333333333333", "1.259921049894873164767210607278228351")]
    [InlineData("2", "-0.5", "0.707106781186547524400844362104849039")]
    [InlineData("4", "1.5", "8")]
    [InlineData("1.21", "0.5", "1.1")]
    public void Pow_MatchesKnownValues(string x, string t, string expected)
    {
        AssertRelative(Parse(expected), DecimalMath.Pow(Parse(x), Parse(t)), Tight);
    }

    [Fact]
    public void Pow_WithIntegerExponent_EqualsPowInt()
    {
        Assert.Equal(DecimalMath.PowInt(1.0215m, 7), DecimalMath.Pow(1.0215m, 7m));
        Assert.Equal(DecimalMath.PowInt(1.0215m, -7), DecimalMath.Pow(1.0215m, -7m));
    }

    [Fact]
    public void Pow_EdgeCases()
    {
        Assert.Equal(1m, DecimalMath.Pow(0m, 0m));
        Assert.Equal(0m, DecimalMath.Pow(0m, 2.5m));
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Pow(0m, -1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Pow(-2m, 0.5m));
    }

    public static TheoryData<decimal> Bases() => new()
    {
        0.0001m, 0.05m, 0.5m, 0.9m, 0.999m, 1.000001m, 1.0001m, 1.01m, 1.02155m, 1.05m, 1.1m, 1.5m, 2m, 3.7m, 10m, 123.456m, 1e12m,
    };

    [Theory]
    [MemberData(nameof(Bases))]
    public void ExpOfLn_RoundTrips(decimal x)
    {
        AssertRelative(x, DecimalMath.Exp(DecimalMath.Ln(x)), 1e-24m);
    }

    [Theory]
    [MemberData(nameof(Bases))]
    public void Ln_AgreesWithDouble(decimal x)
    {
        decimal reference = (decimal)System.Math.Log((double)x);
        decimal actual = DecimalMath.Ln(x);
        // Compare absolutely near x = 1 (ln x ~ 0), relatively elsewhere.
        decimal error = System.Math.Abs(actual - reference) / System.Math.Max(1m, System.Math.Abs(reference));
        Assert.True(error <= DoubleLimit, $"x={x}: {actual} vs {reference}");
    }

    [Theory]
    [InlineData(-20.5)]
    [InlineData(-1.3)]
    [InlineData(-0.01)]
    [InlineData(0.0004)]
    [InlineData(0.25)]
    [InlineData(0.9999)]
    [InlineData(3.75)]
    [InlineData(40.1)]
    public void Exp_AgreesWithDouble(double x)
    {
        AssertRelative((decimal)System.Math.Exp(x), DecimalMath.Exp((decimal)x), DoubleLimit);
    }

    [Theory]
    [InlineData(1.0215, 0.3, 0.45)]
    [InlineData(1.0215, 0.73, 12.0)]
    [InlineData(1.05, -0.4, -5.6)]
    [InlineData(0.97, 1.25, 2.5)]
    public void Pow_AddsExponents(double x, double a, double b)
    {
        decimal dx = (decimal)x, da = (decimal)a, db = (decimal)b;
        AssertRelative(DecimalMath.Pow(dx, da + db), DecimalMath.Pow(dx, da) * DecimalMath.Pow(dx, db), 1e-24m);
    }

    [Theory]
    [InlineData(1.0215)]
    [InlineData(1.000125)]
    [InlineData(1.6)]
    public void Pow_HalfSquaredIsIdentity(double x)
    {
        decimal dx = (decimal)x;
        decimal root = DecimalMath.Pow(dx, 0.5m);
        AssertRelative(dx, root * root, 1e-26m);
    }

    [Fact]
    public void Ln_OfProduct_IsSumOfLns()
    {
        decimal a = 1.0215m, b = 0.987654321m;
        AssertRelative(DecimalMath.Ln(a) + DecimalMath.Ln(b), DecimalMath.Ln(a * b), 1e-24m);
    }
}
