# bond_calc architecture overview

Status: living document. Last updated 2026-12-23.
Decisions are recorded in [`docs/adr/`](adr/README.md); this page is the current picture.

**Current focus (user):** the API only. The front end (React or Vue) comes later and is out of scope for now.

**Guiding principle (user, ADR 0010):** keep things simple for now. This is a demo, not an enterprise solution yet, but it may become one. So build only what correctness and the agreed decisions need, and keep the seams that let it grow later (section 9).

## 1. Decisions at a glance

| Topic | Decision | ADR |
|---|---|---|
| Platform | C# on .NET 10 (LTS), ASP.NET Core minimal REST API | [0001](adr/0001-dotnet-10-rest-api.md) |
| Build vs buy | Own analytics core; QuantLib only as a test oracle (offline JSON fixtures) | [0002](adr/0002-own-core-quantlib-test-oracle.md) |
| Numbers | `decimal` throughout, custom `DecimalMath` for fractional powers | [0003](adr/0003-exact-decimal-numeric-policy.md) |
| Settlement date | Optional. When absent: trade date = today in the market's time zone (`America/New_York` for US), settlement = T+1 business day. Resolved at the API edge via `TimeProvider`; the core always gets an explicit date | [0004](adr/0004-settlement-date-defaulting.md) |
| Holiday calendars | Hand-maintained JSON with declared coverage, behind `ICalendarProvider` | [0005](adr/0005-hand-maintained-holiday-calendars.md) |
| Authentication | JWT access tokens from a Cognito user pool, validated in the app; scope `bond-calc/calculate`. **Kept for the demo** | [0007](adr/0007-jwt-authentication.md), [0010](adr/0010-demo-simplicity-front-end-first-and-local-deploy.md) |
| Hosting | .NET container on ECS Fargate (arm64) behind API Gateway HTTP API via VPC link + Cloud Map; no ALB, no NAT | [0008](adr/0008-container-hosting-on-fargate.md) |
| Operations | One `BondCalc-Demo` stack in **eu-west-2**; switched **on manually**, **off automatically at 19:00 Europe/London** (and manually any time) | [0009](adr/0009-prototype-scope-and-operations.md), [0010](adr/0010-demo-simplicity-front-end-first-and-local-deploy.md) |
| Callers | **Front-end app first** (Cognito login, auth code + PKCE; CORS in the app). Scripts later (client credentials, deferred) | [0010](adr/0010-demo-simplicity-front-end-first-and-local-deploy.md) |
| Deployment | `cdk deploy` from the user's computer; CDK builds the arm64 image locally; no CI pipeline | [0010](adr/0010-demo-simplicity-front-end-first-and-local-deploy.md) |
| Endpoints | Base `/api/bond-calculation-service`; POST `price`, `yield`, `accrued-interest` | [0001](adr/0001-dotnet-10-rest-api.md), [0011](adr/0011-separate-price-yield-accrued-endpoints.md) |
| Price format | Decimal prices only; UST 32nds out of scope for now | this page |

**Working assumptions (confirmed by the user 2026-12-23):** fixed-coupon bullets and zero-coupon bonds first; US Treasuries and US corporates first (other markets are added as configuration); accuracy 1e-6 per 100 face against QuantLib and published Treasury examples; bond terms are passed in each request, no persistence, no market-data feeds; no availability promise (503 while off, 1-2 minutes to switch on); every request finishes well within the HTTP API's 30 s timeout.

## 2. Components

```mermaid
flowchart LR
    FE[Front-end app<br/>browser] -->|JSON + Bearer access token<br/>CORS| Api

    subgraph Api[BondCalc.Api - ASP.NET Core]
        Cors[CORS policy<br/>origins from config]
        Auth[JwtBearer + scope policy]
        Endpoints[Endpoints, validation,<br/>ProblemDetails]
        Resolver[SettlementDateResolver<br/>TimeProvider]
        Mapper[DTO mapping, output rounding]
    end

    subgraph Core[BondCalc.Core - pure: no I/O, no clock]
        Conv[Conventions]
        Dates[Day counts, calendars,<br/>schedules]
        CF[Cash flows, accrued]
        Pricing[IBondPricer]
        Solver[DecimalMath,<br/>Newton + Brent]
        Risk[Duration, convexity, DV01]
    end

    subgraph Ref[BondCalc.ReferenceData]
        Files[(calendars/*.json<br/>market-profiles/*.json)]
    end

    Cors --> Auth --> Endpoints --> Resolver --> Mapper --> Pricing
    Pricing --> CF --> Dates
    Pricing --> Solver
    Pricing --> Risk
    Api -->|ICalendarProvider,<br/>IMarketProfileProvider| Ref
```

| Component | Responsibility | Must not |
|---|---|---|
| **BondCalc.Core** | Day counts, calendars (type, not data), schedules, cash flows, accrued, price/yield, risk, solvers, decimal math | Read the clock or files, log, know HTTP/JSON |
| **BondCalc.ReferenceData** | Load and validate embedded market profiles and calendars | Contain analytics |
| **BondCalc.Api** | Endpoints, CORS, JWT, validation, settlement defaulting, DTO mapping, rounding, OpenAPI, `/health/live`; Kestrel on 8080; fail-fast startup checks (JSON valid, time zones resolvable) | Contain analytics; issue tokens; hold secrets |
| **infra/BondCalc.Infra** (CDK, C#) | The `BondCalc-Demo` stack: VPC, ECS/Fargate, Cloud Map, VPC link, HTTP API, Cognito, image asset, log group, auto-off schedule | Be referenced by application projects |
| **tools/golden** (Python, offline) | Generate golden fixtures from pinned QuantLib-Python | Be needed at build or run time |

## 3. Solution layout

```
bond_calc/
  BondCalc.slnx, global.json, Directory.Build.props, Directory.Packages.props, .dockerignore
  src/
    BondCalc.Core/            Conventions/ Dates/ Instruments/ CashFlows/ Math/ Pricing/ Risk/
                              BannedSymbols.txt   # bans DateTime.Now/Today/UtcNow, File.*
    BondCalc.ReferenceData/   calendars/*.json, market-profiles/*.json (embedded), loaders, validation
    BondCalc.Api/             Program.cs, Endpoints/, Contracts/, SettlementDateResolver.cs, Rounding/,
                              Auth/ (CognitoAccessTokenValidator, ScopeRequirement), Dockerfile
  infra/BondCalc.Infra/       CDK app; cdk.json context: region, apiRunning, autoOffCron,
                              autoOffTimeZone, frontEndOrigins, cognitoDomainPrefix
  tests/
    BondCalc.Core.Tests/            unit + property
    BondCalc.Golden.Tests/          fixtures/quantlib/*.json, fixtures/treasury/*.json
    BondCalc.ReferenceData.Tests/   calendar/profile file validation
    BondCalc.Api.Tests/             WebApplicationFactory, FakeTimeProvider, TestTokens, CORS
  tools/golden/               generate.py, cases.yaml, requirements.txt
  scripts/                    optional: deploy.sh (test then cdk deploy), demo-on/off/status
  docs/                       architecture.md, adr/
```

References point inward: `Api -> ReferenceData -> Core`, `Api -> Core`; Core references only the BCL.

## 4. Key types (sketches)

```csharp
public sealed record MarketProfile(
    string Id, string DayCountId, int CouponFrequency, int SettlementLagBusinessDays,
    string CalendarId, BusinessDayConvention PaymentAdjustment, bool EndOfMonth,
    YieldConvention YieldConvention, bool MoneyMarketFinalPeriod, int ExDividendBusinessDays,
    string TimeZoneId,               // "America/New_York": defines "today"
    RoundingRules Rounding);

public sealed record BondTerms(
    DateOnly IssueDate, DateOnly MaturityDate, decimal CouponRate /* fraction */, decimal FaceValue,
    string MarketProfileId, DateOnly? DatedDate = null,
    DateOnly? FirstCouponDate = null, DateOnly? PenultimateCouponDate = null);

public interface IDayCounter                      // ids: ACT/ACT-ICMA, 30/360-US, ACT/360, ACT/365F
{
    string Id { get; }
    int DayCount(DateOnly start, DateOnly end);
    // Fraction of one regular coupon accrued from start to end within the period; ACT/ACT ICMA
    // splits odd periods across period.NotionalDates. accrued = regular coupon x fraction.
    decimal AccrualFraction(DateOnly start, DateOnly end, CouponPeriod period, int frequency);
}

public sealed record CouponPeriod(DateOnly AccrualStart, DateOnly AccrualEnd, DateOnly PaymentDate,
    IReadOnlyList<DateOnly> NotionalDates);  // unadjusted accrual dates; notional regular dates around odd periods

public interface IBusinessCalendar
{
    string Id { get; }
    DateRange Coverage { get; }                  // throws CalendarCoverageException outside it
    bool IsWeekend(DateOnly date);               // no coverage needed: payment-date fallback (ADR 0005)
    bool IsBusinessDay(DateOnly date);
    DateOnly Adjust(DateOnly date, BusinessDayConvention convention);
    DateOnly AddBusinessDays(DateOnly date, int days);
}

public interface IBondPricer
{
    BondAnalytics FromYield(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal yield);
    BondAnalytics FromCleanPrice(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal cleanPrice);
    BondAnalytics FromDirtyPrice(BondTerms bond, MarketProfile profile, DateOnly settlement, decimal dirtyPrice);
    AccruedInterestResult Accrued(BondTerms bond, MarketProfile profile, DateOnly settlement); // no solver
}

public sealed record BondAnalytics(
    decimal CleanPrice, decimal DirtyPrice, decimal AccruedInterest, int AccruedDays, decimal Yield,
    decimal MacaulayDuration, decimal ModifiedDuration, decimal Convexity, decimal Dv01,
    IReadOnlyList<CashFlow> CashFlows, SolverDiagnostics? Solver);
```

Also: `ICalendarProvider`, `IMarketProfileProvider`, `Settlement.FromTradeDate(...)`, `DecimalMath` (`PowInt`, `Exp`, `Ln`, `Pow`), `IYieldSolver`.

## 5. Request flow

```mermaid
sequenceDiagram
    participant B as Browser (front end)
    participant A as BondCalc.Api
    participant P as Core

    B->>A: OPTIONS preflight (no token)
    A-->>B: 204 + CORS headers (allowed origin only)
    B->>A: POST /api/bond-calculation-service/yield, Bearer access token
    A->>A: validate JWT + scope (401/403)
    A->>A: validate request; load profile + calendar
    alt settlementDate missing
        A->>A: today in profile.TimeZoneId (TimeProvider), T+1 business day
    end
    A->>P: FromCleanPrice(bond, profile, settlement, price)
    P-->>A: BondAnalytics (unrounded)
    A-->>B: 200 JSON, rounded (or ProblemDetails)
```

## 6. REST API

Base path `/api/bond-calculation-service` (user decision 2026-12-23; no version segment for now, add one later if a breaking change is needed), System.Text.Json, OpenAPI via `Microsoft.AspNetCore.OpenApi`. **The OpenAPI document is the front end's contract**: generated at build time and committed with the API (served live only in Development).

| Method | Path | Purpose | Access |
|---|---|---|---|
| POST | `/api/bond-calculation-service/price` | Price from a yield, plus accrued and risk | Token, scope `bond-calc/calculate` |
| POST | `/api/bond-calculation-service/yield` | Yield from a clean or dirty price, plus accrued and risk | Token, scope `bond-calc/calculate` |
| POST | `/api/bond-calculation-service/accrued-interest` | Accrued interest only (no price or yield needed) | Token, scope `bond-calc/calculate` |
| GET | `/api/bond-calculation-service/market-profiles`, `/api/bond-calculation-service/market-profiles/{id}` | Profiles and conventions | Token |
| GET | `/api/bond-calculation-service/calendars/{id}` | Calendar coverage and holidays | Token |
| GET | `/health/live` | Liveness, no detail | Anonymous |

The three calculation endpoints are POST (ADR 0001) and share one request base: `bond`, optional `settlementDate` or `tradeDate`. They are split by what the caller wants back (ADR 0011).

Common request base:

```json
{
  "bond": { "issueDate": "2025-11-17", "maturityDate": "2035-11-15", "couponRate": 4.25,
            "faceValue": 100, "marketProfile": "UST", "datedDate": "2025-11-15" },
  "settlementDate": null,
  "tradeDate": null
}
```

| Endpoint | Adds to the base | Rules |
|---|---|---|
| `price` | `"yield": 4.31`, optional `"include": ["cashFlows"]` | `yield` required |
| `yield` | `"cleanPrice": 99.53125` **or** `"dirtyPrice": ...`, optional `"include": ["cashFlows"]` | exactly one price; both or neither is a 400 |
| `accrued-interest` | nothing | |

- Coupon and yields in **percent** on the wire; prices per 100 face, decimals only (no 32nds).
- `tradeDate` is used only when `settlementDate` is absent; both is a 400. Neither: trade date = today in the profile's time zone, settlement = T+1 business day (ADR 0004).
- Decimals accepted as JSON numbers or strings.
- All responses carry `settlement` (`date`, `source` explicit/fromTradeDate/defaulted, `tradeDate`, `rule`).
- `price` and `yield` return the same analytics response: clean/dirty price, accrued and days, yield and convention, Macaulay/modified duration, convexity, DV01, warnings, optional cash flows; `yield` also returns solver diagnostics.
- `accrued-interest` returns accrued per 100 face, accrued days and day-count id, previous and next coupon dates, coupon amount, warnings. No solver, no risk.

Errors (RFC 9457 ProblemDetails): 400 `invalid-request`; 401 `unauthorized` (with `WWW-Authenticate: Bearer`); 403 `forbidden`; 404 `unknown-market-profile`; 422 `settlement-out-of-range`, `calendar-coverage-exceeded`, `solver-did-not-converge`, `input-out-of-range`. While the demo is off, API Gateway returns 503 without CORS headers; the front end should show "API unavailable (it may be switched off)".

## 7. Numerics (ADR 0003)

- `decimal` everywhere; `DecimalMath.Pow` = exact integer power times `Exp(w * Ln(x))`.
- Yield solver: Newton with analytic derivative, Brent fallback; tolerance 1e-12, max 100 iterations; diagnostics returned.
- Core returns unrounded values; the API rounds per `RoundingRules` with an explicit `MidpointRounding`.
- Internal target 1e-9 per 100 face against QuantLib fixtures.

## 8. Testing

| Layer | What |
|---|---|
| Unit | Day counters, calendars, schedules (stubs, end-of-month), accrued, `DecimalMath` |
| Property | `price(yield(p)) == p`; duration approximates finite-difference price change; monotonicity |
| Golden | QuantLib fixtures and US Treasury worked examples (ADR 0002) |
| Edge cases | Coupon-date settlement, final period, 29 Feb, issue-date settlement, odd first coupons |
| Reference data | Calendar files sorted, unique, no weekends, within declared coverage |
| API | Defaulted settlement with `FakeTimeProvider` (NY vs UTC date boundary, weekend, holiday); error mapping; CORS preflight allowed/disallowed origin |
| Auth | Real `JwtBearer` against a test issuer (`TestTokens`): no token, expired, wrong issuer, ID token, unknown client (401); missing scope (403); valid (200); `/health/live` anonymous |

Run `dotnet test` before every deploy (optionally via `scripts/deploy.sh`). No CI for now.

## 9. Deployment and operations

```mermaid
flowchart LR
    Dev[User's computer<br/>dotnet test, cdk deploy<br/>docker buildx linux/arm64] -->|CloudFormation + image asset| AWS
    FE[Front end<br/>localhost or hosted origin]

    subgraph AWS[AWS eu-west-2 - stack BondCalc-Demo]
        Cognito[Cognito user pool<br/>managed login<br/>public client: code + PKCE]
        HttpApi[HTTP API<br/>throttling]
        subgraph VPC[VPC - public subnets, no NAT]
            Link[VPC link] --> Map[Cloud Map SRV] --> Task[Fargate task arm64<br/>0.25 vCPU / 0.5 GB, desired 0 or 1<br/>SG: 8080 from VPC link only]
        end
        Sched[EventBridge Scheduler<br/>19:00 Europe/London<br/>ecs:UpdateService desired 0]
        Logs[CloudWatch logs, 7 days]
    end

    FE -->|1. sign in| Cognito
    FE -->|2. HTTPS + Bearer| HttpApi --> Link
    Sched -.-> Task
    Task --> Logs
    Task -.->|JWKS| Cognito
```

| Concern | Choice |
|---|---|
| Compute | Fargate service `bond-calc-api` in cluster `bond-calc-demo`, arm64, desired count 1 (on) or 0 (off); rolling deploys with circuit-breaker rollback; **no container health check** (ADR 0010) |
| Network | Public subnets, task public IP for outbound only; inbound 8080 only from the VPC link |
| Image | Multi-stage Dockerfile; SDK stage on the build platform cross-publishes `linux-arm64` (no QEMU on x86); runtime `aspnet:10.0-noble-chiseled-extra` (ICU + tzdata, non-root) with **no `RUN` steps**; built and pushed by `cdk deploy` as a CDK image asset |
| Config | Environment variables set by CDK: Cognito authority, `Auth:AllowedClientIds`, `Cors:AllowedOrigins` |
| Auth | One Cognito user pool, resource server `bond-calc`, one public client (auth code + PKCE, managed login, callback/sign-out URLs from `frontEndOrigins`); users created by the operator |
| Observability | JSON logs to CloudWatch, 7-day retention; no metrics or alarms |
| Cost (approx., unverified) | About USD 0.40-0.55 per day on; about USD 1/month off |

**Deploy (from the user's computer):** one-time `cdk bootstrap aws://<account-id>/eu-west-2 --profile <profile>`; then `dotnet test` and `cdk deploy BondCalc-Demo --profile <profile>` (`-c apiRunning=false` to leave it off). Smoke check: `/health/live` 200, then one signed-in golden calculation.

**On / off:**

```bash
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 1   # on, 1-2 min
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 0   # off
```

The schedule switches the service off at 19:00 UK time every night (context `autoOffCron` / `autoOffTimeZone`; empty cron disables). A `cdk deploy` sets the count from `apiRunning` (default on). URL and Cognito ids survive on/off; `cdk destroy` is for final teardown only.

**Seams for growth:** `IBondPricer` (callables/OAS, QuantLib or `double` pricer); `ICalendarProvider` / `IMarketProfileProvider` (database or feed); `ICurveProvider` (spreads, future); price formatting in DTO mapping (32nds); `ApiCompute` construct (ALB, Lambda, more tasks); stack class (more environments); Cognito clients in CDK (script callers). The full **"Deferred until enterprise use"** list is in [ADR 0010](adr/0010-demo-simplicity-front-end-first-and-local-deploy.md#deferred-until-enterprise-use).

## 10. Open questions

1. **Front-end hosting and origin:** deferred with the front end itself (React or Vue, later). Until then only `http://localhost:5173` is allowed.

Resolved 2026-12-23: auto-off time is 19:00 Europe/London; the working assumptions in section 1 are confirmed.

Implementation checks (not user decisions): the `aspnet:10.0-noble-chiseled-extra` arm64 tag; the Scheduler universal-target input shape and CDK construct names; the Cognito feature plan for managed login; Fargate arm64, VPC link + Cloud Map and prices in eu-west-2.
