# 0004. Optional settlement date, defaulted from the clock at the API edge

- Status: Accepted
- Date: 2026-12-23
- Confirmed by the user on 2026-12-23: a missing settlement date means trade date = today (in the market's time zone, `America/New_York` for US markets) and settlement = trade date + 1 business day (T+1) for US markets (Option B).

## Context

The user decided that callers may pass a settlement date, and if they do not, "today" is used (later refined by the user to "today plus one business day", that is, today is the trade date). Settlement date drives accrued interest, the fraction of the current coupon period, and therefore dirty price and yield; a one-day difference changes the answer.

Three sharp edges:

1. **Purity.** The core must stay deterministic and testable, so it must never read the clock itself.
2. **Which "today".** The server's local time zone and UTC are both wrong for a US bond: at 20:00 in New York the UTC date is already tomorrow. A container's local zone is usually UTC.
3. **What "today" means in market terms.** For a bond bought today, the market settlement date is not today: US Treasuries and US corporates settle T+1 business day. Pricing with settlement = today gives one day less accrued than a trader's screen (Bloomberg YAS, for example, defaults settlement to the market's regular settlement from today's trade date).

## Options considered

| Option | Meaning of a missing `settlementDate` | Pros | Cons |
|---|---|---|---|
| A. Settlement = today literally | Accrual up to today | Simplest; matches the literal request | Differs from market screens by the settlement lag; on a weekend or holiday it produces a non-business settlement date |
| **B. Trade date = today; settlement = trade date + profile lag in business days** | What a trade done today would settle at | Matches market practice and reference systems; lag and calendar come from the market profile, so gilts/Bunds work by configuration | One more concept (trade date); needs a calendar covering the next few days (see ADR 0005) |
| C. Require the settlement date | Never default | Most explicit | Contradicts the user's decision |

Clock sources considered: `DateTime.Now` in code (untestable, banned in the core), server local zone (deployment-dependent), UTC (wrong date for part of the US day), **market time zone from the profile via `TimeProvider`** (deterministic and testable).

## Decision

**Option B, with the clock read only at the API edge through `TimeProvider`.**

- The request has optional `settlementDate` and optional `tradeDate`; supplying both is a 400.
  - `settlementDate` given: used as is (must still be after issue/dated date and before maturity).
  - else `tradeDate` given: settlement = `Settlement.FromTradeDate(tradeDate, profile, calendar)`.
  - else: `tradeDate` = today, settlement as above.
- **Today** = `TimeProvider.GetUtcNow()` converted to the market profile's `TimeZoneId` (`America/New_York` for UST and US corporates; IANA ids work cross-platform in .NET), then `DateOnly` of that local time. No intraday cut-off for now.
- If today is not a business day in the profile's calendar, the trade date rolls forward to the next business day before adding the lag.
- `Settlement.FromTradeDate` is a pure core function: `calendar.AddBusinessDays(tradeDate, profile.SettlementLagBusinessDays)`. The core API signatures keep `DateOnly settlement` as a required parameter.
- `TimeProvider.System` is registered in DI in production; tests use `FakeTimeProvider` (`Microsoft.Extensions.TimeProvider.Testing`).
- The response always echoes how settlement was determined:
  `"settlement": { "date": "...", "source": "explicit" | "fromTradeDate" | "defaulted", "tradeDate": "...", "rule": "T+1 business days, calendar US-GOVT-BOND, today in America/New_York" }`.

## Consequences

- Identical requests can return different results on different days when `settlementDate` is omitted. The echoed settlement block makes every response reproducible: resend with that date to get the same numbers. Responses with a defaulted date must not be cached across days.
- Defaulting depends on the calendar covering today plus the lag; if it does not, the request fails with 422 `calendar-coverage-exceeded` (ADR 0005) rather than silently guessing.
- Tests must cover: New York evening when UTC has rolled over, Friday trade settling Monday, a trade before a holiday, today being a Saturday, and DST transition days.
- The lag is data: UST and US corporates use `SettlementLagBusinessDays = 1`; other markets set their own lag in their profile without code changes.
- Not decided: an intraday cut-off (for example, after the market close, treat the trade date as the next business day). Not needed for an analytical tool; add to the profile later if wanted.
