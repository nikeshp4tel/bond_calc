# Pseudocode: bond_calc API

Status: design sketch agreed before implementation (2026-12-23). Formulas are confirmed against QuantLib golden fixtures during the build (ADR 0002); where code and this sketch disagree after that, the tested code wins and this page is updated.

## 1. API layer (`BondCalc.Api`)

```text
startup:
    load market profiles + calendars from embedded JSON
    validate them (sorted, unique, no weekends, coverage declared); fail fast if invalid
    check every profile.TimeZoneId resolves (e.g. America/New_York); fail fast if not
    register CORS (allowed origins from config) → JWT auth (Cognito) → scope policy

POST /api/bond-calculation-service/price              body: base + yield
POST /api/bond-calculation-service/yield              body: base + (cleanPrice XOR dirtyPrice)
POST /api/bond-calculation-service/accrued-interest   body: base

handler(request, endpoint):
    validate request                                    → 400 invalid-request
        bond fields present, maturity > issue, coupon >= 0, face > 0
        not (settlementDate AND tradeDate)
        price: yield present | yield: exactly one of cleanPrice/dirtyPrice
    profile  = profiles.Get(request.bond.marketProfile) → 404 unknown-market-profile
    calendar = calendars.Get(profile.CalendarId)
    settlement = ResolveSettlement(request, profile, calendar, clock)
    if settlement <= bond issue/dated date or >= maturity → 422 settlement-out-of-range

    switch endpoint:
        price:            result = core.FromYield(bond, profile, settlement, request.yield / 100)
        yield:            result = request.cleanPrice ? core.FromCleanPrice(...)
                                                      : core.FromDirtyPrice(...)
        accrued-interest: result = core.Accrued(bond, profile, settlement)

    return 200 Round(result, profile.Rounding) + settlement info + warnings
    on CalendarCoverageException → 422 calendar-coverage-exceeded
    on SolverException           → 422 solver-did-not-converge
```

```text
ResolveSettlement(request, profile, calendar, clock):
    if request.settlementDate: return (request.settlementDate, source = "explicit")
    if request.tradeDate:      trade = request.tradeDate; source = "fromTradeDate"
    else:
        trade  = clock.Now converted to profile.TimeZoneId → take the date   // NY "today"
        source = "defaulted"
    trade      = calendar.Adjust(trade, Following)          // weekend/holiday → next business day
    settlement = calendar.AddBusinessDays(trade, profile.SettlementLagBusinessDays)   // T+1
    return (settlement, source, trade, rule text)
```

## 2. Coupon schedule (`BondCalc.Core`)

```text
BuildSchedule(bond, profile):
    f      = profile.CouponFrequency                 // 2 for UST
    step   = 12 / f months
    start  = bond.datedDate ?? bond.issueDate
    dates  = [bond.maturity]
    anchor = bond.penultimateCouponDate ?? bond.maturity
    d      = anchor
    loop backwards:
        d = AddMonths(d, -step), applying the end-of-month rule if profile.EndOfMonth
        if d <= start: break
        if bond.firstCouponDate and d < bond.firstCouponDate: break
        dates.prepend(d)
    if bond.firstCouponDate: dates = [firstCouponDate .. ] (odd first period)
    periods = consecutive pairs (start, d1), (d1, d2) ... (dn-1, maturity)
    each period also gets its notional regular start/end (for odd periods, ACT/ACT ICMA)
    payment date = calendar.Adjust(period.end, profile.PaymentAdjustment)
        // UST street convention: accrual and discounting use the unadjusted dates
    zero-coupon bond: no coupons; notional periods of length step still used for discounting
```

## 3. Accrued interest

```text
Accrued(bond, profile, settlement):
    schedule = BuildSchedule(bond, profile)
    period   = the period with start <= settlement < end
    coupon   = bond.couponRate * bond.face / f      // per period, e.g. 4.25% / 2 = 2.125
    dc       = DayCounter(profile.DayCountId)
    fraction = dc.AccrualFraction(period.start, settlement, period)
    accrued  = coupon * fraction
    return { accrued, days = dc.DayCount(period.start, settlement),
             previousCouponDate = period.start, nextCouponDate = period.end,
             couponAmount = coupon, dayCount = dc.Id }

ACT/ACT ICMA   fraction = actualDays(start, settlement) / actualDays(start, end)
               (odd periods: split across notional regular periods)
30/360 (US)    fraction = Days30360(start, settlement) / (360 / f)
```

## 4. Yield to price

```text
FromYield(bond, profile, settlement, y):            // y as a fraction, e.g. 0.0431
    schedule = BuildSchedule(bond, profile)
    flows    = remaining cash flows after settlement: coupon each period, + face at maturity
    w        = dc.DayCount(settlement, nextCoupon) / dc.DaysInPeriod(current period)
    N        = number of remaining flows

    if N == 1 and profile.MoneyMarketFinalPeriod:   // UST final period: simple interest
        dirty = (coupon + face) / (1 + y * w / f)
    else:                                           // street convention, compound
        v     = 1 / (1 + y / f)
        dirty = Σ over k = 0..N-1 of  flow[k] * v^(w + k)     // DecimalMath.Pow

    accrued = Accrued(...).accrued
    clean   = dirty - accrued
    risk    = Risk(flows, w, y, f, dirty)
    return BondAnalytics(clean, dirty, accrued, y, risk, flows)
```

## 5. Price to yield (the solver)

```text
FromCleanPrice(bond, profile, settlement, clean):
    return FromDirtyPrice(bond, profile, settlement, clean + Accrued(...).accrued)

FromDirtyPrice(bond, profile, settlement, target):
    flows, w, N = as above
    if N == 1 and profile.MoneyMarketFinalPeriod:     // direct formula, no search
        y = ((coupon + face) / target - 1) * f / w
    else if only one flow (zero-coupon):              // direct formula, no search
        y = f * ((face / target)^(1 / (w + N - 1)) - 1)
    else:
        y = SolveYield(target, flows, w, f)
    return FromYield(bond, profile, settlement, y) + solver diagnostics

SolveYield(target, flows, w, f):
    g(y)  = DirtyPrice(flows, w, f, y) - target
    g'(y) = - Σ (w + k) / f * flow[k] * v^(w + k + 1)       // analytic slope

    // Newton
    y = couponRate (or 5% for a zero)
    repeat up to 50 times:
        step = g(y) / g'(y)
        yNew = y - step
        if yNew outside sane range (> -f, < 100%) or g' ≈ 0 or |g(yNew)| not shrinking:
            break to Brent
        if |yNew - y| < 1e-12: return yNew  (method = "newton", iterations)
        y = yNew

    // Brent fallback
    lo, hi = 0%, 20%; widen until g(lo) > 0 > g(hi)        // price falls as yield rises
    if no bracket found: throw SolverException
    run Brent between lo and hi, up to 100 iterations, tolerance 1e-12
    if converged: return y  (method = "brent", iterations)
    else: throw SolverException                              // → 422
```

## 6. Risk

```text
Risk(flows, w, y, f, dirty):
    for each flow k:  t = (w + k)                // in coupon periods
                      pv = flow[k] * v^t
    macaulay  = Σ (t / f) * pv / dirty           // years
    modified  = macaulay / (1 + y / f)
    convexity = Σ t * (t + 1) * pv / (dirty * f² * (1 + y / f)²)
    dv01      = modified * dirty * 0.0001        // price change per 100 face for 1bp
```

## 7. Decimal maths (`DecimalMath`)

```text
PowInt(x, n):    exponentiation by squaring (exact)
Ln(x):           x = m * 2^k with m in [0.5, 1)  →  k*ln2 + 2*atanh((m-1)/(m+1)) by series
Exp(x):          halve x until small, Taylor series, square back up
Pow(x, t):       PowInt(x, floor(t)) * Exp(frac(t) * Ln(x))   // only the fraction uses series
```

## 8. Rounding (API edge only)

```text
Round(result, rules):   // rules from the market profile, e.g. prices 6 dp, yields 6 dp
    each field = decimal.Round(value, rules.places, MidpointRounding.AwayFromZero)
    // the core never rounds; the rule is always named because .NET's default
    // midpoint rounding is banker's rounding (round half to even)
```

## Points to confirm during the build

- Odd first and last periods under ACT/ACT ICMA (notional period split): covered by QuantLib golden tests.
- The money-market final-period formula for Treasuries, and corporate yield conventions under 30/360.
- Zero-coupon discounting: semiannual notional periods (Treasury STRIPS style) or the profile's frequency.
- Default rounding: 6 decimal places, half away from zero, for prices and yields (working default, not yet decided).
