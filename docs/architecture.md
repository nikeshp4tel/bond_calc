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
| Settlement date | Optional request field. When absent: trade date = today in the market's time zone (`America/New_York` for US), settlement = trade date + 1 business day (T+1, from the market profile). Derived at the API edge via `TimeProvider`; the core always receives an explicit date | [0004](adr/0004-settlement-date-defaulting.md) |
| Holiday calendars | Hand-maintained JSON holiday lists with declared coverage, behind `IBusinessCalendar` / `ICalendarProvider` | [0005](adr/0005-hand-maintained-holiday-calendars.md) |
| Deployment (platform) | AWS; CDK in C#; API Gateway HTTP API front door with throttling; calendars embedded in the deployable; config in env vars / SSM Parameter Store, no secrets; CloudWatch logs and EMF metrics | [0006](adr/0006-aws-deployment.md) (non-hosting parts) |
| Hosting | **.NET 10 container on ECS Fargate (arm64), confirmed by the user**, behind the HTTP API via a VPC link to Cloud Map (no ALB, no NAT; task in a public subnet, security group open only to the VPC link); chiselled-extra non-root base image (ICU + tzdata); ECR. Supersedes the Lambda choice in 0006; ALB variant is the upgrade path | [0008](adr/0008-container-hosting-on-fargate.md) |
| Prototype scope and operations | **Demo prototype, confirmed by the user.** One environment (`BondCalc-Demo`, replacing dev + prod); default region **eu-west-2** (CDK context `region` overrides); **switched on/off manually** by setting the ECS desired count to 1/0 (CLI one-liner; CDK flag `apiRunning`), about USD 0.40-0.55 per day on and about USD 1/month off (approximate); optional nightly auto-off; 7-day log retention; no alarms; ECR basic scanning only, other hardening deferred | [0009](adr/0009-prototype-scope-and-operations.md) |
| Authentication | JWT bearer access tokens issued by an Amazon Cognito user pool (client credentials for machines, auth code + PKCE for users); validated in the app with `JwtBearer`; scope `bond-calc/calculate` required everywhere except `/health/live`. **Unchanged by 0009** (see open question 1) | [0007](adr/0007-jwt-authentication.md) |
| Price format | Decimal prices only (for example `99.53125`). UST 32nds notation (`99-17+`) is **out of scope for now** | (this page, section 6) |

### Working assumptions (defaults, not yet confirmed by the user)

1. **Users:** a personal or small-team analytical tool, currently a **demo prototype** (confirmed, ADR 0009). No multi-tenancy, no persistence. Access requires a JWT (ADR 0007). Usage pattern **confirmed by the user**: occasional calculations with long quiet gaps; the container is switched on for demos and off otherwise (ADR 0009).
2. **Instruments:** fixed-coupon bullets and zero-coupon bonds first. FRNs, inflation-linked, amortizing, callable/putable come later (callables and OAS through the `IBondPricer` seam).
3. **Markets:** US Treasuries and US corporates first. Conventions are data (market profiles), so adding gilts or Bunds should mean adding configuration, not code branches.
4. **Accuracy:** match QuantLib and published US Treasury worked examples to 1e-6 per 100 face in price (internal target is tighter: see section 7).
5. **Data:** bond terms are passed in each request. Reference data (market profiles, calendars) is hand-maintained in the repo. No real-time prices or feeds.
6. **Availability:** none promised for the demo. While switched off the API returns 503; switching on takes 1-2 minutes. While on, a single Fargate task in one AZ; a task or AZ failure means a short outage while ECS replaces it (ADR 0008, 0009).
7. **Hosting location:** AWS, default region eu-west-2 (confirmed, ADR 0009); running outside AWS is not planned (ADR 0006), though the container image would run elsewhere if that changes. The hosting region does not affect market dates: "today" for US bonds is always `America/New_York` (ADR 0004).
8. **Request duration:** every request completes well within the HTTP API's 30 s integration timeout (no synchronous batch work).

If any of these changes, revisit sections 2, 4 and 6 first.

## 2. Components

```mermaid
flowchart LR
    Client[HTTP client<br/>curl / UI / spreadsheet] -->|JSON + Bearer token| Api

    subgraph Api[BondCalc.Api - ASP.NET Core minimal API]
        Auth[JwtBearer authentication<br/>scope policy, ADR 0007]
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

    Auth --> Endpoints --> Resolver --> Mapper --> Pricing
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
| **BondCalc.Api** | HTTP endpoints, JWT validation and scope policies, request validation, resolving a missing settlement date from `TimeProvider`, mapping DTOs, output rounding, OpenAPI, health checks; plain Kestrel host on port 8080 (no Lambda adapter); periodic `CalendarCoverageDaysRemaining` metric | Contain analytics or convention logic beyond "which profile and which date"; issue tokens or hold secrets |
| **infra/BondCalc.Infra** (CDK, C#) | Define AWS resources for the `BondCalc-Demo` stack (region from context, default eu-west-2): VPC (public subnets, no NAT), ECS cluster `bond-calc-demo`, Fargate service `bond-calc-api` (desired count from the `apiRunning` flag) and task definition, Cloud Map namespace, VPC link, HTTP API, Cognito, SSM parameters, 7-day log groups, optional nightly auto-off schedule; plus a shared ECR repository | Be referenced by application projects |
| **tools/golden** (Python, offline) | Generate golden fixtures from a pinned QuantLib-Python version | Be needed at build or runtime |

Seams for growth (named now, not built now):
- `IBondPricer`: add a lattice or QuantLib-backed pricer for callables/OAS; or a `double` pricer for batch work if decimal is too slow.
- `ICalendarProvider` / `IMarketProfileProvider`: swap JSON files for a database or vendor feed.
- `BondCalc.Core` is a normal class library: a CLI or Excel add-in can reference it directly later.
- `ICurveProvider` (future): needed only when G/I/Z-spreads come into scope.
- Price formatting (future): UST 32nds (`99-16`, `99-16+`, `99-163`) would be a parse/format concern in the API's DTO mapping (for example a `priceFormat` request option and a `PriceNotation` formatter). The core always works in decimal prices, so adding it later does not touch the core.
- Hosting: the API is a plain ASP.NET Core app with a host-neutral `Program.cs`, and compute is one CDK construct (`ApiCompute`). Upgrading to the ALB variant (requests over 30 s, ALB health checks, multiple tasks) or reverting to Lambda (re-add the `AddAWSLambdaHosting` call, swap the construct) touches only that construct and the HTTP API integration (ADR 0008).
- Token issuer: Cognito specifics are configuration plus one validator class; another OIDC provider is a configuration change (ADR 0007).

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
      SettlementDateResolver.cs, Rounding/, Health/ (incl. daily coverage-metric BackgroundService),
      Auth/          AuthOptions.cs, CognitoAccessTokenValidator.cs, ScopeRequirement.cs
      Dockerfile                   # DEPLOYED: multi-stage, sdk:10.0 -> aspnet:10.0-noble-chiseled-extra (arm64),
                                   # non-root, port 8080; also builds the health probe
    BondCalc.HealthProbe/          # tiny native-AOT console app: GET localhost:8080/health/live, exit 0/1
                                   # (chiselled image has no shell/curl for the ECS health check)
  .dockerignore
  infra/
    BondCalc.Infra/                # CDK app (C#): BondCalcStack (one instance: BondCalc-Demo) + shared EcrStack;
                                   # cdk.json context: region (default eu-west-2), apiRunning (default true);
                                   # compute isolated in one construct (ApiCompute: VPC, ECS/Fargate,
                                   # Cloud Map, VPC link)
  scripts/                         # demo-on.sh, demo-off.sh, demo-status.sh (AWS CLI one-liners, ADR 0009)
  tests/
    BondCalc.Core.Tests/           # unit + property tests (e.g. CsCheck or FsCheck)
    BondCalc.Golden.Tests/         # reads fixtures/*.json, compares within tolerance
      fixtures/ quantlib/*.json, treasury/*.json
    BondCalc.ReferenceData.Tests/  # calendar/profile file validation
    BondCalc.Api.Tests/            # WebApplicationFactory + FakeTimeProvider + TestTokens (test issuer)
    BondCalc.Benchmarks/           # BenchmarkDotNet: decimal solver cost
  tools/
    golden/  generate.py, cases.yaml, requirements.txt (pinned QuantLib), README.md
  docs/
    architecture.md, adr/
```

Project references point inward only: `Api -> ReferenceData -> Core`, `Api -> Core`. Core references nothing outside the BCL. `infra` references no application project (it deploys the container image pushed to ECR by CI, by commit-SHA tag).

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

    C->>A: POST /api/v1/bond-calculations<br/>Authorization: Bearer {access token}
    A->>A: validate JWT and scope (401 / 403 on failure, see section 6)
    A->>A: validate request (exactly one of yield / cleanPrice / dirtyPrice)
    A->>R: get MarketProfile + IBusinessCalendar
    alt settlementDate supplied
        A->>A: use it (source = "explicit")
    else settlementDate missing
        A->>T: GetUtcNow()
        A->>A: today in profile.TimeZoneId (America/New_York) -> tradeDate (rolled to business day)
        A->>P: Settlement.FromTradeDate(tradeDate, profile, calendar) = tradeDate + 1 business day
        Note over A: source = "defaulted"
    end
    A->>P: FromCleanPrice(bond, profile, settlement, price)
    P->>P: schedule -> cash flows -> accrued -> solve yield -> risk
    P-->>A: BondAnalytics (unrounded decimals)
    A->>A: apply output rounding rules
    A-->>C: 200 JSON (or 400/422 ProblemDetails)
```

## 6. REST API sketch

Base path `/api/v1`. JSON via System.Text.Json; OpenAPI document generated with `Microsoft.AspNetCore.OpenApi` (anonymous in Development only).

| Method | Path | Purpose | Access |
|---|---|---|---|
| POST | `/api/v1/bond-calculations` | Price from yield, or yield from clean/dirty price, plus accrued and risk | Bearer token, scope `bond-calc/calculate` |
| GET | `/api/v1/market-profiles` | List profiles and their conventions | Bearer token, scope `bond-calc/calculate` |
| GET | `/api/v1/market-profiles/{id}` | One profile | Bearer token, scope `bond-calc/calculate` |
| GET | `/api/v1/calendars/{id}` | Calendar coverage and holiday list (for transparency) | Bearer token, scope `bond-calc/calculate` |
| GET | `/health/live` | Liveness only, no detail | Anonymous |
| GET | `/health` | Readiness plus calendar-coverage check (degraded when a calendar is near its end) | Bearer token, scope `bond-calc/calculate` |

A single calculation endpoint (rather than `/price` and `/yield`) because both directions return the same analytics; the request says which quantity is the input.

All protected endpoints sit behind the fallback authorization policy (ADR 0007): a new endpoint is protected unless it is explicitly marked anonymous.

### Request

```http
POST /api/v1/bond-calculations HTTP/1.1
Host: <api-id>.execute-api.eu-west-2.amazonaws.com
Authorization: Bearer eyJraWQiOi...   (Cognito access token)
Content-Type: application/json
```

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
- Prices are per 100 face, as decimals only. UST 32nds notation (`99-17+`) is not accepted or returned for now (future seam, section 2).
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
| 401 | `unauthorized` | Missing, malformed, expired or wrongly signed token; wrong issuer; not an access token; `client_id` not allowed. Response carries `WWW-Authenticate: Bearer` (with `error="invalid_token"` when a token was sent) |
| 403 | `forbidden` | Valid token without scope `bond-calc/calculate` |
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
| Auth | Real `JwtBearer` validation against a test issuer and in-memory signing key; tokens minted by a `TestTokens` helper: no token, expired, wrong issuer, ID token, unknown `client_id` (401), missing scope (403), valid (200), `/health/live` anonymous | Authentication is never disabled in tests (ADR 0007) |
| Container image | CI builds the arm64 image (cross-published, no QEMU), runs it, checks `/health/live` returns 200 and that the health probe exits 0, and that the time-zone startup check passes (the image starts at all); then pushes to ECR tagged with the commit SHA. ECR basic scan-on-push results reviewed | ADR 0008, 0009 |
| Performance | `BondCalc.Benchmarks` plus a short load test (for example 20 requests/s) against the demo task to confirm 0.25 vCPU / 0.5 GB is enough | Before the first demo, ADR 0008 |
| Deployment smoke | After each deploy: `/health/live` returns 200; authenticated `/health` shows calendar coverage healthy (replaces the coverage alarm for the demo); an authenticated calculation with a known bond returns the expected golden values | Run against `BondCalc-Demo` (ADR 0009) |

**Pipeline outline (single demo environment, ADR 0009):** build and test -> build image -> run image checks -> push to ECR -> `cdk diff` (pull requests) / `cdk deploy BondCalc-Demo` (leaves the service on unless `-c apiRunning=false`) -> smoke test -> switch off if no demo is planned. Automated patching (weekly build, dependency bot) is deferred for the demo: rebuild and redeploy before a demo if the image is more than about a month old, or on a critical CVE.

## 9. Deployment (ADR 0008 for hosting, ADR 0009 for prototype operations, ADR 0006 for the rest)

Region: **eu-west-2 (London)** by default, set in the CDK stack `Env` from context `region` (in `cdk.json`), overridable with `cdk deploy -c region=<other>`. Bootstrap once with `cdk bootstrap aws://<account-id>/eu-west-2`. The hosting region does not affect market dates (US "today" is always `America/New_York`).

```mermaid
flowchart LR
    subgraph Callers
        M2M[Script / spreadsheet<br/>client credentials]
        User[Future UI user<br/>auth code + PKCE]
    end

    CI[CI pipeline<br/>OIDC role: build image,<br/>push, cdk deploy]

    subgraph Shared[Shared stack]
        ECR[(ECR bond-calc-api<br/>immutable SHA tags,<br/>scan on push, lifecycle)]
    end

    subgraph AWS[AWS eu-west-2 - one stack: BondCalc-Demo]
        Cognito[Amazon Cognito user pool<br/>resource server bond-calc<br/>scope bond-calc/calculate]
        HttpApi[API Gateway HTTP API<br/>stage throttling, access logs]
        subgraph VPC[VPC - public subnets, 2 AZs, no NAT]
            VpcLink[HTTP API VPC link<br/>own security group]
            CloudMap[Cloud Map service<br/>SRV: task IP + 8080<br/>ECS-managed health]
            Task[Fargate task arm64, desired 0 or 1<br/>0.25 vCPU / 0.5 GB<br/>.NET 10 Kestrel :8080, non-root<br/>chiselled-extra image<br/>calendars + profiles embedded<br/>SG: inbound 8080 from VPC link only]
        end
        SSM[(SSM Parameter Store<br/>/bond-calc/env/...)]
        CW[CloudWatch<br/>awslogs 7-day retention,<br/>EMF metrics, no alarms]
        Sched[EventBridge Scheduler<br/>optional nightly auto-off]
    end

    Operator[Operator<br/>demo-on / demo-off] -->|ecs update-service<br/>desired count 1 / 0| Task
    Sched -.->|desired count 0| Task

    CI -->|docker push| ECR
    CI -->|CloudFormation via CDK| AWS

    M2M -->|1. get token| Cognito
    User -->|1. login| Cognito
    M2M -->|2. HTTPS + Bearer| HttpApi
    User -->|2. HTTPS + Bearer| HttpApi
    HttpApi -->|private integration| VpcLink
    VpcLink -->|discover instance| CloudMap
    VpcLink -->|HTTP :8080, header passed through| Task
    Task -.->|registers, health| CloudMap
    ECR -.->|image pull at task start| Task
    SSM -.->|env / secrets at task start| Task
    Task -.->|JWKS once per task, refreshed by JwtBearer| Cognito
    Task -->|awslogs| CW
    HttpApi --> CW
```

| Concern | Choice |
|---|---|
| Compute | ECS Fargate service `bond-calc-api` in cluster `bond-calc-demo`, arm64, desired count **1 when on, 0 when off** (max 200 % during rolling deploys). Start 0.25 vCPU / 0.5 GB, measure decimal-math load, step up if needed. Plain Kestrel, no Lambda adapter. **Confirmed by the user** |
| Environments | **One: `BondCalc-Demo`** (ADR 0009, supersedes dev + prod from 0006). A second environment is another instance of the same stack class when needed |
| On/off | Manual, ADR 0009: AWS CLI one-liners (section 9.1); deploys honour CDK context `apiRunning` (default `true`). While off, the HTTP API returns 503; switching on takes 1-2 minutes. Optional EventBridge Scheduler auto-off nightly (Europe/London). `cdk destroy` only for final teardown (it changes the API URL and Cognito ids) |
| Cost (approximate, unverified) | On: about USD 0.40-0.55 per day. Off: about USD 1/month (Cloud Map private hosted zone, ECR storage, log storage; HTTP API, VPC link and Cognito have no idle charge) |
| Network | Dedicated VPC, public subnets only, no NAT gateway. Task has a public IP for outbound (ECR, CloudWatch, SSM, Cognito JWKS); its security group allows inbound 8080 only from the VPC link security group |
| Front door | API Gateway HTTP API (default endpoint, custom domain optional later) -> VPC link -> Cloud Map (SRV) -> task. Stage throttling as the cost/abuse cap. 30 s integration timeout |
| Image | Multi-stage Dockerfile, `dotnet publish -r linux-arm64`, runtime `aspnet:10.0-noble-chiseled-extra` (ICU + tzdata, non-root, no shell) pinned by digest; ReadyToRun optional. Pushed to ECR by CI, immutable commit-SHA tags, **basic** scan on push (no Inspector enhanced scanning, ADR 0009), lifecycle policy (untagged 1 day, keep last 10-20) |
| Health | Container health check runs a bundled probe binary against `/health/live`; ECS replaces unhealthy tasks and updates Cloud Map health. No ALB health checks |
| Deployments | Rolling (min healthy 100 %, max 200 %), deployment circuit breaker with automatic rollback; post-deploy smoke test |
| Patching | Demo: rebuild and redeploy before a demo if the image is over about a month old, and on critical CVEs. Weekly scheduled build plus dependency bot deferred until non-demo use (ADR 0009) |
| Reference data | Embedded in the image; changes ship by build and deploy, after the validation tests |
| Config and secrets | SSM Parameter Store / CDK values injected as task-definition env vars or `secrets` (read at task start; changes need a new deployment). The API holds no secrets; no Secrets Manager |
| Observability | JSON logs via `awslogs` (non-blocking) to CloudWatch, **7-day retention** for app and access logs; EMF metrics (solver failures; `CalendarCoverageDaysRemaining` emitted daily while running). **No alarms or SNS for the demo** (a task-count alarm would fire whenever it is off); calendar coverage checked via `/health` in the smoke test. The 0008 alarm set returns with a non-demo environment |
| IaC | CDK in C#, `infra/BondCalc.Infra`; compute in the `ApiCompute` construct; ECR in a shared stack; region and `apiRunning` from CDK context |
| Security posture (demo) | Kept: JWT (ADR 0007), HTTP API throttling, non-root image, inbound-closed task security group, no secrets in the API, ECR basic scanning. Deferred until non-demo use: Inspector enhanced scanning, automated patching, private subnets/NAT or VPC endpoints, IAM least-privilege review, separate prod account, WAF/edge filter, HTTP API JWT authorizer pre-filter, custom domain, CloudTrail/GuardDuty/Security Hub, alarms (full list in ADR 0009) |
| Startup checks | Fail fast if embedded JSON is invalid or a profile's `TimeZoneId` (for example `America/New_York`) cannot be resolved in the image; the circuit breaker rolls back such a deploy |
| Upgrade path | ALB variant (about USD 30-40/month) if requests need > 30 s, ALB health checks are needed, or traffic needs several tasks. Reverting to Lambda is low cost (host-neutral `Program.cs`, one CDK construct) |

### 9.1 Operations: switching the demo on and off (ADR 0009)

```bash
# ON (about 1-2 minutes until requests succeed)
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 1
aws ecs wait services-stable --region eu-west-2 --cluster bond-calc-demo --services bond-calc-api

# OFF
aws ecs update-service --region eu-west-2 --cluster bond-calc-demo --service bond-calc-api --desired-count 0

# STATUS
aws ecs describe-services --region eu-west-2 --cluster bond-calc-demo --services bond-calc-api \
  --query "services[0].{desired:desiredCount,running:runningCount}"

# Deploy a change but leave it off
cdk deploy BondCalc-Demo -c apiRunning=false
```

- A plain `cdk deploy BondCalc-Demo` leaves the service **on** (it resets desired count to the `apiRunning` flag, default `true`); switch off afterwards if no demo is planned.
- URL, Cognito user pool, client ids and secrets do not change across on/off cycles.
- `cdk destroy BondCalc-Demo` is for final teardown only: zero cost, but a new API URL and new Cognito ids/secrets on the next deploy.

## 10. Authentication flow (see ADR 0007)

```mermaid
sequenceDiagram
    participant C as Caller (script)
    participant Co as Cognito (user pool)
    participant G as API Gateway HTTP API
    participant A as BondCalc.Api (Fargate task)

    C->>Co: POST /oauth2/token<br/>grant_type=client_credentials, scope=bond-calc/calculate<br/>(client id + secret)
    Co-->>C: access token (JWT, 60 min)
    Note over C: cache token until shortly before expiry
    C->>G: POST /api/v1/bond-calculations<br/>Authorization: Bearer {token}
    G->>A: forward request unchanged (VPC link, Cloud Map)
    A->>A: JwtBearer: signature (JWKS, RS256), issuer, exp/nbf (1 min skew)
    A->>A: token_use = access, client_id in allow-list
    alt token invalid or missing
        A-->>C: 401 + WWW-Authenticate: Bearer (ProblemDetails)
    else scope bond-calc/calculate missing
        A-->>C: 403 (ProblemDetails)
    else authorized
        A->>A: calculate (section 5)
        A-->>C: 200 JSON
    end
```

Users of a future UI follow the same path, except that step 1 is a Cognito managed-login authorization-code flow with PKCE. Locally, tokens come from `dotnet user-jwts` (manual runs) or the `TestTokens` helper (automated tests); no AWS access is needed.

## 11. Open questions

Settled: hosting is a .NET container on ECS Fargate via VPC link + Cloud Map (ADR 0008). Prototype operations are settled by ADR 0009: one `BondCalc-Demo` environment in eu-west-2, manual on/off via desired count, ECR basic scanning only (no Inspector enhanced scanning), 7-day logs, no alarms.

1. **JWT for the demo (needs an explicit answer).** JWT stays as decided in ADR 0007. Did "let's not worry about security" also mean dropping JWT for the demo? If so: every endpoint becomes anonymous on a public `execute-api.eu-west-2` URL, callable by anyone who finds it while the demo is on; no Cognito token step. Recommendation if dropped: keep (and tighten, for example 5 requests/s, burst 10) HTTP API throttling, and implement it as a configuration switch defaulting to auth on, recorded in a new ADR, so re-enabling is a deploy, not a rewrite.
2. Add the optional nightly auto-off (EventBridge Scheduler, Europe/London 22:00)? Recommended.
3. Confirm the working assumptions in section 1 (users, instruments, markets, accuracy bar).
4. Who calls the API first: only scripts/spreadsheets (machine-to-machine), or also humans through a UI? Decides whether the Cognito user-login client and managed login are set up now.
5. Where the repository and CI live (for example GitHub Actions with OIDC to AWS), or whether demo deploys run from a workstation for now. Custom domain: later (deferred).
6. Implementation checks (not user decisions): confirm the `aspnet:10.0-noble-chiseled-extra` arm64 tag and pin its digest; confirm Fargate arm64, HTTP API VPC link / Cloud Map integration and Cognito in eu-west-2, the "no idle charge" for HTTP API VPC links, and eu-west-2 prices.
