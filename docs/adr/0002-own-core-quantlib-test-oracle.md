# 0002. Own analytics core, QuantLib as test oracle via offline JSON fixtures

- Status: Accepted
- Date: 2026-12-23

## Context

The user chose "Option C": write our own analytics core, use QuantLib only as a trusted reference for testing, and keep an `IBondPricer` abstraction so a more capable pricer (for callables and OAS) can be plugged in later.

With the move to .NET ([ADR 0001](0001-dotnet-10-rest-api.md)) we must decide concretely **how QuantLib-derived golden values reach C# tests**. QuantLib is C++; its maintained bindings are Python (SWIG). There is no officially maintained .NET binding.

## Options considered

| Option | How | Pros | Cons |
|---|---|---|---|
| **A. Offline QuantLib-Python generator, committed JSON fixtures** | `tools/golden/generate.py` with a pinned `QuantLib` version reads `cases.yaml`, writes `tests/BondCalc.Golden.Tests/fixtures/quantlib/*.json`; fixtures are committed and reviewed | Uses the real QuantLib; CI needs only the .NET SDK; fixtures are reviewable diffs; generation is reproducible from the pinned version | Requires Python when adding or regenerating cases; fixtures can drift from the generator if someone hand-edits them |
| B. QLNet (community C# port of QuantLib) referenced from the test project | Compute expected values in-process in tests | No second language; easy to add cases | A port, not QuantLib: lags upstream and may differ in edge cases; if our code and QLNet share a bug pattern we learn nothing; adds a large test dependency |
| C. Run QuantLib-Python live in CI | CI job installs Python + QuantLib and compares | Always fresh | Slower, more fragile CI; two toolchains in every build; no gain over A since QuantLib output for fixed inputs is stable |

## Decision

**Option A**, plus hand-transcribed published examples.

1. **QuantLib fixtures (primary oracle).**
   - `tools/golden/requirements.txt` pins an exact `QuantLib` version; the version is written into every fixture file.
   - `cases.yaml` describes bonds by terms and market profile (UST: ACT/ACT ICMA semiannual; US corporate: 30/360 US semiannual), settlement dates, and either a yield or a price.
   - The generator writes, per case: inputs, clean price, dirty price, accrued interest, yield, modified and Macaulay duration, convexity, and the cash-flow schedule.
   - Values are written as **strings with 15 significant digits** (QuantLib works in `double`, so more digits would be noise).
   - Fixture files carry a header: generator version, QuantLib version, generation date, and "do not edit by hand".
2. **Published examples (independent oracle).** US Treasury worked examples (for example the formulas and examples in 31 CFR Part 356, Appendix B) transcribed by hand into `fixtures/treasury/*.json`, with a citation per case. These catch cases where our code and QuantLib agree with each other but not with the market rule. Bloomberg YAS screenshots, if the user can provide them, go in the same way.
3. **Tolerances** in `BondCalc.Golden.Tests`: price and accrued 1e-9 per 100 face; yield 1e-10 (as a fraction); durations 1e-8. The user-facing requirement is 1e-6 in price; the tighter internal bar gives early warning.
4. **Convention mapping is explicit.** Each case states which QuantLib settings were used (day counter, compounding, frequency, calendar, business-day convention, settlement days). Where QuantLib's yield convention differs from the street convention we implement (notably money-market treatment of the final coupon period), the case is marked and compared against the Treasury examples instead.
5. **Pricer seam.** `IBondPricer` in `BondCalc.Core`; the first implementation is `StreetConventionPricer`. A future `LatticePricer` (own short-rate model) or an out-of-process QuantLib service for callables/OAS implements the same interface.

## Consequences

- No runtime or build-time dependency on QuantLib or Python; contributors only need Python to add or regenerate fixtures.
- QuantLib's licence (a modified BSD licence) is not a concern because it is not distributed with the product.
- Fixtures must be regenerated deliberately when cases change; a CI check can verify that each fixture's case id exists in `cases.yaml`.
- Golden values are only as good as the convention mapping in the generator; review that mapping as carefully as production code.
- Callables/OAS remain out of scope until a decision is made between building a lattice and wrapping QuantLib behind `IBondPricer` (wrapping would then require a native or out-of-process integration: a new ADR).
