# 0011. Separate price, yield and accrued-interest endpoints

- Status: Accepted. **Confirmed by the user** on 2026-12-23.
- Date: 2026-12-23
- Supersedes in part: [ADR 0001](0001-dotnet-10-rest-api.md) and [architecture.md](../architecture.md) section 6, which proposed one `POST .../bond-calculations` endpoint with an `input.type` switch.

## Context

The first API design had one calculation endpoint. The caller chose what to compute with `input.type` (`yield`, `cleanPrice` or `dirtyPrice`), and every response carried price, yield, accrued and risk. The user asked whether price and yield should be separate endpoints, and whether accrued interest needs its own.

Accrued interest depends only on the bond terms and the settlement date. With price and yield endpoints alone, a caller would have to supply a made-up price or yield to get it.

## Options considered

| Option | For | Against |
|---|---|---|
| A. One `bond-calculations` endpoint with `input.type` | One route; one request type | Meaning of a request depends on a field; "one of" schema in OpenAPI, which some client generators handle poorly; invalid combinations are easy to send |
| **B. `price`, `yield` and `accrued-interest` endpoints** | Each route says what it returns; plain request types; simpler validation; accrued available without a price; per-endpoint logs and limits later | Three routes to document and test |

## Decision

Option B. Three POST endpoints under `/api/bond-calculation-service`, all requiring scope `bond-calc/calculate`:

- `POST /price`: request base + `yield` (required). Returns the full analytics response.
- `POST /yield`: request base + exactly one of `cleanPrice` or `dirtyPrice`. Returns the full analytics response plus solver diagnostics.
- `POST /accrued-interest`: request base only. Returns accrued per 100 face, accrued days, day-count id, previous and next coupon dates, coupon amount and warnings. No solver and no risk.

The request base is `bond`, optional `settlementDate` or `tradeDate` (ADR 0004 defaulting applies). `price` and `yield` also accept `include: ["cashFlows"]`. Every response carries the `settlement` block.

They stay POST for the reasons in ADR 0001. The core is unchanged apart from exposing accrued on its own (`IBondPricer.Accrued`).

## Consequences

- The front end can show accrued interest before a price is entered, and work out total settlement cash.
- `price` and `yield` both return accrued and risk, so callers rarely need two requests.
- New calculations (risk only, spreads, yield to call) are added as new endpoints rather than new `input.type` values.
- Cash-flow and schedule endpoints are not added now; they can be added later if the front end needs them.
