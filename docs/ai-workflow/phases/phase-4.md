# Phase 4: attendance

Goal: employees clock in and out with time from the external providers, see their own shifts, and company admins get a report in the company's time zone. Rules from DECISIONS.md section 5 (agreed before Phase 0) are implemented without changes.

## Approved plan (summary)
1. Endpoints: `GET /api/attendance/current`, `POST /api/attendance/clock-in` `{requestId, closeOpenShiftId?}`, `POST /api/attendance/clock-out` `{requestId}`, `GET /api/attendance/shifts?from&to`, `GET /api/reports/attendance?from&to&employeeId?` (CompanyAdmin).
2. Operation order: request ID lookup, checks that need no time, time provider, one `SaveChanges`; database rejections translated to outcomes and resolved by re-reading.
3. `AttendanceService` and `AttendanceQueries` (Application), `IShiftRepository` / `ShiftRepository`, `ErrorType.Unprocessable` (422), error `Data` for the confirmation details. No migration.
4. Integration tests on real SQL Server with a controllable fake time provider; unit tests for local-time conversion; break-the-code checks; end-to-end run with the real providers.
5. Five recommendations, all approved: admins can clock in too; a shift belongs to the local date it started on; report range at most 366 days, no paging; clock skew is 503 `time_inconsistent`; a replay returns the shift as it is now, always 200.

## User feedback at approval
1. **Idempotency and tenant isolation:** request ID lookups scoped to both tenant and employee; concurrent requests with the same request ID return the same shift without duplicates; database constraints remain the final enforcement.
2. **Atomicity:** if creating the new shift fails, the previous shift stays `Open`; verify that the UPDATE and INSERT order does not conflict with the filtered unique index; add an integration test that deliberately fails the insert.
3. **DST test dates corrected** (see corrections): Zurich 2026-03-28 22:00 to 03-29 06:00 = 7 h; 2026-10-24 22:00 to 10-25 06:00 = 9 h; New York accordingly.
4. **Report totals:** only Closed shifts count towards worked time; Open and Incomplete shifts appear but do not count.
5. **Frontend requirement for Phase 5:** one request ID per logical operation, no duplicate submission while pending, pending IDs in `sessionStorage` scoped to tenant, user and operation, the same ID on retry, pending confirmation details preserved. Document now, implement in Phase 5.

## How the feedback was implemented
1. `ShiftRepository.FindByRequestIdAsync(employeeId, requestId)` queries through the tenant query filter and filters by employee; the unique indexes are on `(TenantId, EmployeeId, RequestId)`. Before every refusal the request ID is looked up again, so a concurrent request with the same ID never gets a 409. Unique-index violations, the row version and the check constraint are translated to `SaveOutcome` values and resolved by re-reading. Tests: the same request ID from a colleague and from another company's employee creates three separate shifts; 10 parallel clock-ins and 10 parallel clock-outs with one request ID all return the same shift, with one row stored.
2. One `SaveChanges` for the UPDATE and the INSERT (one transaction). EF Core sorts commands for one table as delete, update, insert, so the UPDATE that releases the open-shift index runs first. Test: a command interceptor lets `INSERT INTO [Shifts]` run in the database and then throws; the old shift is still `Open` with the same row version, no second row exists, and the captured SQL shows `UPDATE [Shifts]` before `INSERT INTO [Shifts]`.
3. `AttendanceReportTests` theory with the four corrected nights (New York: 2026-03-07 22:00 to 03-08 06:00 = 7 h; 2026-10-31 22:00 to 11-01 06:00 = 9 h), checking duration, local times with their offsets, the start-date rule and the report total.
4. `AttendanceQueries.GetReportAsync` sums only Closed shifts and counts shifts by status. Test: an employee with one Closed (8 h), one Incomplete and one Open shift has worked time 8 h; the Incomplete shift has no duration.
5. DECISIONS.md section 5, "Client requirements".

## Review of the results
- **Approved:** the new 409 `shift_changed` (a lost race finds no open shift to confirm) and `204 No Content` from `GET /api/attendance/current` when no shift is open.
- **Question from the user before the commit:** the remaining cross-operation request-ID limitation: a concrete concurrent scenario, which constraints protect and which do not, whether it affects data integrity or only the idempotency contract, and whether to fix it now.
- **Analysis (Claude):** two scenarios. (A) Shift S1 is open; clock-out K closes it and commits between clock-in K's request-ID lookup and its open-shift read; clock-in K then opens S2 with the same K. (B) No shift is open; clock-in K commits between clock-out K's lookup and its open-shift read; clock-out K closes that shift, which now carries K in both columns. The two unique indexes are each unique within one column and cannot compare across columns or rows; a check constraint would only cover (B). The row version already catches the variants where both requests change the same shift. Every stored shift stays valid under all constraints; only the cross-operation idempotency contract is affected (no 422, and in (A) a later replay of the clock-out answers 422 instead of 200).
- **User decision:** document, do not change the implementation and add no migration. Documented in DECISIONS.md section 8 as an accepted trade-off with the risk assessment: the Phase 5 client uses `crypto.randomUUID()` (UUID v4, 122 random bits) per logical operation; the race needs the same tenant, the same employee, different operations and millisecond timing; only a defective or non-compliant client can trigger it, and it cannot bypass tenant isolation, reach other employees' shifts, falsify external timestamps or create a second open shift. The full fix, a request-ID table with a unique key on `(TenantId, EmployeeId, RequestId)` registered atomically with the attendance change, is listed as a production improvement in DECISIONS.md section 9.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The plan named the DST test nights as "2026-03-29, 22:00 to 06:00" and "2026-10-25": a shift starting at 22:00 on the transition day does not cross the transition | The user, at plan approval | Shifts start the evening before the transition (03-28, 10-24; New York 03-07, 10-31) |
| Report test expected 5 shifts; the scenario creates 4 | First test run | Expectation corrected (3 for the employee, 1 for the colleague) |
| Range test used 2026-01-01 to 2027-01-01 as "367 days"; it is 366, the allowed maximum | First test run | 2026-01-01 to 2027-01-02 |
| Break-the-code run "database rejections not handled" did not compile: `when (false)` is a constant filter, a warning treated as an error | Build in the mutation run | Non-constant condition |
| After restoring a mutated file from a backup, the atomicity test failed on the restored code. `Copy-Item` keeps the backup's old timestamp, so MSBuild did not recompile and the previous mutation stayed in the binary | Investigating the unexpected failure | Touch restored files; the mutation runs were repeated cleanly |

## Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors |
| `dotnet test` | 171 passed, 0 failed (74 unit, 97 integration); the 2 live provider tests skipped by default. The attendance and report tests passed in 3 more consecutive runs |
| Clock in/out | Provider time and source stored; local time in the tenant zone (Kathmandu +05:45 checked); the provider is asked with the tenant's zone; admins can clock in; no session → 401; no CSRF token → 400, nothing written |
| Confirmation | Open shift → 409 with ID and local clock-in time, provider not asked, nothing changed; matching ID → old `Incomplete` (no clock-out), new `Open`; wrong ID → 409 |
| Atomicity | Failed INSERT after the UPDATE ran → old shift `Open`, same row version, one row; UPDATE sent before INSERT |
| Idempotency | Replays return the current shift without calling the provider, also with providers down; other-operation ID → 422; IDs scoped per tenant and employee |
| Providers down / skew | 503, nothing written, same ID succeeds on retry; clock-out earlier than clock-in → 503 `time_inconsistent`, shift stays open, retry succeeds |
| Races | 10 parallel clock-ins, different IDs → one 200, nine `confirmation_required`, one open shift; same ID → all 200, one row; parallel clock-outs → one wins; two confirmed clock-ins → one wins, the other gets `confirmation_required` for the new shift |
| DST and dates | Zurich 7 h and 9 h, New York 7 h and 9 h, offsets correct; shifts belong to their start date; local midnight boundary on the DST day; a midnight inside a DST gap (America/Santiago) |
| Report | Only Closed shifts in worked time; other companies' shifts absent; `employeeId` filter; another company's employee → 404; employee → 403; invalid or too long range → 400; a 366-day leap year accepted |
| Break-the-code checks | No request ID lookup → replay and 422 tests fail. Database rejections not handled → all 5 race tests fail. Old shift saved in a separate `SaveChanges` → atomicity test fails. Lookup not scoped to the employee → scoping test fails. Code restored and the full suite passed again |
| End to end, real providers, HTTPS, docker-compose database | Zurich and New York employees: clock-in 200 (`ipgeolocation.io`), replay 200 same shift, second clock-in 409 `confirmation_required`, confirmed 200, clock-out 200, clock-out replay 200, clock-in ID on clock-out 422, clock-out without shift 409, current 204, my shifts list `Incomplete` and `Closed`, employee report 403. Each admin's report shows only their company, in its zone (`Europe/Zurich`, `America/New_York`), worked time from the Closed shift only. Database rows: UTC with milliseconds and the source per timestamp. With an invalid ipgeolocation.io key: 401 logged without the key, clock-in and clock-out from `timezonedb.com`, local time `2026-12-02T04:29:16-05:00` for New York |
