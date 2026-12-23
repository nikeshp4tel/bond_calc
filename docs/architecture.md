# bond_calc architecture overview

Status: living document. Last updated 2026-12-23.
Decisions are recorded in [`docs/adr/`](adr/README.md); this page is the current picture.

## 1. Scope and assumptions

### Decided

| Topic | Decision | ADR |
|---|---|---|
| Platform and interface | C# on .NET 10 (LTS), exposed as an ASP.NET Core REST API | [0001](adr/0001-dotnet-10-rest-api.md) |
| Build vs buy | Own analytics core; QuantLib used only as a test oracle, via offline-generated JSON fixtures; `IBondPricer` seam for a QuantLib-backed pricer later | [0002](adr/0002-own-core-quantlib-test-oracle.md) |
| Numbers | C# `decimal` throughout, including solvers and discounting, with a custom `DecimalMath` for fractional powers | [0003](adr/0003-exact-decimal-numeric-policy.md) |
| Settlement date | Optional request field; when absent it is derived from "today" at the API edge (via `TimeProvider`); the core always receives an explicit date | [0004](adr/0004-settlement-date-defaulting.md) |
| Holiday calendars | Hand-maintained JSON holiday lists with declared coverage, behind `IBusinessCalendar` / `ICalendarProvider` | [0005](adr/0005-hand-maintained-holiday-calendars.md) |

### Working assumptions (defaults, not yet confirmed by the user)

1. **Users:** a personal or small-team analytical tool. No multi-tenancy, no authentication beyond what a deployment needs, no persistence.
2. **Instruments:** fixed-coupon bullets and zero-coupon bonds first. FRNs, inflation-linked, amortizing, callable/putable come later (callables and OAS through the `IBondPricer` seam).
3. **Markets:** US Treasuries and US corporates first. Conventions are data (market profiles), so adding gilts or Bunds should mean adding configuration, not code branches.
4. **Accuracy:** match QuantLib and published US Treasury worked examples to 1e-6 per 100 face in price (internal target is tighter: see section 7).
5. **Data:** bond terms are passed in each request. Reference data (market profiles, calendars) is hand-maintained in the repo. No real-time prices or feeds.

If any of these changes, revisit sections 2, 4 and 6 first.

## 2. Components

```mermaid
flowchart LR
    Client[HTTP client<br/>curl / UI / spreadsheet] -->|JSON| Api

    subgraph Api[BondCalc.Api - ASP.NET Core minimal API]
        Endpoints[Endpoints + validation<br/>ProblemDetails errors]
        Resolver[SettlementDateResolver<br/>TimeProvider + market time zone]
        Mapper[DTO to domain mapping<br/>output rounding]
    end

    subgraph Core[BondCalc.Core - pure, no I/O, no clock]
        Conv[Conventions<br/>MarketProfile, YieldConvention]
        Dates[Dates<br/>IDayCounter, IBusinessCalendar,<br/>ScheduleGenerator]
        CF[CashFlows<br/>coupon + redemption,<br/>accrued interest]
        Pricing[Pricing<br/>IBondPricer: StreetConventionPricer]
        Solver[Math<br/>DecimalMath, IYieldSolver<br/>Newton + Brent fallback]
        Risk[Risk<br/>Macaulay/modified duration,<br/>convexity, DV01]
    end

    subgraph Ref[BondCalc.ReferenceData]
        CalFiles[(calendars/*.json)]
        ProfFiles[(market-profiles/*.json)]
        Loaders[JsonCalendarProvider<br/>JsonMarketProfileProvider]
    end

    Endpoints --> Resolver --> Mapper --> Pricing
    Resolver --> Dates
    Pricing --> CF --> Dates
    Pricing --> Solver
    Pricing --> Risk
    Loaders --> CalFiles
    Loaders --> ProfFiles
    Api -->|ICalendarProvider,<br/>IMarketProfileProvider| Loaders
    Loaders -.implements interfaces from.-> Core
```

| Component | Responsibility | Must not |
|---|---|---|
| **BondCalc.Core** | Day counts, business-day calendars (the type, not the data), schedule generation, cash flows, accrued interest, price/yield, risk, solvers, decimal math | Read the clock, read files, log, know about HTTP or JSON. Every function takes all inputs explicitly, including the settlement date |
| **BondCalc.ReferenceData** | Load and validate market profiles and holiday calendars from embedded JSON; implement `ICalendarProvider` and `IMarketProfileProvider` | Contain analytics |
| **BondCalc.Api** | HTTP endpoints, request validation, resolving a missing settlement date from `TimeProvider`, mapping DTOs, output rounding, OpenAPI, health checks | Contain analytics or convention logic beyond "which profile and which date" |
| **tools/golden** (Python, offline) | Generate golden fixtures from a pinned QuantLib-Python version | Be needed at build or runtime |

Seams for growth (named now, not built now):
- `IBondPricer`: add a lattice or QuantLib-backed pricer for callables/OAS; or a `double` pricer for batch work if decimal is too slow.
- `ICalendarProvider` / `IMarketProfileProvider`: swap JSON files for a database or vendor feed.
- `BondCalc.Core` is a normal class library: a CLI or Excel add-in can reference it directly later.
- `ICurveProvider` (future): needed only when G/I/Z-spreads come into scope.

## 3. Solution layout

```
bond_calc/
  BondCalc.slnx
  global.json                      # pins the .NET 10 SDK
  Directory.Build.props            # net10.0, nullable, warnings as errors, analyzers
  Directory.Packages.props         # central package versions
  src/
    BondCalc.Core/
      Conventions/   MarketProfile.cs, YieldConvention.cs, BusinessDayConvention.cs
      Dates/         IDayCounter.cs, DayCounters/*.cs, IBusinessCalendar.cs,
                     HolidayListCalendar.cs, ScheduleGenerator.cs, Settlement.cs
      Instruments/   BondTerms.cs
      CashFlows/     CashFlow.cs, CashFlowBuilder.cs, AccruedInterest.cs
      Math/          DecimalMath.cs, IYieldSolver.cs, NewtonBrentSolver.cs
      Pricing/       IBondPricer.cs, StreetConventionPricer.cs, results
      Risk/          RiskCalculator.cs
      BannedSymbols.txt            # bans DateTime.Now/Today/UtcNow, DateTimeOffset.Now, File.*
    BondCalc.ReferenceData/
      calendars/     us-govt-bond.json, ...          (embedded resources)
      market-profiles/ ust.json, us-corp.json         (embedded resources)
      JsonCalendarProvider.cs, JsonMarketProfileProvider.cs, Validation/
    BondCalc.Api/
      Program.cs, Endpoints/, Contracts/ (request/response DTOs),
      SettlementDateResolver.cs, Rounding/, Health/
  tests/
    BondCalc.Core.Tests/           # unit + property tests (e.g. CsCheck or FsCheck)
    BondCalc.Golden.Tests/         # reads fixtures/*.json, compares within tolerance
      fixtures/ quantlib/*.json, treasury/*.json
    BondCalc.ReferenceData.Tests/  # calendar/profile file validation
    BondCalc.Api.Tests/            # WebApplicationFactory + FakeTimeProvider
    BondCalc.Benchmarks/           # BenchmarkDotNet: decimal solver cost
  tools/
    golden/  generate.py, cases.yaml, requirements.txt (pinned QuantLib), README.md
  docs/
    architecture.md, adr/
```

Project references point inward only: `Api -> ReferenceData -> Core`, `Api -> Core`. Core references nothing outside the BCL.

## 4. Key types (sketches, not final code)

```csharp
// ---- Conventions (data, loaded from JSON) ----
public sealed record MarketProfile(
    string Id,                       // "UST", "US-CORP"
    string DayCountId,               // "ACT/ACT-ICMA", "30/360-US"
    int CouponFrequency,             // 2
    int SettlementLagBusinessDays,   // 1 (T+1)
    string CalendarId,               // "US-GOVT-BOND"
    BusinessDayConvention PaymentAdjustment, // Following
    bool EndOfMonth,
    YieldConvention YieldConvention, // Street, True, ...
    bool MoneyMarketFinalPeriod,     // simple-interest yield in the last coupon period
    int ExDividendBusinessDays,      // 0 for US; 7 for gilts later
    string TimeZoneId,               // "America/New_York": defines "today"
    RoundingRules Rounding);

// ---- Instrument terms (per request) ----
public sealed record BondTerms(
    DateOnly IssueDate,
    DateOnly MaturityDate,
    decimal CouponRate,              // fraction: 0.0425m = 4.25 %
    decimal FaceValue,               // default 100
    string MarketProfileId,
    DateOnly? DatedDate = null,
    DateOnly? FirstCouponDate = null,
    DateOnly? PenultimateCouponDate = null);

// ---- Dates ----
public interface IDayCounter
{
    string Id { get; }
    int DayCount(DateOnly start, DateOnly end);
    decimal YearFraction(DateOnly start, DateOnly end,
                         DateOnly refPeriodStart, DateOnly refPeriodEnd);
}

public interface IBusinessCalendar
{
    string Id { get; }
    DateRange Coverage { get; }      // years for which the holiday list is maintained
    bool IsBusinessDay(DateOnly date);           // throws CalendarCoverageException outside coverage
    DateOnly Adjust(DateOnly date, BusinessDayConvention convention);
    DateOnly AddBusinessDays(DateOnly date, int days);
}

public interface ICalendarProvider      { IBusinessCalendar Get(string calendarId); }
public interface IMarketProfileProvider { MarketProfile Get(string profileId); IReadOnlyCollection<MarketProfile> All { get; } }

// ---- Settlement (pure; the API supplies tradeDate from the clock) ----
public static class Settlement
{
    public static DateOnly FromTradeDate(DateOnly tradeDate, MarketProfile profile, IBusinessCalendar calendar);
}

// ---- Pricing ----
public interface IBondPricer
{
    BondAnalytics FromYield(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal yield);
    BondAnalytics FromCleanPrice(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal cleanPrice);
    BondAnalytics FromDirtyPrice(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal dirtyPrice);
}

public sealed record BondAnalytics(
    decimal CleanPrice, decimal DirtyPrice, decimal AccruedInterest, int AccruedDays,
    decimal Yield, decimal MacaulayDuration, decimal ModifiedDuration,
    decimal Convexity, decimal Dv01,
    IReadOnlyList<CashFlow> CashFlows, SolverDiagnostics? Solver);

// ---- Math ----
public static class DecimalMath
{
    public static decimal PowInt(decimal x, int n);         // exact-as-decimal-allows, square-and-multiply
    public static decimal Exp(decimal x);                    // range reduction + Taylor
    public static decimal Ln(decimal x);                     // 2*atanh((x-1)/(x+1)) series
    public static decimal Pow(decimal x, decimal y);         // PowInt(x, floor y) * Exp(frac(y) * Ln(x))
}

public interface IYieldSolver
{
    SolverResult Solve(Func<decimal, (decimal Value, decimal Derivative)> f,
                       decimal initialGuess, decimal lowerBound, decimal upperBound,
                       SolverOptions options);  // tolerance, max iterations
}
```

## 5. Request flow

```mermaid
sequenceDiagram
    participant C as Client
    participant A as BondCalc.Api
    participant T as TimeProvider
    participant R as ReferenceData
    participant P as Core (IBondPricer)

    C->>A: POST /api/v1/bond-calculations
    A->>A: validate request (exactly one of yield / cleanPrice / dirtyPrice)
    A->>R: get MarketProfile + IBusinessCalendar
    alt settlementDate supplied
        A->>A: use it (source = "explicit")
    else settlementDate missing
        A->>T: GetUtcNow()
        A->>A: today in profile.TimeZoneId -> tradeDate (rolled to business day)
        A->>P: Settlement.FromTradeDate(tradeDate, profile, calendar)
        Note over A: source = "defaulted"
    end
    A->>P: FromCleanPrice(bond, profile, settlement, price)
    P->>P: schedule -> cash flows -> accrued -> solve yield -> risk
    P-->>A: BondAnalytics (unrounded decimals)
    A->>A: apply output rounding rules
    A-->>C: 200 JSON (or 400/422 ProblemDetails)
```

## 6. REST API sketch

Base path `/api/v1`. JSON via System.Text.Json; OpenAPI document generated with `Microsoft.AspNetCore.OpenApi`.

| Method | Path | Purpose |
|---|---|---|
| POST | `/api/v1/bond-calculations` | Price from yield, or yield from clean/dirty price, plus accrued and risk |
| GET | `/api/v1/market-profiles` | List profiles and their conventions |
| GET | `/api/v1/market-profiles/{id}` | One profile |
| GET | `/api/v1/calendars/{id}` | Calendar coverage and holiday list (for transparency) |
| GET | `/health` | Liveness plus calendar-coverage check (degraded when a calendar is near its end) |

A single calculation endpoint (rather than `/price` and `/yield`) because both directions return the same analytics; the request says which quantity is the input.

### Request

```json
{
  "bond": {
    "issueDate": "2025-11-17",
    "maturityDate": "2035-11-15",
    "couponRate": 4.25,
    "faceValue": 100,
    "marketProfile": "UST",
    "datedDate": "2025-11-15",
    "firstCouponDate": null
  },
  "settlementDate": null,
  "tradeDate": null,
  "input": { "type": "cleanPrice", "value": 99.53125 },
  "include": ["cashFlows"]
}
```

- `couponRate` and yields are in **percent** on the wire (4.25 = 4.25 %); the API converts to fractions for the core.
- Prices are per 100 face.
- `input.type` is one of `yield`, `cleanPrice`, `dirtyPrice`.
- `settlementDate` optional; `tradeDate` optional and only used when `settlementDate` is absent (see ADR 0004). Supplying both is a 400.
- Decimals are accepted as JSON numbers or strings (`AllowReadingFromString`) so clients that care about precision can send strings.

### Response (illustrative values only)

```json
{
  "settlement": {
    "date": "2026-12-24",
    "source": "defaulted",
    "tradeDate": "2026-12-23",
    "rule": "T+1 business days, calendar US-GOVT-BOND, today in America/New_York"
  },
  "cleanPrice": 99.53125,
  "dirtyPrice": 100.0,
  "accruedInterest": 0.4,
  "accruedDays": 39,
  "yield": 4.31,
  "yieldConvention": "street, semiannual",
  "macaulayDuration": 7.9,
  "modifiedDuration": 7.7,
  "convexity": 70.1,
  "dv01": 0.077,
  "solver": { "method": "newton", "iterations": 4, "converged": true },
  "warnings": [],
  "cashFlows": [ { "date": "2027-05-17", "accrualStart": "2026-11-15", "accrualEnd": "2027-05-15", "amount": 2.125 } ]
}
```

### Errors (RFC 9457 ProblemDetails, built into ASP.NET Core)

| HTTP | `type` suffix | When |
|---|---|---|
| 400 | `invalid-request` | Malformed JSON, missing input, both `settlementDate` and `tradeDate` |
| 404 | `unknown-market-profile` | Profile id not found |
| 422 | `settlement-out-of-range` | Settlement before issue/dated date, or on/after maturity |
| 422 | `calendar-coverage-exceeded` | A required business-day calculation falls outside the calendar's maintained years (ADR 0005) |
| 422 | `solver-did-not-converge` | Yield solver failed within iteration limit and bracket (includes diagnostics) |
| 422 | `input-out-of-range` | Yield outside the supported range (guards decimal overflow, ADR 0003) |

## 7. Numerics summary (see ADR 0003)

- `decimal` everywhere. Inputs such as 4.15 % or 99.53125 are represented exactly.
- Discounting needs fractional powers: `DecimalMath.Pow` = exact integer power times `Exp(w * Ln(x))` for the fractional part. Results are deterministic 28-digit approximations, not "exact".
- Yield solver: Newton-Raphson using the analytic derivative, falling back to Brent inside a bracket; tolerance 1e-12 on yield (as a fraction) and max 100 iterations; diagnostics returned.
- Core returns unrounded values. The API rounds for display per the market profile's `RoundingRules`, always with an explicit `MidpointRounding` (never rely on `decimal.Round`'s banker's-rounding default).
- Internal accuracy target: 1e-9 per 100 face against QuantLib fixtures (QuantLib itself works in `double`), which is comfortably inside the 1e-6 requirement.

## 8. Testing strategy

| Layer | What | Notes |
|---|---|---|
| Unit | Day counters, calendars, schedule generation (stubs, end-of-month), accrued interest, `DecimalMath` | `DecimalMath` checked against `Math.Exp/Log` within 1e-14 and against identities such as `Exp(Ln(x)) == x` to 1e-24 |
| Property | `price(yield(p)) == p`; modified duration approximates the finite-difference price change; DV01 sign; monotonic price in yield | CsCheck or FsCheck |
| Golden | QuantLib fixtures (generated offline, committed) and US Treasury worked examples transcribed by hand | ADR 0002 |
| Edge cases | Settlement on a coupon date, in the final period, on 29 Feb, issue-date settlement, odd first coupons | Must exist before the first release |
| API | Defaulted settlement with `FakeTimeProvider` (e.g. NY 23:30 vs UTC date boundary, weekend, holiday), error mapping | `Microsoft.Extensions.TimeProvider.Testing` |
| Reference data | Every calendar file: sorted, no duplicates, no weekend holidays, all dates within declared coverage | Date-independent; does not depend on today's date |

## 9. Open questions

1. ADR 0004: confirm that a missing settlement date means **trade date = today (New York) and settlement = T+1 business days**, rather than settlement = today literally.
2. Should the API also accept and return UST prices in 32nds (`99-17+`)? Display-only concern; does not affect the core.
3. Hosting and access: local only, or deployed (container, cloud)? Determines whether authentication is needed.
4. Confirm the working assumptions in section 1 (users, instruments, markets, accuracy bar).
