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

## 8.2 Request-ID uniqueness in the database
**User request:** enforce "a request ID used for a clock-in cannot be used for a clock-out, and the reverse" in the database with a dedicated `ShiftRequests` table; atomic with the shift change; consider existing data, conflicts, concurrency, tenant and employee isolation and the existing idempotency behaviour; review the original decision and update DECISIONS.md; no idempotency framework, distributed locks or retention.

**Before (Phase 4 decision):** request IDs were two `Shifts` columns with one unique index each. An index cannot compare two columns, so the cross-operation rule lived only in code; two racing requests (clock-out K and clock-in K) could both get 200 and store K on two shifts. Accepted in Phase 4 as a trade-off (a defective client, no damage to attendance data, a fix judged out of proportion). Since Phase 7's mandatory `expectedShiftId`, only the two-shift case remained.

**Plan (Claude), approved:** a `ShiftRequests` table with primary key `(TenantId, EmployeeId, RequestId)`, the operation, the shift, a composite foreign key to the shift's `(TenantId, EmployeeId, Id)` and a unique index on `(ShiftId, Operation)`; rows recorded by the `Shift` aggregate so they are saved in the same `SaveChanges`; the lookup and replay read the table; a lost race on the primary key maps to the existing `DuplicateRequestId` path; the migration fails, changing nothing, if a request ID is already stored for both operations. Rejected: a trigger (race-prone under read committed), an indexed view (no `UNION`), a per-employee lock (code again; out of scope).

**User decision on the columns:** keeping `ClockInRequestId`/`ClockOutRequestId` beside the table would duplicate data. Claude measured the effort of removing them (4 production files, 12 lines; 5 test files; no API or UI impact; about 25 more lines of migration SQL for a safe rollback) and compared both options (code complexity, integrity, migration, constraints, tests, maintainability). The user chose option B: remove the columns in the same migration, `ShiftRequests` as the single source of truth, and document the guarantee given up (the database can no longer require a shift's request rows) and the effect of future administrator corrections on rollback.

**Implemented:**
- Domain: `ShiftRequest` (`ITenantOwned`) and `ShiftOperation`; `Shift.Open`/`ClockOut` record the row in a private, write-only collection; the request ID columns are gone from `Shift`.
- Persistence: `ShiftRequestConfiguration` (key, check on `Operation` with binary collation, unique `(ShiftId, Operation)`); the alternate key `(TenantId, EmployeeId, Id)` on `Shifts` and the composite foreign key; a query filter on `ShiftRequest`; `CK_Shifts_StatusMatchesClockOut` no longer mentions request IDs.
- Repository and service: one lookup on `ShiftRequests` joined to the shift (the "clock-in match first" ordering is gone); `PK_ShiftRequests` → `DuplicateRequestId`; `UX_ShiftRequests_ShiftOperation` → `ConcurrencyConflict`; `Replay` compares the stored operation. API contract unchanged.
- Migration `AddShiftRequests`: alternate key and table, conflict check (`THROW 50001`), backfill, count check (`THROW 50002`), then the old indexes, check and columns are dropped and the check recreated. `Down` restores the columns from the table, guarded (`THROW 50003`) when a closed shift has no clock-out request, as an 8.3 correction will leave it. Custom SQL runs through `EXEC(...)`.
- Load test: `integrity.sql` reads the duplicate checks from `ShiftRequests` (names unchanged, so the runner is unchanged).
- Docs: DECISIONS sections 5 (idempotency, schema rules, revision, guarantee given up, migration, deployment order, rollback), 6 (new edge case), 8 and 9; CLAUDE.md; phase-0 revisions table; delivery checklist.

**Tests:**
- `CrossOperationRequestIdTests` (new): a repository decorator makes the first lookup of one request ID miss, which reproduces the race deterministically; clock-in K after clock-out K, and clock-out K after clock-in K → 422 `request_id_reused`, no second shift, the shift unchanged, the stored row unchanged.
- `ShiftConstraintTests`: the old per-column tests replaced by `PK_ShiftRequests` for all four combinations of operations (two shifts) and for the same shift; another employee and another tenant may reuse an ID; raw rows: a request for another employee's shift (foreign key), a second clock-in for a shift (unique index), a lower-case operation (check).
- `ShiftRequestsMigrationTests` (new, a separate database each): Up moves every ID with its operation and shift and changes no shift value, and the columns are gone; Up with a conflicting ID stops (50001) and leaves the schema and data as they were; Down restores the columns; Down stops (50003) when a closed shift has no clock-out request.
- Existing tests: the replay, concurrency and isolation tests read request IDs from `ShiftRequests`; no behaviour expectation changed except the one below.

**Results:** `dotnet build` 0 warnings; the full .NET suite 242: 240 passed, 2 skipped (live provider tests, opt-in), 0 failed; `dotnet ef migrations has-pending-model-changes`: none. The idempotent migration script was run twice on a throwaway SQL Server holding old-style data (IDs moved, columns gone, second run a no-op). On the development database (not migrated yet; it migrates on the next start in Development) a read-only check found 0 conflicting request IDs in 8 shifts. Frontend and API contract unchanged, so Vitest was not re-run.

**Mutation checks** (each change made alone, the focused tests run, the file restored): caught — the primary key not mapped to `DuplicateRequestId` (3 failures), replay ignoring the stored operation (3), clock-out not recording its request (11), the migration's conflict check disabled (1), the backfill skipping clock-out IDs (3), the rollback guard removed (1). Survived — the migration's count check removed: it only fires if the backfill itself is wrong, which no test can produce without changing the migration; kept as a defensive check.

## Corrections during 8.2
| What went wrong | Caught by | Fix |
|---|---|---|
| EF scaffolded the migration with the columns dropped first, before any data could be copied | Review of the scaffolded migration | Rewritten in a safe order: create, check, copy, verify, then drop |
| The idempotent script is one batch: the two `DECLARE @message` would collide, and statements naming the dropped columns would not compile when the script is run again | Reading the generated script | Every custom SQL step runs through `EXEC(N'...')`; verified by running the script twice on a throwaway SQL Server, with old-style data |
| A detached shift still holds its write-only request list; removing it in another tenant's context failed in EF's `Restrict` handling before the tenant check | `TenantIsolationTests` (2 cases) | `DeleteBehavior.ClientNoAction`: EF leaves request rows alone, the tenant check rejects the delete as before, the database keeps `NO ACTION` |
| The alternate key makes `TenantId` part of a key, so EF itself refuses to change it, before the tenant interceptor | `TenantIsolationTests.Changing_the_tenant_of_a_shift_is_rejected` | The guarantee is stronger, so the test now asserts EF's refusal and that the row is unchanged |
| Test scaffolding: a scenario-B test added both rows in one context (EF refused before SQL); a `CONCAT` over the binary-collated `Status` hit a collation conflict; the first script check ran `sqlcmd` without `-I` (`QUOTED_IDENTIFIER` off) | First test runs | The scenario-B test saves the clock-in first and clocks out in a second context; `COLLATE DATABASE_DEFAULT`; `sqlcmd -I` |

