# 0005. Hand-maintained holiday calendars behind an interface

- Status: Accepted
- Date: 2026-12-23

## Context

Business-day calendars are needed to (1) compute settlement from a trade date (ADR 0004), (2) roll a settlement date or trade date to a business day, and (3) adjust coupon payment dates (Following for US bonds). The user chose a **hand-maintained list for now**, replaceable later.

For US street-convention price/yield, accrual periods and discounting use the **unadjusted** coupon dates, so calendars do not change price or yield for a given settlement date; they change which settlement date is used and which payment dates are displayed. That limits the damage a calendar error can do and informs the coverage policy below.

Sharp edge: a hand-maintained list covers a finite range of years. Calendars must say what they cover, and the system must behave predictably outside it. A 30-year bond's payment dates run decades beyond any maintained list.

## Options considered

Data source:

| Option | Pros | Cons |
|---|---|---|
| **A. Hand-maintained JSON lists, explicit coverage, behind `ICalendarProvider`** | User's choice; transparent and reviewable; trivial to load | Someone must extend them every year; coverage ends |
| B. Rule-based generation (for example "third Monday of February", Easter computus, observed-date rules) | Covers any year | Rules and their exceptions (one-off closures, changing law) are code to get right; deferred |
| C. Vendor or public feed | Authoritative, maintained by others | Dependency and integration work; deferred |

Behaviour outside coverage:

| Option | Pros | Cons |
|---|---|---|
| Silently treat as weekends-only | Never fails | Wrong settlement dates without anyone noticing; rejected for settlement |
| Fail for every date outside coverage | Safe | Any long bond fails to price because its final payment dates are out of range |
| **Fail where it changes the answer, fall back with a warning where it does not** | Safe and usable | Two behaviours to document and test |

## Decision

**Data:** Option A.

- One JSON file per calendar in `BondCalc.ReferenceData/calendars/`, embedded as a resource:

  ```json
  {
    "id": "US-GOVT-BOND",
    "description": "US government securities market",
    "source": "SIFMA recommended holiday schedule (verify per year)",
    "coverage": { "from": "2020-01-01", "to": "2028-12-31" },
    "weekend": ["Saturday", "Sunday"],
    "holidays": [ { "date": "2026-12-25", "name": "Christmas Day" } ]
  }
  ```
- `HolidayListCalendar` (in Core) implements `IBusinessCalendar` from a weekend set, a holiday set and a coverage range; `JsonCalendarProvider` (in ReferenceData) builds it from the file.
- Market profiles refer to calendars by id, so a later rule-based or feed-backed provider replaces the data source without touching the core or the profiles.

**Coverage policy:**

1. **Hard error** (`CalendarCoverageException` -> HTTP 422 `calendar-coverage-exceeded`) for any business-day question about the trade date, settlement date or settlement-lag computation outside coverage. These determine accrued interest; guessing could be wrong by a day.
2. **Fallback with warning** for payment-date adjustment of future cash flows outside coverage: treat as weekends-only and add a response warning such as `"Payment dates after 2028-12-31 adjusted for weekends only; calendar US-GOVT-BOND not maintained beyond that date."` Price, yield and risk are unaffected under street convention because they use unadjusted dates. If a future yield convention discounts on adjusted payment dates, its pricer must treat out-of-coverage adjustment as a hard error instead.
3. **Early warning, not surprise:** `/health` reports `Degraded` when any calendar's coverage ends within 12 months of today (market time zone), and the API logs a warning at startup. Tests stay date-independent: they never fail just because the calendar has fallen out of date.
4. **File validation tests** (in `BondCalc.ReferenceData.Tests`): dates sorted and unique, all within declared coverage, none on a weekend unless the file explicitly allows it, `coverage.from <= coverage.to`.
5. **Initial coverage:** past years needed for historical settlement dates in tests (from 2020) through at least two years ahead.

## Consequences

- Annual maintenance task: extend each calendar before its coverage end; the health check gives at least 12 months' notice.
- To verify before the first release: which calendar actually governs UST settlement. Treasuries settle over Fedwire, and SIFMA's bond-market recommendations and Federal Reserve holidays differ on some days (for example Good Friday, which SIFMA typically marks as an early close or full close while the Fed is open). Check SIFMA's and the Federal Reserve's published schedules and record the choice in the calendar file's `source`.
- Early-close days are not modelled; they do not affect settlement-date arithmetic.
- Moving to rule-based generation or a feed later means a new `ICalendarProvider` implementation and a new ADR; the coverage concept stays (a feed has a horizon too).
