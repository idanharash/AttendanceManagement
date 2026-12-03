# Phase 8: refactoring after the delivery review

After Phase 7 the user reviewed the system again and opened Phase 8 with a list of items, worked through one at a time, each with its own plan, approval, tests and commit.

## Scope set by the user
1. 8.1 Attendance report date-range filtering (a reported issue with records on the 31st of a month).
2. 8.2 Cross-operation request-ID uniqueness enforced by the database (`ShiftRequests` table).
3. 8.3 A minimal administrator shift correction with authorization, validation and audit history.
4. 8.4 A production Dockerfile, an image, and a verified containerized run.
5. 8.5 UI styling aligned with Rivhit's website; added with it: administrator corrections may not overlap another shift.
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

**User decision:** approved, with the three commits; no further mutation testing; apply and verify the migration on the existing development database, preserving its data, then check the main scenarios.

**Development database:** a copy-only backup was taken first (`Attendance-before-8.2.bak` in the container's data folder). The API applied `AddShiftRequests` on startup. Compared with a snapshot taken before: the same 8 shifts with identical values; the 15 request IDs (8 clock-in, 7 clock-out) in `ShiftRequests` with their operation, shift, tenant and employee; the columns gone. Then, through the API with the Zurich demo accounts: clock-in 200, its replay 200 (same shift), the clock-in ID reused for a clock-out 422 `request_id_reused`, clock-out 200, its replay 200, the clock-out ID reused for a clock-in 422; replays of a clock-in and a clock-out ID stored before the migration 200 with the old shift, and the old clock-in ID as a clock-out 422; "my shifts" and the company report 200 with the old and new shifts; the report 403 for an employee. Afterwards 9 shifts and 17 request rows (one shift, two requests added).

## 8.3 Administrator shift correction
**User request:** a minimal correction feature for company admins: distinguish external from corrected timestamps, preserve the original values, an audit history (admin, time, reason); authorization, tenant isolation, validation, concurrency and incomplete shifts; present the data model and workflow before implementing.

**Plan (Claude):** `Shifts` keeps the effective values and a corrected timestamp gets the source `admin-correction`; an append-only `ShiftCorrections` table holds every correction with the values before it (so the first one keeps the external readings), recorded by `Shift.Correct` in the same `SaveChanges`; only `Closed` and `Incomplete` shifts; both times entered as local wall times, refused when skipped or repeated by DST; `POST /api/shifts/{id}/correction` and `GET /api/shifts/{id}/corrections`; a dialog on the Report page. Proposed then: the external time provider for the audit time and the future-date check, and `expectedClockInUtc`/`expectedClockOutUtc` for concurrency. Rejected: separate "corrected" columns on `Shifts` (every report would have to choose a value).

**User decisions:** design approved, admins may correct their own shifts (audited). Two points revised before implementation: (1) corrections are manual adjustments, not clock operations, so they must not become unavailable when the providers are down: use the server clock (the injected `TimeProvider`) for the audit timestamp and the future-date check, and keep employee clock-in and clock-out strictly on the external providers; (2) use the existing `rowversion` as `expectedRowVersion` instead of expected values; no request IDs for corrections.

**Implemented:**
- Domain: `ShiftCorrection` (append-only, `ITenantOwned`); `Shift.Correct` (rules: not `Open`, reason up to 500 characters, UTC, clock-out not before clock-in, not after the correction time, not a no-op); `Shift.CorrectionSource`.
- Persistence: `ShiftCorrectionConfiguration` (composite foreign keys to the shift and to the admin, checks on the previous status and the times); query filter; repository: shift by ID, row version of a loaded or saved shift, correction history with the admin's name, row version in the report query. Migration `AddShiftCorrections`; its rollback stops (`THROW 50004`) while corrections exist.
- Application and API: `ShiftCorrectionService` (injected `TimeProvider`; `AttendanceService` does not receive it), `LocalTime.ToUtcIfUnambiguous`, `ReportShift.RowVersion` (the employee endpoints do not expose it), `ShiftsController` (CompanyAdmin).
- Web: `CorrectShiftDialog` (two `datetime-local` inputs in the company zone, reason, errors, history), a Correct button for closed and incomplete shifts in the Report page.
- Docs: DECISIONS sections 4 (the server-clock exception), 5c (new), 6, 7, 8 and 9; CLAUDE.md; README (API table, demo text); delivery checklist.

**Tests:**
- Unit: `Shift.Correct` (incomplete and closed shifts, sources only for changed times; 8 invalid cases change nothing); `LocalTime.ToUtcIfUnambiguous` (Zurich and New York, DST gaps and repeated hours).
- `ShiftCorrectionTests` (API, a fixed server clock): an incomplete shift corrected with both providers down (no provider call), the audit row with admin, server time, reason and original values, the report total; a second correction with the returned row version and the history newest first; a stale row version and a repeated request (409, one audit row); a change between the read and the save, made by a repository decorator (409 from the `rowversion` check, nothing written); 12 invalid requests (400 with the field); no-op; open shift (409); an admin's own shift; employee 403 and another company 404 for both endpoints; no `rowVersion` in the employee endpoints; an unchanged clock-in sent back with its seconds (and in the repeated DST hour) keeps its instant and source.
- `ShiftConstraintTests`: correction rows for another employee's shift, an admin of another tenant, a previous status `Open`, clock-out before clock-in. `TenantIsolationTests`: another tenant can neither see nor write a correction. Migration: the `AddShiftCorrections` rollback stops while corrections exist.
- Vitest: the dialog sends the company wall times, the reason and the row version; an edited time as entered; 409 and 400 shown, the dialog stays open; the history; the Correct button only for closed and incomplete shifts.

**Results:** `dotnet build` 0 warnings; `dotnet ef migrations has-pending-model-changes`: none; the full .NET suite 291: 289 passed, 2 skipped (live provider tests, opt-in), 0 failed; Vitest 50 passed; type check clean.

**End-to-end on the development database** (backup `Attendance-before-8.3.bak` first; the API applied `AddShiftCorrections` on startup). The built-in browser does not trust the .NET development certificate, so the flow ran through the API with the Zurich demo accounts: the employee's attempt 403; the admin corrected the `Incomplete` shift of 2 December (200, `Closed`, both times `admin-correction`); the same request again 409 `shift_changed`; a future clock-out 400; the history with the admin's name and the original `ipgeolocation.io` reading; the report went from 4 closed and 1 incomplete to 5 closed and 0 incomplete; no `rowVersion` in the employee's "my shifts". That run found the rounding defect below: the first correction's clock-in was sent as 12:45 and stored as a correction of 12:45:10.998 (the original stays in its audit row; development data). After the fix, a clock-out-only correction of another shift kept its clock-in (12:45:21.39, `ipgeolocation.io`) and marked only the clock-out. Afterwards: 9 shifts, 2 corrections.

## 8.4 Docker image and a Docker-only reviewer demo
**User request:** a production Dockerfile, an image and a verified containerized run: non-root, HTTPS, authentication, migrations, demo data and persistence working; no secrets in the image; no Docker build in CI, no reverse proxy, no extensive image scanning, no mutation testing.

**Investigation and first plan (Claude):** the API serves the built UI from `wwwroot`, so one image is enough. Migrations are applied at startup only in Development (DECISIONS 6a), Kestrel needs a certificate for the `Secure` cookies, and every clock action needs both provider keys. The first plan reused the development flow: a host certificate exported with `dotnet dev-certs`, keys in `.env`, and a `DemoSeed:Enabled` opt-in.

**User revision (before implementation):** the reviewer should need only Docker and Docker Compose: no .NET SDK, Node.js, SQL Server, EF Core CLI, provider keys or manual configuration, as close as possible to one command, with a clearly isolated, opt-in demo mode that keeps the external-provider requirement for normal operation.

**Approved decisions:** an isolated `Demo` ASP.NET environment; `DemoClockTimeProvider`; a dedicated compose stack; the certificate generated automatically; migrations and demo data applied automatically; fixed demo-only credentials; persistent volumes; the non-root `chiseled-extra` runtime. Added by the user: bind the API to localhost only; show "Demo Mode — Simulated Time Provider" in the UI; Production must not be able to use the demo clock or demo seeding; the Docker quick start at the very top of the README with the certificate warning explained; the development workflow unchanged.

**Implemented:**
- `TimeProviders:Mode` (`External` by default, or `Demo`), validated at startup: `Demo` only in the `Demo` environment (`AppEnvironments.Demo`). `DemoClockTimeProvider` (Infrastructure, server clock, source `demo-clock`) replaces the fallback provider in that mode.
- `SeedDemoDataAsync`: the Development tenants and accounts, seeded at startup only in the `Demo` environment; `appsettings.Demo.json` holds the demo password and the mode.
- `/api/auth/me` returns `simulatedTime`; the UI shows a yellow status banner when it is true.
- `Dockerfile` (web, build, `init` and `runtime` targets), `docker/init.sh` (certificate on first run, volume ownership, migration bundle), `.dockerignore`, `docker-compose.demo.yml` (SQL Server without a published port, `init`, the API on `127.0.0.1:8443`, three named volumes, `ASPNETCORE_HTTP_PORTS` cleared so only HTTPS listens).
- Docs: README (Docker quick start first; the development setup renamed), DECISIONS 4, 6, 6a, 6b (new) and 9, CLAUDE.md, delivery checklist.

**Tests:**
- Unit: the options validator accepts `Demo` only in the `Demo` environment and refuses an unknown mode.
- `DemoModeTests` (real API, Testcontainers SQL Server): `Mode=Demo` stops startup in Production, Development and Testing; the `Demo` environment seeds the accounts, reports simulated time, and clocks in and out with source `demo-clock` without any provider key; another environment reports `simulatedTime: false`.
- Vitest: the banner is shown only when the API reports simulated time.

**Results:** `dotnet build` 0 warnings; the full .NET suite 299: 297 passed, 2 skipped (live provider tests, opt-in), 0 failed; Vitest 52 passed.

**End-to-end from a clean Docker state** (no SDK, ASP.NET or Node images cached): `docker compose -f docker-compose.demo.yml build --no-cache` 322 s; `up -d` healthy after 52 s. `init` generated the certificate and applied the four migrations; the API seeded 2 tenants and 4 users in the `Demo` environment; `/health/ready` healthy; the API process runs as UID 1654; only `127.0.0.1:8443` is published, SQL Server publishes nothing. Through `https://localhost:8443` with the Zurich demo accounts: the UI served; both logins 204; `simulatedTime: true`; clock-in 200 with `demo-clock`, the replay 200, clock-out 200; the employee's report 403; the admin's correction 200 and its history. After `down` and `up` (volumes kept): `init` applied no migration, the earlier session cookies still worked (persisted Data Protection keys), the corrected shift and its audit row were still there. The image contains no `.env`, certificate or user-secrets file; the development database was untouched (9 shifts, 2 corrections). The built-in browser does not accept the self-signed certificate, so the UI and its banner are checked by the user.

## 8.5 No overlapping corrections, and UI styling
**User request:** UI styling inspired by Rivhit's website (rivhit.co.il) without its logo or branding, plus one functional correction: an administrator correction must not create overlapping shifts for the same employee (the corrected shift excluded, closed and open shifts handled, touching boundaries allowed), with focused regression tests and no new locking or architecture. Separate commits.

**Plan (Claude), approved as proposed:**
- Overlap: one repository query (`HasOverlappingShiftAsync`) after the input validation; a closed shift covers clock-in to clock-out, an open one its clock-in onwards, an incomplete one only the instant of its clock-in (its end is unknown; approved by the user); 409 `shift_overlap`. The race with a concurrent clock-in or correction is documented, not locked.
- Style: taken from rivhit.co.il (deep navy `#1a1537`, orange `#ff6600`, a yellow strip, white cards, pill buttons). Navy text on orange buttons (white on that orange is 2.9:1, below WCAG AA). The system font kept instead of Rubik (no Google Fonts request, no new dependency; approved).

**Implemented:**
- `IShiftRepository.HasOverlappingShiftAsync` and its EF query (tenant query filter, served by `IX_Shifts_Employee_ClockIn`); `ShiftCorrectionService.ShiftOverlap`; the two test decorators forward the new method. DECISIONS 5c, 6, 8; README API table.
- `styles.css` rewritten with the new palette (navy top bar with tabs, orange active tab and primary buttons, yellow demo strip, login card with a navy title band, cards with a soft shadow, table header row, dialog with an orange top rule); `App.tsx`: the header and tabs wrapped in a full-width `topbar` (no text, role or behaviour change). DECISIONS 5a.

**Tests:**
- `ShiftCorrectionTests`: next to a closed shift (starts inside, ends inside, contains, inside, the same times: 409 and no audit row; touching before, touching after, over its own previous times: 200); an open shift (clock-out after its clock-in 409, at it 200); an incomplete shift (covering its clock-in 409, ending at it 200); the admin's own shift and another company's shift at the same times do not count.
- The existing correction tests built an incomplete shift whose next shift opened one second later, so correcting it to 17:00 now overlapped that open shift (7 failures, the rule working as intended). The fixture now opens the next shift a day later.

**Results:** `dotnet build` 0 warnings; the full .NET suite 312: 310 passed, 2 skipped (live provider tests, opt-in), 0 failed; Vitest 52 passed (no UI test change needed); web build clean.

**UI check:** the Vite dev server with a temporary proxy to the running Docker demo API (the built-in browser accepts `http://localhost:5173`, not the self-signed HTTPS certificate); the config file was deleted afterwards. Screenshots at 1280x800: login, Clock (before and after clocking in, with the demo strip), the report, the correction dialog; and the report at 375 px (tabs scroll sideways, filters stack). The demo API still ran the 8.4 image, so the overlap rule was checked by the tests, not in that run.

## 8.6 Production and horizontal scaling limitations (documentation only)
**User request:** concise, practical documentation of the horizontal scaling limitations and production requirements, based on the existing implementation; no features or architectural changes.

**Investigation (Claude):** what lives outside SQL Server: the Data Protection key ring (no `AddDataProtection` configuration, so the default per-machine store; a volume in the Docker demo), the login rate limiter (in memory), the provider status behind `/health/ready` (a singleton), and no forwarded-headers setup. Everything that decides correctness (open shift, request IDs, row versions, tenant isolation, lockout, security stamps) is in the database.

**Written:** DECISIONS 9a (new): what already works across instances, a table per component (today, with several instances, needed), and what is not measured; section 9's instance bullet points to it. README and the delivery checklist name section 9a.

**User correction:** cookie authentication does not work reliably across instances without shared Data Protection keys; the first draft listed sessions under "already works across instances". Sections 3, 9 and 9a now say so consistently.

No code, test or configuration change.

## 8.7 Future business enhancements (documentation only)
**User request:** break management, password reset and tenant onboarding as future enhancements, documentation only.

**Investigation (Claude):** breaks today are two shifts (clock out, clock in); Identity's token providers are not registered (`AddIdentityCore` only), which a password reset needs; tenants exist only through the seed, and the query filters fail closed without a tenant, so an operator needs an explicit path.

**Written:** DECISIONS 10 (new): break management (a `ShiftBreaks` model reusing provider times, `ShiftRequests` and a filtered unique index; business rules needed first), password reset (in three steps, token and email requirements), tenant onboarding (a platform operator path outside the tenant filters, company creation with a validated time zone, the first admin invited by email). Section 9's onboarding bullet, README and the delivery checklist point to it.

No code, test or configuration change.

## 8.8 Final verification
**User request:** final verification only: the full backend and frontend suites, a warning-free build, the Docker demo rebuilt and checked from a clean Docker state (login, clock-in and clock-out, incomplete shifts, idempotency, reports, corrections), the UI and the demo indication, CI and its badge, and documentation that reflects the finished state. No features, architecture changes, extra tests, mutation testing or code review; a blocking issue is reported before any change.

**Results:**
- `dotnet build -c Release`: 0 warnings, 0 errors. The full .NET suite: 312 tests, 310 passed, 2 skipped (the opt-in live provider tests), 0 failed.
- Web: `npm ci`, Vitest 52 passed, type check and build clean. `npm ci` warns that `@testing-library/jest-dom` 6.10 declares Node 22 or later while CI and the Docker build use Node 20 (a warning only; tests and builds pass; not changed).
- Docker, from a clean state (demo containers, volumes, images and build cache removed; no SDK, ASP.NET or Node base image cached): build 308 s, `up --wait` 94 s. `init` created the certificate and applied the four migrations; the API runs in the `Demo` environment as UID 1654, published on `127.0.0.1:8443` only, SQL Server publishes no port; `/health/ready` healthy; no "Overriding HTTP_PORTS" warning.
- 23 API checks against `https://localhost:8443`, all passed: the UI served; employee and admin login, a wrong password 401; `simulatedTime` for the banner; clock-in with `demo-clock`, its replay, clock-out and its replay, a clock-in request ID replayed rather than reused; an incomplete shift (409 `confirmation_required`, the confirmed clock-in, the previous shift `Incomplete`); my shifts; the employee's report 403; the admin's report totals; a correction over another shift 409 `shift_overlap`; the correction of the incomplete shift 200 (`admin-correction`, 2 h); the same row version again 409 `shift_changed`; the history with the original values; an employee's correction 403; the report totals after the correction.
- After `down` and `up` (volumes kept): no migration applied, the data still there, the served stylesheet is the Phase 8.5 one.
- UI (Vite dev server with a temporary proxy to the demo API, removed afterwards): the employee's Clock screen with the yellow demo strip, clock-in and clock-out, and My shifts with the corrected shift (`admin-correction`) next to `demo-clock` shifts.
- CI: GitHub Actions green for the latest pushed commit (`450ff64`); the README badge shows passing. The Phase 8.5 to 8.8 commits are checked by CI after the user pushes them.
- Documentation: README status (complete, Phases 0 to 8), delivery checklist (test counts, final checks, CI), the AI workflow index.

## Corrections during 8.2 to 8.8
| What went wrong | Caught by | Fix |
|---|---|---|
| EF scaffolded the migration with the columns dropped first, before any data could be copied | Review of the scaffolded migration | Rewritten in a safe order: create, check, copy, verify, then drop |
| The idempotent script is one batch: the two `DECLARE @message` would collide, and statements naming the dropped columns would not compile when the script is run again | Reading the generated script | Every custom SQL step runs through `EXEC(N'...')`; verified by running the script twice on a throwaway SQL Server, with old-style data |
| A detached shift still holds its write-only request list; removing it in another tenant's context failed in EF's `Restrict` handling before the tenant check | `TenantIsolationTests` (2 cases) | `DeleteBehavior.ClientNoAction`: EF leaves request rows alone, the tenant check rejects the delete as before, the database keeps `NO ACTION` |
| The alternate key makes `TenantId` part of a key, so EF itself refuses to change it, before the tenant interceptor | `TenantIsolationTests.Changing_the_tenant_of_a_shift_is_rejected` | The guarantee is stronger, so the test now asserts EF's refusal and that the row is unchanged |
| Test scaffolding: a scenario-B test added both rows in one context (EF refused before SQL); a `CONCAT` over the binary-collated `Status` hit a collation conflict; the first script check ran `sqlcmd` without `-I` (`QUOTED_IDENTIFIER` off) | First test runs | The scenario-B test saves the clock-in first and clocks out in a second context; `COLLATE DATABASE_DEFAULT`; `sqlcmd -I` |
| 8.3: the history query sorted after projecting into a record, which EF cannot translate (500) | `ShiftCorrectionTests` | Sort before the join and projection |
| 8.3: two corrections with the same server time came back in a random order (SQL Server does not sort GUIDs by creation) | Full test run (passed alone, failed in the full run) | The misleading `Id` tie-break was removed; the test clock advances between corrections |
| 8.3: a time the admin did not edit came back rounded to the minute (`datetime-local`), so an unchanged external clock-in (12:45:10.998) was stored as an `admin-correction` at 12:45:00 | End-to-end check on the development database | The dialog sends an unchanged time with its seconds; the server keeps the stored instant when the local time equals the shift's current one (also in a repeated DST hour); regression tests in both |
| 8.4: the first plan still needed the .NET SDK (host certificate) and provider keys on the reviewer's machine | The user's review of the plan | Revised to Docker only: certificate made in the `init` container, simulated time in the isolated `Demo` environment |
| 8.4: the Development case of the demo-mode startup test failed connecting to the database, because Development migrates and seeds before options are validated | `DemoModeTests` | The test uses the real Testcontainers database |
| 8.4: the API logged "Overriding HTTP_PORTS '8080'" (set by the base image) | Container logs during the end-to-end run | `ASPNETCORE_HTTP_PORTS` cleared in the demo compose file |
| 8.5: the new overlap rule failed 7 existing correction tests: their incomplete shift was followed one second later by an open shift, so the correction to 17:00 overlapped it | `ShiftCorrectionTests` | The fixture opens the next shift a day later; the rule is unchanged |
| 8.5: running Prettier without the project's settings reformatted all of `App.tsx` (quotes, line width) | `git diff` before testing | Reverted; the edit redone by hand in the existing style |
| 8.6/8.7: splitting the documentation into two commits, a failed script step was followed by a `git commit` on the next line (not chained with `&&`), giving three commits, the first mislabelled | Claude's own check of `git log` | Reported; with the user's approval the three local, unpushed commits were replaced by the two intended ones (identical final tree) |
| 8.8: `npm ci` failed with EPERM: Claude's screenshot dev server from 8.5 had kept running (`esbuild.exe` locked) after its task was stopped | `npm ci` | The leftover Vite and esbuild processes were stopped; afterwards the processes are checked by command line |
