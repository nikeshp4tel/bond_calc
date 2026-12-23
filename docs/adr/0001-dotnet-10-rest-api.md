# 0001. .NET 10 REST API as the platform and first interface

- Status: Accepted
- Date: 2026-12-23

## Context

The opening proposal assumed Python with a library-plus-CLI first and a REST API later. The user has decided the system is a **.NET 10 REST API**. That makes the whole system C#: the analytics core, reference-data handling and the API. .NET 10 is the current Long Term Support release (November 2025), which suits a calculator that should not need a forced platform upgrade soon.

## Options considered

| Option | Pros | Cons |
|---|---|---|
| **A. ASP.NET Core minimal API over a separate core class library** | Smallest amount of ceremony; built-in OpenAPI, ProblemDetails, DI, `TimeProvider`; core is reusable by a CLI, Excel add-in or worker later | Need discipline to keep endpoints thin |
| B. ASP.NET Core MVC controllers over a core library | Familiar to many teams; attribute routing and filters | More boilerplate for a handful of endpoints; no capability we need that A lacks |
| C. All logic inside the API project | One project | Analytics become entangled with HTTP; hard to test in isolation or reuse; rejected |

gRPC was not considered: there is no stated high-throughput or service-to-service need.

## Decision

Option A.

- `BondCalc.Core`: pure class library (`net10.0`), no dependencies beyond the BCL, no I/O, no clock access.
- `BondCalc.ReferenceData`: loads market profiles and calendars from embedded JSON.
- `BondCalc.Api`: ASP.NET Core minimal API; endpoints validate, resolve settlement date, map DTOs, call the core and round output.
- Errors as RFC 9457 ProblemDetails; OpenAPI via `Microsoft.AspNetCore.OpenApi`.
- Path prefix `/api/bond-calculation-service` (changed by the user on 2026-12-23 from the originally proposed `/api/v1`; no version segment for now).
- The calculation endpoints (originally one `bond-calculations`, split into `price`, `yield` and `accrued-interest` by [ADR 0011](0011-separate-price-yield-accrued-endpoints.md)) are **POST** (agreed with the user 2026-12-23), although each is a safe, repeatable read that creates nothing. Reasons: the request carries the full bond terms plus nested input and options, which belong in a JSON body; a GET body has no defined meaning and API Gateway, proxies and clients may drop it; a flat query string is harder to validate and document and risks URL length limits; GET's caching benefit does not apply (every request carries a bearer token, and a defaulted settlement date changes daily); and CORS preflight happens for either method because of the `Authorization` header. The HTTP `QUERY` method is not yet well supported. When bonds are stored and addressable by identifier (ISIN/CUSIP), add a GET alongside them, e.g. `GET /api/bond-calculation-service/bonds/{isin}/analytics?cleanPrice=...&settlementDate=...`.
- Dates are `DateOnly` everywhere in the domain and on the wire (ISO 8601 `yyyy-MM-dd`).
- Banned-API analyzer (`Microsoft.CodeAnalysis.BannedApiAnalyzers`) in `BondCalc.Core` forbids `DateTime.Now`, `DateTime.Today`, `DateTime.UtcNow`, `DateTimeOffset.Now/UtcNow` and file I/O, so the "pure core" rule is enforced by the build, not by review.

## Consequences

- The Python package layout from the opening discussion is superseded; see [architecture.md](../architecture.md) for the .NET solution layout.
- QuantLib is not natively available in .NET; how golden values are produced is settled in [ADR 0002](0002-own-core-quantlib-test-oracle.md).
- A CLI is no longer the first interface; it can be added later as a thin `BondCalc.Cli` project referencing `BondCalc.Core` and `BondCalc.ReferenceData`.
- The API is stateless (bond terms are passed per request), so it scales horizontally without coordination if that is ever needed.
- Hosting and access control were decided later: AWS deployment in [ADR 0006](0006-aws-deployment.md), JWT authentication in [ADR 0007](0007-jwt-authentication.md). Neither changes the code structure above.
