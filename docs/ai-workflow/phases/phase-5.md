# Phase 5: React UI

Goal: a simple web UI for the agreed flows (login; clock in and out with status and the confirmation dialog; my shifts; the admin's employee pages and report), using the Phase 2-4 API, and implementing the client idempotency requirements agreed in Phase 4. Gate: an employee and an admin from two companies complete the full flow from a clean database.

## Approved plan (summary)
1. `src/Attendance.Web`: Vite, React 19, TypeScript (strict), plain CSS; no UI, router or state library; exact dependency versions and a committed `package-lock.json`; Vitest and React Testing Library.
2. Same origin: the Vite dev server proxies `/api` to the API; `npm run build` writes into the API's `wwwroot` (not committed), and the API serves it with a page fallback that never answers `/api/...` with the app.
3. Screens: login, Clock, My shifts, and for company admins Employees and Report, as tabs by role.
4. One API client (CSRF header, problem responses, 401 → login); the Phase 4 client idempotency rules with `sessionStorage`.
5. Tests: Vitest for the pending-operation store and clock logic, component tests, backend tests for static hosting, break-the-code checks; end-to-end run in the browser.
6. Recommendations: (1) Vite 6 on Node 20.15; (2) no router; (3) default date filters from the browser's date, in the company's zone; (4) resend an unresolved operation once after a refresh; (5) dev server on `http://localhost:5173`, relying on `localhost` being a secure context for the `Secure` cookie. **(1), (2), (3) and (5) approved; (4) rejected** (see feedback).

## User feedback at approval
1. **No automatic resend after a refresh.** Show the pending operation with Retry and Discard; Retry reuses the original request ID and confirmation details. Idempotency prevents duplicate execution, but does not mean the user's intention is still relevant.
2. **End-to-end idempotency:** test both "the request never reached the database" and "the transaction succeeded but the response never reached the client"; a refresh and retry with the original request ID must not create a duplicate.
3. **Times:** in the tenant's time zone, with the numeric UTC offset rather than only an abbreviation.
4. **State:** keep it simple, no Redux, polling or SignalR; the backend is the source of truth; refresh the attendance state after successes and conflicts.
5. **Errors:** 401 → login, keeping unresolved operations; 409 `confirmation_required` → dialog; 503 or network failure → keep the request ID, allow retry; never resume another user's or tenant's operation.
6. **Tests:** frontend behaviour (double click, request-ID persistence, refresh recovery, session expiry, confirmation, errors), not a copy of the backend tests.

## How the feedback was implemented
1. `ClockPage` reads the stored operation on load and shows it with **Retry** (same `requestId`, same `closeOpenShiftId`) and **Discard** (forget it, reload the status). Nothing is sent until the user clicks. While an operation is unresolved, Clock in/out is not offered. Test: a stored confirmed clock-in after a "refresh" is displayed, no POST is made, and Retry sends exactly the stored body.
2. End-to-end, real providers (results below): API stopped during a clock-out (never reached the database), and a clock-in whose 200 response was discarded in the page after the server committed it (lost response). Both: refresh, Retry, one row per request ID.
3. `formatLocal` prints the API's local value with its offset: `2026-03-28 22:00 UTC+01:00`. The browser's zone is never used for attendance times.
4. React state only; `GET /api/attendance/current` after every answer (success, conflict, rejection) and after Discard.
5. `sendOperation` stores the operation before sending; removes it after 200 / 400 / 403 / 409 / 422; keeps it after a network error, 5xx (including 503) and 401. A global 401 handler returns to login with a notice; the entry is under `attendance.pending.{tenantId}.{userId}.{operation}` and only the signed-in user's key is ever read. `/api/auth/me` now returns `tenantId` for that key.
6. 41 Vitest tests: `pendingOperations` (keys, isolation, corrupt entries), `sendOperation` (stored before sending, kept or removed per status), `ClockPage` (double click, disabled while pending, Retry after 503 and network error, refresh recovery without resend, Discard, other user's entry ignored, confirmation dialog, Cancel, confirmed retry keeps its confirmation, rejection refresh), `App` (401 keeps the operation and resumes it for the same user, different user on the same tab, sign out, role tabs), `format` (offsets, durations, company date).

## Review of the results
- **Manual acceptance test (user):** the user ran the application locally (`http://localhost:5173`, demo accounts) on the database from the end-to-end run, without a reset, and confirmed that it works as expected.
- **Approved:** Phase 5 as implemented, committed as `Phase 5: React UI with idempotent clock operations`.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The plan's key `attendance.pending.{tenantId}.{userId}...` needs the tenant ID, which `/api/auth/me` did not return | Writing the client | `MeResponse.TenantId` from the `tenant_id` claim; auth test asserts it |
| Vitest 3 (planned) has published advisories (`npm audit`: 2 critical, 1 moderate) | `npm audit` after install | Vitest 4.1.12 (no advisories, supports Node 20); audit clean |
| `npm install` with the machine's npm 10.7 crashed resolving Vitest 4's optional peer dependencies (`Cannot read properties of null (reading 'edgesOut')`, an npm bug) | The install | Lock file created once with `npx npm@10.9.4 install`; `npm ci` with npm 10.7 works from the lock file (verified) |
| Hosting test expected 404 for a missing `.js` file without a session; the deny-by-default policy answers 401 for every request that matches no endpoint | First test run | Kept the policy; the test now asserts the missing file is not answered with the app (401) |
| A component test found the Clock button while the status was still loading (disabled) | First test run | Wait until the button is enabled |
| A proxy 5xx without a body showed "Something went wrong." | End-to-end run (API stopped) | 5xx without a problem body: "The server is not available. Try again later." |
| Deactivation dialog said the user is "signed out at once"; sessions end at the next revalidation (within a minute) | End-to-end run | Wording corrected |
| "… can now sign in" stayed visible after deactivating that employee | End-to-end run | Message cleared on deactivation |
| Tab labels wrapped at phone width | End-to-end run (375 px) | `white-space: nowrap` |

## Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors |
| `dotnet test` | 176 passed, 0 failed (74 unit, 102 integration: +5 static hosting); the 2 live provider tests skipped by default |
| `npm run build` (`tsc --noEmit` + Vite) | Passed, no type errors; 205 kB JS (65 kB gzipped) |
| `npm test` (Vitest) | 41 passed; 3 consecutive runs |
| `npm ci` / `npm audit` | Works with npm 10.7; 0 vulnerabilities |
| Break-the-code checks (Vitest) | No double-click guard → 1 test fails. New request ID on Retry → 4. Automatic resend after refresh → 2. Operation removed on 503/network → 6. Removed on 401 → 2. Stored only after the response → 1. Key without the user → 5. Confirmed clock-in loses `closeOpenShiftId` → 2. Sign out keeps the operation → 1. Code restored, 41 pass |
| Static hosting (integration tests) | `/` and `/report` return `index.html` without a session; assets served; a missing file is not the app; unknown `/api/...` → 401 anonymous, 404 problem signed in; API endpoints still 401 without a session |
| End to end: setup | Clean database (dropped; the API re-created and seeded it), real time providers, docker-compose SQL Server. The built-in browser does not trust the .NET development certificate on this machine, so browser flows ran through the Vite dev server (`http://localhost:5173`, `/api` proxied to `https://localhost:7093`); the API-served build was checked with HTTP requests |
| `Secure` cookie on `http://localhost` (recommendation 5) | Sign-in through the dev server works; the session cookie is accepted |
| Zurich employee | Clock in / clock out with `ipgeolocation.io` times shown as `UTC+01:00`. Clocked in from a second tab while the first still showed "Not clocked in": Clock in → dialog with the open shift's start `2026-12-02 12:45 UTC+01:00`, status refreshed behind it → confirm → old shift Incomplete, new shift Open. My shifts: Closed, Incomplete (no clock-out), Open |
| Request never reached the database | API stopped; Clock out → "Unconfirmed clock out" with Retry/Discard; entry under tenant + user + operation; database: 0 rows with that request ID. Reload with the API down → "server could not be reached". API started, reload → operation shown, only `GET current` sent (no resend). Retry → 200; database: 1 row with that ID, the shift Closed |
| Response lost after the commit | Fetch patched in the page to discard the clock-in response after the server answered 200 → "Unconfirmed clock in"; database: the shift exists (Open). Reload, Retry with the same ID → 200 replay, same shift; database: 1 row with that ID, still one Open shift |
| Session expiry with an unresolved operation | Clock out failed (simulated offline), then the session was ended from the other tab. Retry → 401 → login with "Your session has ended…"; entry kept. The New York employee signed in on the same tab: entry not shown or sent, still stored. New York sign out cleared nothing of Zurich's. Zurich employee signed in again → operation shown → Retry → 200; database: 1 row with that ID |
| New York employee | Clock in / clock out shown as `UTC-05:00` |
| Zurich admin | Employees list; weak password → field messages from the API; employee created; deactivation with confirmation → Deactivated. Report: default range 2026-12-01 to today, Zurich data only, worked time from the 3 Closed shifts, Incomplete listed but not counted |
| New York admin | Report shows only New York, `America/New_York`, `UTC-05:00` |
| Phone width (375 px) | Usable after the tab-label fix |
| API-served build (`https://localhost:7093`) | `/` and `/report` → the app; asset 200; `/api/unknown` 401 anonymous, 404 signed in; login 204; clock-in 200 and replay 200 with the same shift; clock-out 200 |
