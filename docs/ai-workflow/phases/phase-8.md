# Phase 8: refactoring after the delivery review

After Phase 7 the user reviewed the system again and opened Phase 8 with a list of items, worked through one at a time, each with its own plan, approval, tests and commit.

## Scope set by the user
1. 8.1 Attendance report date-range filtering (a reported issue with records on the 31st of a month).
2. 8.2 Cross-operation request-ID uniqueness enforced by the database (`ShiftRequests` table).
3. 8.3 A minimal administrator shift correction with authorization, validation and audit history.
4. 8.4 A production Dockerfile, an image, and a verified containerized run.
5. 8.5 UI styling aligned with Rivhit's website.
6. 8.6 Horizontal scaling limitations and production requirements (documentation).
7. 8.7 Future enhancements: break management, password reset, tenant onboarding (documentation only).
8. 8.8 Final regression tests, end-to-end verification and documentation.
9. 8.9 A short presentation; 8.10 a short demo video if time permits; then a submission email.

Out of scope (documented, not implemented): Redis, distributed rate limiting, shared Data Protection keys, a circuit breaker, break management, password reset, tenant onboarding, zero-downtime migrations, automated request-ID retention.

Working rules from the user: one item at a time; inspect before proposing; present plan, alternatives, risks and affected files; wait for approval; minimal, focused changes; small meaningful commits; regression tests for every functional correction; never silently discard attendance data in migrations; update DECISIONS.md when a decision changes; no next item before the current one is approved.

## 8.1 Date-range edge-case validation
**User request:** a potential bug was reported: records dated on the 31st of a month seemed to be missing from the attendance report. Investigate that case and the whole date-range mechanism (28/29/30/31-day months, leap years, first and last days, inclusive and exclusive bounds, single days, multi-month and multi-year ranges, time zones, DST, frontend selection and serialization, backend validation, database filtering); find the real cause before proposing anything; no file changes before approval.

**Investigation (Claude).** Every layer was read, then checked with temporary probes in a throwaway copy of the repository (the working tree was not touched; the probes were deleted):

| Layer | Behaviour |
|---|---|
| Frontend | `<input type="date">` yields `YYYY-MM-DD`; the default range (1st of the month to today) is computed in the company's zone with `Intl`; the value is sent unchanged |
| API and validation | `DateOnly`, both ends inclusive, `to ≥ from`, at most 366 days, 0001-01-02 … 9999-12-30 |
| Conversion | `LocalTime.DateRangeUtc`: UTC range from the start of `from` to the start of the day after `to` (exclusive), so the last day is fully included |
| Database | `ClockInUtc >= fromUtc AND ClockInUtc < toUtc` on `datetime2(7)` (no rounding) |

| Probe | Coverage | Result |
|---|---|---|
| End to end (API and SQL Server, both endpoints) | 6 zones (Zurich, New York, UTC+14, UTC−11, a 30-minute DST zone, UTC+5:45), every month of 2024 and 2025, shifts at the first and last minute of month ends, ~1,800 range checks | No mismatch |
| Frontend default range | 5 browser zones × 5 company zones, at 23:59 and 00:00 of every month end | No mismatch |
| `LocalTime`, all 144 Windows zones, every day 2015–2035 | Each day's range starts and ends where the local date changes | Zurich and New York exact; see the Windows limitation below |

**Finding:** the reported issue could not be reproduced. The likely explanations are by design: a shift belongs to the local date it started on, so an overnight shift that ends on the 31st is listed under the 30th; and the default range ends today, so on the 30th it does not reach the 31st. Two side observations:
- **Windows time-zone data:** in zones whose DST change is at midnight (Chile, Paraguay, Brazil, Lebanon, Egypt, Jordan) Windows stores the change as 23:59:59.999, so the computed boundary is 1 ms off (54 day boundaries across these zones in 2015–2035); four zones with a one-off offset change on 1 January (Volgograd, São Tomé, Turks and Caicos, Morocco) are 1 hour off on that date. Not Zurich or New York; Linux (IANA tzdata) does not encode midnight changes this way.
- The pre-filled range is computed when the page opens; a Report page left open past midnight keeps the old end date until it is changed (visible in the inputs).

**Proposal (Claude):** no production change; regression tests and documentation. Not proposed: filtering by overlap instead of start date (an overnight shift would appear on two days and could be counted twice), a workaround for the Windows data (complexity for milliseconds in zones no tenant uses).

**User decision:** approved with a reduced scope, renamed to *Date-Range Edge Case Validation*: a proactive validation and better regression coverage, not a bug fix. No production code changes. A small set of focused regression tests (the 31st; months ending on the 28th, 29th and 30th; leap years; ranges crossing month and year boundaries; overnight shifts assigned to the local clock-in date). Document the Windows time-zone limitation briefly, without a workaround. No exhaustive permanent test loops, no additional mutation testing, no unrelated improvements.

**Implemented:**
- `AttendanceReportTests.A_shift_is_listed_by_its_local_clock_in_date_at_month_and_year_edges`: 11 rows (Zurich and New York), one shift each; a range that must list it and one that must not, checked on both "my shifts" and the company report. Rows: the 31st at 23:59 and 00:00; months ending on the 30th, the 28th (2026) and the 29th (2028, leap year, at 23:59 and 00:00); ranges across a month end and a year end (both directions); overnight shifts starting on 31 January and on 31 December, listed only under their start date.
- DECISIONS.md section 5: the overnight example; section 8: the Windows time-zone limitation.

**Results:** `dotnet build` 0 warnings; the report tests 28 passed (17 existing, 11 new); the full .NET suite 230: 228 passed, 2 skipped (live provider tests, opt-in), 0 failed. Frontend unchanged, so Vitest was not re-run. No production code changed.
