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
| Deployment | AWS Lambda (`dotnet10`, arm64) running the ASP.NET Core app behind an API Gateway HTTP API, **confirmed over Fargate because usage is occasional with long quiet gaps**; container path kept open (host-neutral `Program.cs`, Dockerfile built in CI, compute in one CDK construct); calendars embedded in the package; config in env vars / SSM Parameter Store; CloudWatch logs, EMF metrics, alarms; CDK in C#; separate `dev` and `prod` stacks | [0006](adr/0006-aws-deployment.md) |
| Authentication | JWT bearer access tokens issued by an Amazon Cognito user pool (client credentials for machines, auth code + PKCE for users); validated in the app with `JwtBearer`; scope `bond-calc/calculate` required everywhere except `/health/live` | [0007](adr/0007-jwt-authentication.md) |
| Price format | Decimal prices only (for example `99.53125`). UST 32nds notation (`99-17+`) is **out of scope for now** | (this page, section 6) |

### Working assumptions (defaults, not yet confirmed by the user)

1. **Users:** a personal or small-team analytical tool. No multi-tenancy, no persistence. Access requires a JWT (ADR 0007). Usage pattern **confirmed by the user**: occasional calculations with long quiet gaps (the reason for Lambda, ADR 0006).
2. **Instruments:** fixed-coupon bullets and zero-coupon bonds first. FRNs, inflation-linked, amortizing, callable/putable come later (callables and OAS through the `IBondPricer` seam).
3. **Markets:** US Treasuries and US corporates first. Conventions are data (market profiles), so adding gilts or Bunds should mean adding configuration, not code branches.
4. **Accuracy:** match QuantLib and published US Treasury worked examples to 1e-6 per 100 face in price (internal target is tighter: see section 7).
5. **Data:** bond terms are passed in each request. Reference data (market profiles, calendars) is hand-maintained in the repo. No real-time prices or feeds.
6. **Cold starts:** a cold start of roughly a second after an idle period is acceptable for occasional use (ADR 0006).
7. **Hosting location:** running outside AWS is not planned (ADR 0006).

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
| **BondCalc.Api** | HTTP endpoints, JWT validation and scope policies, request validation, resolving a missing settlement date from `TimeProvider`, mapping DTOs, output rounding, OpenAPI, health checks; Lambda hosting adapter (no-op outside Lambda) | Contain analytics or convention logic beyond "which profile and which date"; issue tokens or hold secrets |
| **infra/BondCalc.Infra** (CDK, C#) | Define AWS resources per environment: Lambda, HTTP API, Cognito, SSM parameters, log groups, alarms | Be referenced by application projects |
| **tools/golden** (Python, offline) | Generate golden fixtures from a pinned QuantLib-Python version | Be needed at build or runtime |

Seams for growth (named now, not built now):
- `IBondPricer`: add a lattice or QuantLib-backed pricer for callables/OAS; or a `double` pricer for batch work if decimal is too slow.
- `ICalendarProvider` / `IMarketProfileProvider`: swap JSON files for a database or vendor feed.
- `BondCalc.Core` is a normal class library: a CLI or Excel add-in can reference it directly later.
- `ICurveProvider` (future): needed only when G/I/Z-spreads come into scope.
- Price formatting (future): UST 32nds (`99-16`, `99-16+`, `99-163`) would be a parse/format concern in the API's DTO mapping (for example a `priceFormat` request option and a `PriceNotation` formatter). The core always works in decimal prices, so adding it later does not touch the core.
- Hosting: the API is a plain ASP.NET Core app with a host-neutral `Program.cs`; a `Dockerfile` is kept building in CI and compute is one CDK construct, so moving from Lambda to ECS Fargate means adding ECR and swapping that construct (ADR 0006, including its revisit triggers).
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
      Program.cs, Dockerfile (CI smoke test only), Endpoints/, Contracts/ (request/response DTOs),
      SettlementDateResolver.cs, Rounding/, Health/,
      Auth/          AuthOptions.cs, CognitoAccessTokenValidator.cs, ScopeRequirement.cs
  infra/
    BondCalc.Infra/                # CDK app (C#): BondCalcStack, instantiated for dev and prod;
                                   # compute isolated in one construct (ApiCompute: Lambda today)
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

Project references point inward only: `Api -> ReferenceData -> Core`, `Api -> Core`. Core references nothing outside the BCL. `infra` references no application project (it deploys the published Api package).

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
Host: <api-id>.execute-api.<region>.amazonaws.com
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
| Container smoke | CI builds the `Dockerfile`, runs the image and checks `/health/live` returns 200 (keeps the Fargate option working; image not deployed) | ADR 0006 |
| Deployment smoke | After each deploy: `/health/live` returns 200; an authenticated calculation with a known bond returns the expected golden values | Run by the pipeline against dev, then prod |

## 9. Deployment (see ADR 0006)

```mermaid
flowchart LR
    subgraph Callers
        M2M[Script / spreadsheet<br/>client credentials]
        User[Future UI user<br/>auth code + PKCE]
    end

    subgraph AWS[AWS account - one stack per environment: BondCalc-Dev, BondCalc-Prod]
        Cognito[Amazon Cognito user pool<br/>resource server bond-calc<br/>scope bond-calc/calculate]
        HttpApi[API Gateway HTTP API<br/>stage throttling, access logs]
        Lambda[Lambda dotnet10 arm64<br/>BondCalc.Api ASP.NET Core<br/>calendars + profiles embedded]
        SSM[(SSM Parameter Store<br/>/bond-calc/env/...)]
        CW[CloudWatch<br/>logs, EMF metrics, alarms]
        SNS[SNS topic<br/>alarm email]
    end

    CI[CI pipeline<br/>OIDC role, cdk deploy] -->|CloudFormation via CDK| AWS

    M2M -->|1. get token| Cognito
    User -->|1. login| Cognito
    M2M -->|2. HTTPS + Bearer| HttpApi
    User -->|2. HTTPS + Bearer| HttpApi
    HttpApi -->|proxy, header passed through| Lambda
    Lambda -.->|JWKS fetched lazily on first request, cached| Cognito
    SSM -.->|config at deploy time| Lambda
    Lambda --> CW
    HttpApi --> CW
    CW --> SNS
```

| Concern | Choice |
|---|---|
| Compute | One Lambda function hosting the whole ASP.NET Core app (`AddAWSLambdaHosting`), 1024 MB, arm64, ReadyToRun. Chosen over Fargate (about USD 11-15/month via VPC link, 30-40/month with an ALB; approximate list prices) because usage is occasional with long quiet gaps |
| Cold starts | Assumed acceptable (about 1 s). Plan: ReadyToRun, measure init duration in dev, then SnapStart only once `dotnet10` support is confirmed in the SnapStart docs (JWKS fetched lazily, not at init), then provisioned concurrency |
| Keeping the container option open | Host-neutral `Program.cs` (only the hosting call differs); `Dockerfile` built and smoke-tested in CI, not deployed; compute isolated in one CDK construct |
| Revisit triggers | Steady all-day traffic; cold starts unacceptable after mitigation; synchronous calls needing > 30 s or > 6 MB payloads; a need to run off AWS |
| Front door | API Gateway HTTP API, default endpoint (custom domain optional later); throttling plus Lambda reserved concurrency as cost caps |
| Reference data | Embedded in the package; changes ship by deploy, after the validation tests |
| Config and secrets | Environment variables / SSM Parameter Store (non-secret). The API holds no secrets; no Secrets Manager |
| Observability | JSON logs to CloudWatch with set retention; EMF custom metrics (solver failures, `CalendarCoverageDaysRemaining`); prod alarms to SNS email |
| IaC | CDK in C#, `infra/BondCalc.Infra` |
| Environments | `dev` and `prod` stacks with separate resources, including separate Cognito user pools; prod to its own account when more than one person deploys |
| Startup checks | Fail fast if embedded JSON is invalid or a profile's `TimeZoneId` cannot be resolved on the host |

## 10. Authentication flow (see ADR 0007)

```mermaid
sequenceDiagram
    participant C as Caller (script)
    participant Co as Cognito (user pool)
    participant G as API Gateway HTTP API
    participant A as BondCalc.Api (Lambda)

    C->>Co: POST /oauth2/token<br/>grant_type=client_credentials, scope=bond-calc/calculate<br/>(client id + secret)
    Co-->>C: access token (JWT, 60 min)
    Note over C: cache token until shortly before expiry
    C->>G: POST /api/v1/bond-calculations<br/>Authorization: Bearer {token}
    G->>A: forward request unchanged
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

Hosting model (Lambda vs container) is settled: Lambda, confirmed by the user (ADR 0006).

1. Confirm the working assumptions in section 1 (users, instruments, markets, accuracy bar, cold-start tolerance, AWS-only hosting).
2. AWS region (for example `us-east-1` for US markets) and whether a custom domain is wanted now or later.
3. Who calls the API first: only scripts/spreadsheets (machine-to-machine), or also humans through a UI? Decides whether the Cognito user-login client and managed login are set up now.
4. Where the repository and CI live (for example GitHub Actions with OIDC to AWS), and whether one AWS account with two stacks is acceptable to start.
