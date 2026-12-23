# 0003. `decimal` throughout, with custom decimal math

- Status: Accepted
- Date: 2026-12-23

## Context

The user decided to use exact decimals: C# `decimal` (128-bit, 28-29 significant digits, base 10, range about +/-7.9e28). This makes inputs such as a 4.15 % coupon or a price of 99.53125 exact, makes cash amounts exact to the cent, and makes results identical on every platform.

Two sharp edges follow:

1. **The BCL has no `decimal` `Pow`, `Exp` or `Log`.** `Math.Pow` and friends take `double` only. Bond discounting needs fractional exponents: the street-convention price of a bond settling between coupon dates discounts each cash flow by `(1 + y/f)^(k + w)`, where `w` is the fraction of the current coupon period remaining (US Treasury formula, 31 CFR 356 Appendix B, has exactly this `r/s` exponent). Integer powers are easy; the fractional part is not.
2. **"Exact" is only true for inputs and cash amounts.** Discount factors, yields and durations are irrational in general; in `decimal` they are deterministic 28-digit approximations. Division also rounds (1/3, or ACT/ACT fractions like 47/181).

## Options considered

| Option | Pros | Cons |
|---|---|---|
| **A. `decimal` everywhere, own `DecimalMath` (integer power + Exp/Ln series)** | Honours the decision fully; deterministic; higher precision than `double` (about 28 vs 15-16 digits); no dependency | We own and must test the transcendental functions; slower than `double` |
| B. `decimal` everywhere, third-party decimal math package (for example `DecimalEx`) | Less code to write | External dependency for the most correctness-critical routine; still needs our own tests; maintenance risk |
| C. Hybrid: `decimal` for inputs, cash amounts and output; `double` inside the solver and discounting | Fast; standard practice in many libraries | Contradicts the user's decision; conversions at boundaries introduce representation error; recorded here as the fallback if performance ever demands it |

## Decision

**Option A.**

- **`DecimalMath`** in `BondCalc.Core/Math`:
  - `PowInt(x, n)`: square-and-multiply. Used for whole periods.
  - `Ln(x)`: `2 * atanh((x - 1) / (x + 1))` series, which converges very fast for `x` near 1 (discount bases are about 1.00 to 1.10).
  - `Exp(x)`: range reduction then Taylor series.
  - `Pow(x, y)` = `PowInt(x, floor(y)) * Exp(frac(y) * Ln(x))`, so only the fractional part goes through series math.
  - Target relative accuracy 1e-24; tested against `Math.Exp/Log` (to about 1e-14, the limit of `double`) and against identities (`Exp(Ln(x)) == x`, `Pow(x, a + b) == Pow(x, a) * Pow(x, b)`) to 1e-24.
- **Yield solver** (`NewtonBrentSolver`) works in `decimal`: Newton-Raphson with the analytic derivative, falling back to Brent within a bracket (for example yield in [-0.5, 1.0] as a fraction); tolerance 1e-12 on yield; at most 100 iterations; returns diagnostics (method, iterations, residual, converged). Non-convergence is a typed result, mapped to HTTP 422, never an exception escaping as 500.
- **Input range guards** to prevent `decimal` overflow and nonsense: yield must satisfy `1 + y/f > 0` and lie in a supported range (initially -50 % to 100 %); maturity at most 100 years from settlement. Violations return 422 `input-out-of-range`.
- **Rounding.** The core never rounds intermediate values. The API rounds output per the market profile's `RoundingRules`. Every call to `decimal.Round` passes an explicit `MidpointRounding`, because the default is banker's rounding (`ToEven`), which differs from the half-up rounding most published market figures use. Cash amounts for a given face value are rounded to the currency's minor unit only when presented as cash.
- **JSON.** Decimals are written as JSON numbers with their exact decimal digits (System.Text.Json does this for `decimal`), and accepted as numbers or strings. Document that JavaScript clients parsing JSON numbers into `double` will lose digits beyond about 15-16; such clients should request or send strings if they need them.
- **Benchmark early.** `BondCalc.Benchmarks` (BenchmarkDotNet) measures yield-from-price for a 30-year semiannual bond in the first iteration, so the cost is known, not guessed.

## Consequences

- **Precision:** better than `double` for every quantity, but goldens from QuantLib (`double`) can only be checked to about 1e-10 relative; that is the comparison ceiling, not our accuracy.
- **Performance:** `decimal` arithmetic is implemented in software and is typically an order of magnitude or more slower than `double`, and each fractional power costs a few dozen series terms. For on-demand single calculations this is irrelevant (a 30-year bond has 60 cash flows and Newton usually converges in a handful of iterations). It matters only for batch revaluation of large portfolios, which is not in scope. If it becomes a need, add a `double`-based `IBondPricer` (Option C) behind the same interface, validated against the decimal one.
- **Ownership:** `DecimalMath` is now critical code and needs the most thorough tests in the repository.
- **Wording:** documentation should say "decimal arithmetic" rather than "exact" for derived figures, to avoid implying that yields or durations are exact.
