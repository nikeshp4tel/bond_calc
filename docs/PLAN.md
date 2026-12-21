# Bond Calculator: Implementation Plan

A bond analytics calculator: an **ASP.NET Core web service** that does all the math, and a **React + Vite + TypeScript** single-page app for input and display.

---

## 1. Goals and scope

### Version 1 (MVP)
For a plain fixed-coupon bullet bond, the user enters bond terms plus **either a price or a yield** and gets back:

| Output | Notes |
|---|---|
| Clean price, dirty price, accrued interest | Per 100 face and in currency |
| Yield to maturity (YTM) | Solved from price, or used as the input |
| Current yield | Annual coupon / clean price |
| Macaulay duration, modified duration | In years |
| Convexity | |
| DV01 (PV01) | Price change for a 1 bp yield move, per 100 face and per position |
| Cash flow schedule | Date, coupon, principal, discount factor, PV |

**Inputs:** face value, coupon rate, issue date (optional), settlement date, maturity date, coupon frequency (annual, semiannual, quarterly, monthly), day count convention, and either a clean price or a yield.

**Day count conventions:** 30/360 (US), 30E/360, ACT/360, ACT/365F, ACT/ACT (ICMA).

### Out of scope for v1 (candidates for later)
- Business-day calendars and holiday adjustment (v1 uses unadjusted dates)
- Odd (short or long) first or last coupons
- Callable and putable bonds (yield to call, yield to worst), sinking funds
- Floating-rate notes, zero-coupon specifics, inflation-linked bonds
- Ex-dividend periods
- Spread measures (G-spread, Z-spread) and curve building
- User accounts and persistence

---

## 2. Architecture

```
┌──────────────────────────┐   HTTPS/JSON    ┌──────────────────────────────┐
│  React SPA (Vite + TS)   │ ──────────────▶ │  BondCalc.Api (ASP.NET Core)  │
│  - forms / validation    │                 │  - minimal API endpoints      │
│  - results + charts      │ ◀────────────── │  - request validation         │
│  - generated API client  │   OpenAPI spec  │  - OpenAPI document           │
└──────────────────────────┘                 └──────────────┬───────────────┘
                                                            │ in-process
                                             ┌──────────────▼───────────────┐
                                             │  BondCalc.Core (class lib)    │
                                             │  pure math, no ASP.NET deps   │
                                             └──────────────────────────────┘
```

Design principles:
- **All the financial math lives in `BondCalc.Core`.** It is pure and deterministic, with no I/O, so it can be unit-tested heavily and reused (for example from a CLI or Excel add-in later).
- **The API is stateless.** Each request contains the full bond definition, so there is no database in v1.
- **The OpenAPI spec is the contract.** The frontend's TypeScript types and client are generated from it, so the backend and frontend can't drift apart.

---

## 3. Repository layout

```
bond_calc/
├── BondCalc.sln
├── src/
│   ├── BondCalc.Core/            # domain + math
│   └── BondCalc.Api/             # ASP.NET Core web service
├── tests/
│   ├── BondCalc.Core.Tests/      # xUnit unit tests
│   └── BondCalc.Api.Tests/       # integration tests (WebApplicationFactory)
├── web/                          # React + Vite + TypeScript app
├── docs/
│   └── PLAN.md
├── .github/workflows/ci.yml
├── docker-compose.yml            # optional: run api + web together
└── README.md
```

---

## 4. Backend: .NET

**Stack:** .NET 10 (LTS), ASP.NET Core minimal APIs, built-in OpenAPI (`Microsoft.AspNetCore.OpenApi`) with Scalar or Swagger UI, FluentValidation (or data annotations), xUnit + FluentAssertions.

### 4.1 `BondCalc.Core` modules

| Area | Types / responsibilities |
|---|---|
| Model | `Bond` (face, coupon, dates, frequency, day count), `Frequency` enum, `DayCountConvention` enum |
| Day count | `IDayCounter` + one implementation per convention: `YearFraction(start, end, refStart, refEnd)` |
| Schedule | `ScheduleGenerator`: rolls coupon dates **backward from maturity** by the period length, with end-of-month handling |
| Cash flows | `CashFlow` (date, coupon, principal, total); builds the remaining flows after settlement |
| Accrued | `AccruedInterestCalculator`: previous coupon date → settlement, using the day count |
| Pricing | `BondPricer`: dirty price from yield using the standard street convention. Discounting is `(1 + y/f)^-(n - 1 + w)`, where `w` is the fraction of the period remaining to the next coupon. Clean = dirty − accrued |
| Yield solver | `YieldSolver`: Newton–Raphson using the analytic derivative, falling back to bisection/Brent if it doesn't converge. Tolerance 1e-10, iteration cap |
| Risk | `RiskCalculator`: Macaulay and modified duration, convexity, DV01 (analytic, cross-checked by bumping ±1 bp in tests) |
| Facade | `BondAnalytics.Analyze(bond, settlement, PriceOrYield) → AnalyticsResult` |

**Numeric type decision:** use `double` for the internal math, because the solver and exponentiation need it and `decimal` has no `Pow`. Round only at the output edge, for example to 6 decimal places for prices and 8 for yields. Write this down in code comments.

### 4.2 API endpoints (v1)

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/v1/bonds/analyze` | Body: bond terms + settlement + **either** `cleanPrice` **or** `yield`. Returns the full analytics result, including the cash flow schedule |
| `GET` | `/api/v1/reference/conventions` | Lists the supported day counts and frequencies, with display names, to fill the UI dropdowns |
| `GET` | `/health` | Liveness check |

Example request and response:

```jsonc
// POST /api/v1/bonds/analyze
{
  "faceValue": 1000000,
  "couponRate": 0.045,          // decimal, not percent
  "issueDate": "2024-02-15",
  "maturityDate": "2034-02-15",
  "settlementDate": "2026-12-21",
  "frequency": "SemiAnnual",
  "dayCount": "Thirty360US",
  "yield": 0.0412               // or "cleanPrice": 102.35
}

// 200 OK
{
  "cleanPrice": 102.3517,
  "dirtyPrice": 103.2142,
  "accruedInterest": 0.8625,
  "accruedDays": 69,
  "yieldToMaturity": 0.0412,
  "currentYield": 0.04397,
  "macaulayDuration": 6.12,
  "modifiedDuration": 6.00,
  "convexity": 43.8,
  "dv01": 0.0619,               // per 100 face
  "positionDv01": 619.4,        // for faceValue
  "cashFlows": [
    { "date": "2027-02-15", "coupon": 2.25, "principal": 0, "discountFactor": 0.9935, "presentValue": 2.2354 }
  ]
}
```
*(The numbers above only illustrate the shape of the response.)*

### 4.3 Cross-cutting concerns
- **Validation:** maturity after settlement, coupon ≥ 0, face > 0, exactly one of price or yield. Errors return RFC 7807 `ProblemDetails` with a message for each field.
- **CORS:** allow the Vite dev origin (`http://localhost:5173`) in Development, and a configured origin list in Production.
- **JSON:** enums serialized as strings, dates as `DateOnly` in ISO-8601 (`yyyy-MM-dd`).
- **Logging:** the built-in `ILogger` with structured logs. Add OpenTelemetry later if needed.
- **Versioning:** a `/api/v1` route prefix.

---

## 5. Frontend: React + Vite

**Stack**

| Concern | Choice |
|---|---|
| Build / dev server | Vite |
| Language | TypeScript (strict) |
| UI framework | React 19 |
| Components / styling | Tailwind CSS + shadcn/ui |
| Forms & validation | React Hook Form + Zod (mirrors the server rules) |
| Server state | TanStack Query |
| API client | `openapi-typescript` + `openapi-fetch`, generated from the API's OpenAPI document |
| Tables | TanStack Table |
| Charts | Recharts |
| Testing | Vitest + React Testing Library; Playwright for end-to-end tests |
| Lint/format | ESLint + Prettier |

### 5.1 Screens and components (v1)
One page with a two-column layout:

- **`BondInputForm`**: bond terms; a **Solve for: Price ⇄ Yield** toggle that swaps the input field; percent inputs shown as %, sent as decimals; date pickers; convention dropdowns filled from `/reference/conventions`.
- **`ResultsSummary`**: key-figure cards (clean and dirty price, YTM, accrued, durations, convexity, DV01).
- **`CashFlowTable`**: the schedule, with totals.
- **`CashFlowChart`**: bars for each cash flow's PV.
- **`PriceYieldChart`**: the price–yield curve around the current yield (±300 bp), with the current point marked. This calls `analyze` across a yield grid; a `/curve` endpoint could be added later.
- Preset example bonds (for example "10Y semiannual 4.5%") so the app can be tried quickly.
- Inputs saved in the URL query string so a calculation can be shared as a link.

### 5.2 Frontend structure
```
web/src/
├── api/          # generated schema.d.ts + typed client wrapper
├── features/bond/
│   ├── BondInputForm.tsx
│   ├── ResultsSummary.tsx
│   ├── CashFlowTable.tsx
│   ├── CashFlowChart.tsx
│   ├── PriceYieldChart.tsx
│   ├── schema.ts           # Zod schema
│   └── useAnalyzeBond.ts   # TanStack Query mutation
├── components/ui/          # shadcn components
├── lib/format.ts           # number/percent/date formatting
└── App.tsx
```

### 5.3 Dev workflow
- `dotnet run --project src/BondCalc.Api` serves on `https://localhost:5001`.
- `npm run dev` in `web/` starts Vite, which **proxies `/api` → the .NET backend** (`vite.config.ts` `server.proxy`), so CORS isn't needed in dev.
- `npm run gen:api` regenerates TypeScript types from `/openapi/v1.json`.

---

## 6. Testing strategy

| Layer | What | How |
|---|---|---|
| Core math | Each day count, schedule generation (end-of-month, settlement on a coupon date), accrued, price ⇄ yield round trip, duration and convexity | xUnit, with **reference values from Excel's `PRICE`, `YIELD`, `ACCRINT`, `DURATION`, `MDURATION`** and textbook examples |
| Property tests | `Yield(Price(y)) ≈ y`; price decreases as yield rises; a bond priced at its own coupon rate on a coupon date is worth 100 | FsCheck (optional) |
| API | Validation errors, happy path, enum/date serialization | `WebApplicationFactory` integration tests |
| Frontend unit | Zod schema, formatters, form behavior | Vitest + Testing Library |
| End to end | Enter a bond → see results | Playwright against the running API + web app |

CI (GitHub Actions): `dotnet build` + `dotnet test`, then `npm ci`, `npm run lint`, `npm test`, `npm run build`, and finally Playwright end-to-end tests.

---

## 7. Delivery phases

| Phase | Deliverable | Done when |
|---|---|---|
| **0. Scaffold** | Solution, projects, Vite app, CI workflow, README | `dotnet test` and `npm run build` pass in CI |
| **1. Core math** | Day counts, schedule, accrued, pricer, yield solver, risk | Unit tests match the Excel reference values to 1e-6 |
| **2. API** | `analyze` + `conventions` endpoints, validation, OpenAPI, CORS | Integration tests pass; Swagger/Scalar UI works |
| **3. Frontend MVP** | Form, results summary, cash flow table, generated client | Can solve price↔yield end to end in the browser |
| **4. Visualization & polish** | Charts, presets, shareable URL, error and loading states, responsive layout | Playwright end-to-end test passes |
| **5. Packaging** | Dockerfiles, `docker-compose.yml`, optional hosting (Azure App Service / Container Apps + Static Web Apps) | `docker compose up` runs the full app |

---

## 8. Open decisions
1. **Hosting target** (Azure, AWS, self-hosted container) only affects phase 5.
2. **Should the SPA be served from the API** (one deployable, `UseStaticFiles`) or deployed separately (CDN/static host)? The proposed default is separate in dev and either in prod.
3. **Which v2 features come first:** odd coupons, holiday calendars, or callable bonds / yield to worst.
