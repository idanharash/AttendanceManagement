# Decisions

Design agreed before implementation; implemented phase by phase. Each section says what was chosen, what else was considered, and why.
Status: implemented through **Phase 5** (skeleton, configuration, server-clock guard; domain model, schema, tenant isolation, seeding; login, sessions, CSRF, employee management; external time providers; clock in and out, my shifts, company report; React UI).

## 1. Architecture
- **Layered monolith:** Domain, Application, Infrastructure, Api. Domain and Application do not reference EF Core or ASP.NET Identity.
  - *Rejected:* microservices, CQRS, MediatR. The domain is small; they add moving parts without solving a problem here.
- **Specific repositories** (`IShiftRepository`, `IEmployeeRepository`) with meaningful methods; interfaces in Application, implementations in Infrastructure; no `IQueryable` leaves them.
  - *Alternative considered:* using `DbContext` directly behind a small interface. Rejected to keep queries, joins and persistence in one place and keep EF out of the Application layer.
  - *Rejected:* a generic repository. It would expose EF-shaped operations without meaning.
  - A repository is added only for a concrete use case. `ITenantRepository` was dropped: its only use was reading the tenant's time zone, now carried as a claim.
- **HTTP API: controllers** (`[ApiController]`), at the user's request, rather than minimal APIs: attribute routing, automatic 400 for invalid input, and global filters (CSRF) in one familiar model.
- **Expected failures are results, not exceptions.** Application services return `Result`/`Result<T>` with a typed `Error` (Validation → 400, NotFound → 404, Conflict → 409); controllers map them to RFC 9457 problem responses. Exceptions are reserved for bugs and end as a logged 500 without details.
- **One composition root** in `Program.cs`. Service registrations are validated when the host is built; settings are typed and validated at startup. A missing setting stops the app with a message naming the setting, never its value.

## 2. Multi-tenancy
- Shared database and schema with `TenantId` on tenant-owned rows.
- **Global Query Filters are the only tenant filter for reads.** They fail closed: with no tenant in context they match nothing. Repository methods take no `tenantId`, so a caller cannot pass the wrong one.
- **Writes:** the caller passes `TenantId` explicitly (`Shift.Open(tenantId, ...)`); a `SaveChanges` interceptor only enforces it. It rejects any write without a current tenant, an added entity of another tenant, a modified or deleted entity whose original `TenantId` is another tenant, and any change of `TenantId`. This covers loaded, added, attached and `Update`d detached entities alike.
  - **Forged entities:** a detached entity can claim the current tenant while carrying another tenant's row ID. `TenantId` is therefore a concurrency token: it is in every `UPDATE`/`DELETE` `WHERE` clause, so such a write matches no row and fails with a concurrency exception, even if the attacker knows the row's `RowVersion`.
  - Bulk `ExecuteUpdate`/`ExecuteDelete` are LINQ queries, so the query filter scopes them to the current tenant. Raw SQL writes bypass both mechanisms and are not used outside migrations and tests.
- **Exception:** users are not globally filtered, because login happens before a tenant is known. `EmployeeRepository` filters explicitly; tests cover it.
- **Database backstop:** `Shifts (TenantId, EmployeeId)` is a foreign key to `AspNetUsers (TenantId, Id)`, so a shift can never point at another tenant's employee, whatever the application code does.
- **Tenant context:** at login, `tenant_id` and `tenant_tz` claims (plus tenant name and full name) are added by `TenantClaimsPrincipalFactory`; `ICurrentTenant` exposes them. Cross-tenant access returns 404, indistinguishable from a missing record.

## 3. Authentication
- ASP.NET Core Identity (`AddIdentityCore`: only what is used, no UI), roles `Employee` and `CompanyAdmin` seeded by migration, no public registration. `AppUser` lives in Infrastructure.
- **Cookie session:** `HttpOnly`, `Secure` (always), `SameSite=Strict`, 8-hour sliding lifetime (`Session:Lifetime`). The API returns 401/403, never redirects. Local development therefore runs on HTTPS.
  - *Alternative considered:* bearer tokens. Cookies avoid storing tokens in browser JavaScript and are simpler for a same-origin SPA.
- **Deny by default:** a fallback authorization policy requires a signed-in user on every endpoint; only `csrf`, `login` and `/health/live` are anonymous. Employee management requires `CompanyAdmin`.
- **CSRF:** a global MVC filter validates the antiforgery token (header `X-XSRF-TOKEN`) on every POST/PUT/PATCH/DELETE, including login (login CSRF). `GET /api/auth/csrf` issues the token in a readable `XSRF-TOKEN` cookie; the client fetches a new one after login and logout, because tokens are bound to the user. MVC's built-in `AutoValidateAntiforgeryToken` needs the view services, so a small filter of our own is used.
- **Login failures look the same:** unknown email, wrong password, deactivated or locked account all return the same 401, so the API does not reveal which accounts exist.
- **Lockout:** 5 failed attempts lock an account for 15 minutes (`Identity:Lockout`). Password policy: at least 10 characters with upper case, lower case and a digit (`Identity:Password`). Unique email across tenants and lockout for new users are set in code, not configuration, because they are integrity guarantees.
- **Deactivation ends sessions:** deactivating a user changes their security stamp; sessions are revalidated every `Session:SecurityStampValidationInterval` (1 minute), so a deactivated user is signed out within that time and cannot log in again. Revalidation also rebuilds the claims, so a changed tenant time zone reaches existing sessions.
- **Employee management:** a company admin lists, views, creates and deactivates the users of their own company. Admins cannot deactivate themselves (409).
  - **Atomic creation:** the user row and the Employee role row are written by **one** `SaveChanges`, which is one database transaction. Identity is told not to save on its own (`AutoSaveChanges = false`) while it validates and hashes; the role row is staged through the user store.
    - *Rejected (found by a test):* an explicit transaction around Identity's two saves. Under concurrent creation of the same email, Identity re-reads the email and user-name indexes between its two saves while holding the first insert's locks; SQL Server picked deadlock victims (error 1205) and requests failed with 500 after seconds of lock waits.
  - **Duplicate email:** Identity's validator catches the usual case; two concurrent requests can both pass it, so the database's unique email and user-name indexes are the real guard. The resulting SQL error 2601 is translated to 409. The 409 also reveals to an admin that the email exists in another company; that is accepted, since email must be globally unique for login.

## 4. Time
- **No server or browser clock for attendance.** Enforced at compile time: server-clock APIs are banned in Domain and Application (Roslyn BannedApiAnalyzers, error RS0030). Infrastructure and Api may still use the clock for logging, metrics and timeouts.
- **External providers (verified live in Phase 3, 2026-12-02):** ipgeolocation.io Timezone API v3 (primary), TimeZoneDB v2.1 (fallback). Both need a free key, kept outside Git (user-secrets locally, environment variables or a secret store in production). One attempt each, 2 s per attempt (`TimeProviders:AttemptTimeout`). Both fail → 503 and no data change.
  - **ipgeolocation.io:** returns the UTC unix time with milliseconds (`current_time_unix`) and the current offset with DST. Free plan: 1,000 requests/day, commercial use allowed; paid plans from about $19/month.
  - **TimeZoneDB:** HTTPS answered in about 0.5 s. Its `timestamp` is the *local* time written as unix seconds, so UTC = `timestamp - gmtOffset`; one-second precision. Free tier: non-commercial, 1 request/second (fine for a fallback, not for production; premium about $5/month).
  - *Rejected after measuring:* TimeAPI.io, the original primary: 4-10 s to first byte and 5 of 11 calls returned 502, no published terms. WorldTimeAPI: connections failed. worldclockapi.com: HTTP only, minute precision. API Ninjas: free tier non-commercial. Google Time Zone API: returns an offset for a given time, not the current time.
  - *Rejected:* fetching the time once and adding elapsed time from a local monotonic counter. It saves calls but bends the "no server clock" rule.
- **Provider structure:** one adapter per external provider, a common adapter interface, and a separate fallback component.
  - `IExternalTimeProvider` (Application): the only interface use cases see. It returns a `TimeReading` (UTC instant + source) for a time zone, or the `time_unavailable` error (`ErrorType.Unavailable` → 503).
  - `ITimeProviderAdapter` (Infrastructure): `IpGeolocationAdapter`, `TimeZoneDbAdapter`. Each owns its typed `HttpClient`, request format and response parsing, and maps the response to a `TimeReading`.
  - `FallbackTimeProvider` (Infrastructure) implements `IExternalTimeProvider`: tries the adapters in the configured order, applies the per-attempt timeout, logs and counts each failure (meter `Attendance.TimeProviders`: `time_provider.requests` and `time_provider.duration` by provider and outcome), and returns the first valid reading. It contains no provider-specific code.
  - *Why:* adding, replacing or reordering a provider changes one adapter and configuration, not the fallback logic; each adapter and the fallback rules are tested separately.
- **Configuration:** `TimeProviders:Primary`, `TimeProviders:Fallback`, `TimeProviders:FallbackEnabled` and `TimeProviders:AttemptTimeout` in `appsettings.json`; each provider's endpoint in its own `timeproviders.{provider}.json`; keys `TimeProviders:IpGeolocation:ApiKey` and `TimeProviders:TimeZoneDb:ApiKey` in user-secrets. Startup validation: every *enabled* provider needs an HTTPS URL and a key; a fallback is required unless `FallbackEnabled` is explicitly `false` (then one provider is allowed and the disabled one needs no key). Messages name the setting, never the value.
  - Primary and Fallback are two settings rather than an ordered list: configuration arrays merge by index, so overriding a list from environment variables is error-prone.
- **Timeout vs. cancellation:** the timeout covers the whole attempt: connect, send, response headers *and reading the body* (the body is buffered under the same token; tested with a response whose body never finishes). A provider timeout moves on to the next provider. Cancellation by the caller (request aborted, shutdown) is not a provider failure: it is rethrown immediately and the fallback is not asked.
- **Response checks:** the returned zone must equal the requested zone; the instant must lie in a fixed plausible range (2020-2100, not "near now": that would need the server clock); the provider's UTC offset must equal the offset from the server's time zone data for that instant (covers DST, half- and quarter-hour zones). A failed check is treated like a provider failure. **These checks keep the data consistent; they cannot prove that the returned time is accurate.** A provider whose clock is wrong but self-consistent would be accepted.
- **API keys are never exposed.** Both providers accept the key only in the query string (ipgeolocation.io documents no header option), so the request URL is a secret:
  - our log messages never include the URL, the response body or the exception object; failures are logged by category (timeout, `HttpRequestError`, HTTP status, which check failed);
  - automatic `HttpClient` logging is removed for these clients (`RemoveAllLoggers`). Defence in depth: .NET 10 already redacts the query string (`?*`) in HttpClient logs, in the `url.full` trace tag and in the `System.Net.Http` request events, which the tests confirmed;
  - error and validation messages never contain the key;
  - an integration test runs the real registrations against a closed port and asserts the key is absent from all logs (every level), all `Activity` data and the `System.Net.Http` event payloads.
  - *Not covered:* the private networking trace source (`Private.InternalDiagnostics.System.Net.Http`), which an operator can enable for low-level debugging, and the redaction opt-out switch `System.Net.Http.DisableUriRedaction`. Neither may be enabled in production.
- **Out of scope for now (production improvements, see section 9):** retries, a circuit breaker (skip a provider that keeps failing instead of waiting for its timeout on every request), caching, and calling both providers in parallel (lower latency when the primary is slow, at twice the quota).
- **Time zones:** each tenant has an IANA `TimeZoneId` (the first customer: `Europe/Zurich`, seeded, not hardcoded). The provider is called with the tenant's zone; the response is checked against the requested zone and converted to UTC. All timestamps are stored in UTC; local time is calculated for display, including overnight shifts and DST.

## 5. Attendance, idempotency and concurrency
- One row per shift. At most one `Open` shift per employee: filtered unique index on `Status = Open`.
- **Who clocks in:** every signed-in user of a company, employees and company admins alike (a shift only needs a user of the same company).
- **Clock-in while a shift is open** always needs confirmation (no duration rule; the assignment defines none). The client confirms with `closeOpenShiftId`; the old shift becomes `Incomplete` with no invented clock-out time and the new one opens, in one `SaveChanges`. If the ID no longer matches the open shift, a new 409 `confirmation_required` is returned. If the confirmed shift is already gone (closed elsewhere), the clock-in simply opens a new shift.
- **Clock-out** is always allowed, whatever the shift's length.
- **Endpoints** (Phase 4): `GET /api/attendance/current`, `POST /api/attendance/clock-in` `{requestId, closeOpenShiftId?}`, `POST /api/attendance/clock-out` `{requestId}`, `GET /api/attendance/shifts?from&to`, `GET /api/reports/attendance?from&to&employeeId?` (CompanyAdmin).
  - Responses: 200 with the shift; 400 missing or empty request ID; 409 `confirmation_required` (with `openShiftId`, `openShiftClockInUtc`, `openShiftClockInLocal`), `no_open_shift` or `shift_changed`; 422 `request_id_reused`; 503 `time_unavailable` or `time_inconsistent`. A 503 stores nothing: retry with the same request ID.
  - A shift is returned with UTC and local times (local with its UTC offset, for example `2026-03-29T06:00:00+02:00`), the time source of each timestamp, and the duration of a closed shift, computed from UTC so a DST change during the shift is counted correctly.
- **Order of a clock-in or clock-out:** (1) look up the request ID; (2) checks that need no time (open shift, confirmation); (3) the external time provider; (4) one `SaveChanges`. Before any refusal (409) the request ID is looked up again, so a concurrent request with the same ID that was saved in the meantime is answered as a replay, not as an error.
- **Replays** return the shift *as it is now*, always 200: repeating a clock-in after the shift was closed returns the closed shift. The request ID identifies the operation; the response reports the current state.
- **Request IDs are scoped to tenant and employee.** The lookup runs through the tenant query filter and filters by the signed-in employee; the unique indexes are on `(TenantId, EmployeeId, RequestId)`. The same ID sent by another employee or by another company's employee is a new request for them, never someone else's shift. Database constraints remain the final guard: a lost race is detected by the unique indexes or the row version, translated to an outcome by `ShiftRepository`, and resolved by re-reading.
- **Atomicity of a confirmed clock-in:** the old shift's `UPDATE` (to `Incomplete`) and the new shift's `INSERT` run in one `SaveChanges`, which is one transaction. EF Core orders commands for the same table as deletes, then updates, then inserts, so the `UPDATE` that releases the one-open-shift index runs before the `INSERT` that takes it. If the `INSERT` fails, the transaction is rolled back and the old shift stays `Open` with an unchanged row version. Both are tested: a command interceptor lets the `INSERT` run in the database and then fails it; the test asserts the old shift is unchanged and that the `UPDATE` was sent first.
- **Clock skew:** if the provider's clock-out time is earlier than the clock-in, nothing is written and 503 `time_inconsistent` is returned; the client retries as for a provider outage. The check constraint `ClockOutUtc >= ClockInUtc` stays as the final guard and maps to the same error.
- **My shifts and the report:** `from` and `to` are local dates in the company's time zone, both inclusive. A shift belongs to the local date it started on (an overnight shift appears once). Local midnight is converted with the zone's rules; a midnight that does not exist (DST gap) starts the day at the first valid local time. The range is at most 366 days: a technical bound on the response size, not a business rule; no paging.
  - The report lists every shift (Open, Closed, Incomplete) with the employee's name and email, and per employee the number of shifts by status and the worked time. **Only Closed shifts count towards worked time**; Open and Incomplete shifts are listed but contribute nothing. An `employeeId` of another company returns 404.
- **Client requirements (agreed in Phase 4, implemented in Phase 5, see section 5a):**
  - one request ID per logical operation (clock in, clock out, confirmed clock in), generated before the first attempt;
  - no second submission while a request is pending;
  - pending request IDs are kept in `sessionStorage`, keyed by tenant, user and operation, so a browser refresh does not lose them;
  - retrying an unresolved operation (network error, 503, refresh) reuses the same request ID; it is cleared only after a final answer (200, 409, 422);
  - for a confirmation, the `closeOpenShiftId` shown to the user is kept with the pending request, so a retry confirms the same shift.
- **Schema rules** (all enforced by SQL Server, tested with raw SQL that bypasses the domain):
  - `Status` must be `Open`, `Closed` or `Incomplete`. The column uses a binary (case-sensitive) collation; with the default case-insensitive collation, `'open'` passed both the check constraint and the open-shift index filter.
  - `Closed` has every clock-out field; `Open` and `Incomplete` have none, so no clock-out time can be invented.
  - `ClockOutUtc >= ClockInUtc`.
  - Timestamps are `datetime2(7)` in UTC; a value converter refuses non-UTC values and reads values back as UTC.
- **Idempotency:** client-generated `ClockInRequestId` (required) and `ClockOutRequestId` (set only on clock-out), each unique per tenant, employee and operation. The request ID is checked **before** calling the time provider, so a replay succeeds even when both providers are down. A key reused for the other operation returns 422.
- **Concurrency:** constraints and `rowversion`, not locks. The time provider is called before the database, so no locks are held during HTTP calls. A single `SaveChanges` is the transaction; explicit transactions only where one operation needs more.
- **Provider clock skew:** check constraint `ClockOutUtc >= ClockInUtc`; violation returns a retryable error. `ClockInSource` and `ClockOutSource` record which provider supplied each timestamp.

## 5a. Web UI (Phase 5)
- **Stack:** React 19 + TypeScript (strict) built with Vite 6, in `src/Attendance.Web`. No UI library, no router, no state library (no Redux), no polling, no SignalR: four screens and one form each do not need them. Dependencies are pinned to exact versions with a committed `package-lock.json`. Tests: Vitest + React Testing Library (jsdom).
  - Vite 6 rather than 7: Vite 7 needs Node 20.19+, the development machine has Node 20.15. Vitest 4 rather than 3: Vitest 3 has published advisories (`npm audit`), Vitest 4 has none and still supports Node 20.
- **Same origin:** the session cookie is `SameSite=Strict` and `Secure`, so the UI and the API share one origin.
  - *Development:* the Vite dev server (`http://localhost:5173`) proxies `/api` to the API on `https://localhost:7093`. Browsers treat `localhost` as a secure context, so `Secure` cookies work on `http://localhost` (verified in the end-to-end run).
  - *Built app:* `npm run build` writes the app into the API's `wwwroot` (not committed); the API serves it with `UseStaticFiles`, before authentication. Every path without a file extension falls back to `index.html` (anonymous, so the login screen can load); `/api/...` paths that match no endpoint stay API answers (404, or 401 without a session), never the app. A missing file with an extension is not answered with the app either; like every request that matches no endpoint, it is denied by default without a session.
- **Navigation:** tabs by role (Clock, My shifts; plus Employees and Report for company admins). A page refresh opens the Clock tab.
- **The backend is the source of truth.** The clock screen reads `GET /api/attendance/current` when it opens and again after every answer to a clock-in or clock-out (success, conflict, rejection) and after Discard. Nothing is computed from a local copy; there is no live elapsed-time counter (it would need the browser clock).
- **Times:** shown exactly as the API returns them: the local time in the company's time zone with its numeric UTC offset, for example `2026-03-28 22:00 UTC+01:00` and `2026-03-29 06:00 UTC+02:00` on a DST night. Abbreviations such as CET/CEST are not used: they are ambiguous and depend on the browser's locale data. The browser's time zone is never used to display an attendance time.
- **Default date filters (browser date):** My shifts and the report open with the current month up to today, in the company's time zone, computed from the browser's clock with `Intl`. This only pre-fills two filter fields that the user can change; it never produces or changes an attendance timestamp. *Alternative rejected:* asking the time provider for "today" on every page view would spend provider quota on a convenience.
- **One API client module:** sends `X-XSRF-TOKEN` from the `XSRF-TOKEN` cookie on every POST; fetches a new token after login (and right before login, because a token issued to an ended session is no longer valid) and after logout. Any 401 returns to the login screen.
- **Idempotency in the client (the Phase 4 client requirements):**
  - A request ID is created with `crypto.randomUUID()` (UUID v4) when the user starts a logical operation: clock in, clock out, or a confirmed clock in (a confirmation is a new operation with a new ID and `closeOpenShiftId`).
  - **No duplicate submission:** the buttons are disabled while an operation is unresolved, and an in-memory flag, set synchronously on the first click, ignores a second click that arrives before React re-renders the button.
  - **Stored before sending:** the operation is written to `sessionStorage` before the request leaves, under `attendance.pending.{tenantId}.{userId}.{clock-in|clock-out}`, with `requestId` and, for a confirmed clock-in, `closeOpenShiftId` and the open shift's local start shown in the dialog. `/api/auth/me` returns `tenantId` for this key (added in Phase 5).
  - **Removed only after a final answer:** 200; 409 (`confirmation_required` opens the dialog; `no_open_shift`, `shift_changed`); 400; 403; 422. **Kept** after a network error, a 5xx (including 503), a refresh while the request is in flight, and a 401.
  - **No automatic resend.** An unresolved operation (after a failure, or found after a refresh or a new sign-in) is shown with **Retry** and **Discard**. Retry sends the same request ID and the same confirmation details; Discard forgets it and reloads the status from the server. Idempotency prevents a duplicate, but it does not tell whether the user still wants the operation, so the user decides. While an operation is unresolved, no other clock operation can start.
  - **Never another user's operation:** only the signed-in user's own key (tenant and user from the session) is read. A different user signing in on the same tab does not see, resume or remove it.
  - **401** returns to the login screen and keeps the operation; when the same user signs in again it is shown with Retry and Discard. **Sign out** removes the signed-in user's own unresolved operations (an explicit end of the session; the server state is unaffected).
  - `sessionStorage` is per tab and is cleared when the tab closes; if it is unavailable, operations still work but cannot be resumed after a refresh.

## 5b. Operations: logs, metrics, health, rate limiting, load test (Phase 6)
- **Logs:** one JSON object per line on the console outside Development (`Logging:Console:FormatterName`; Development keeps the readable format). Every entry carries `TraceId` and `SpanId`; requests of signed-in users add `TenantId` and `UserId` (IDs only, never names or emails). One request log line per request with method, path, status and duration only.
  - *Never logged:* request or response bodies, query strings, headers, cookies, passwords, CSRF tokens, API keys, and (since Phase 3) a time provider's URL, body or `HttpRequestException`.
  - *Why the console:* the platform (container runtime, log agent) collects stdout; the app needs no log shipping of its own.
- **Metrics:** OpenTelemetry, exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (nothing is collected or sent otherwise). ASP.NET Core, Kestrel, rate limiting, HttpClient and runtime meters, plus:
  - `attendance.operations{operation, outcome}`: `operation` is `clock_in`/`clock_out`, `outcome` is `created`, `replayed` or the error code (`confirmation_required`, `time_unavailable`, ...).
  - `time_provider.requests` and `time_provider.duration{provider, outcome}` (Phase 3).
  - *Low cardinality:* tags come from fixed sets. `TenantId`, `UserId`, request IDs and paths with IDs are never metric tags; per-tenant questions are answered from the logs.
  - Locally, `docker compose --profile observability up -d` starts the Aspire dashboard (ports bound to 127.0.0.1, anonymous access, local use only).
- **Health:** `/health/live` (the process answers) and `/health/ready`:
  - `database`: can the API connect? Failure → `Unhealthy`, HTTP 503 (the instance cannot serve anything useful).
  - `time-providers`: the latest outcome of each provider from **real** clock-in/out calls. It never calls a provider, so probes spend no provider quota. A provider is `unknown` before its first call and when its latest call is older than 10 minutes; a recent failure → `Degraded`, still HTTP 200. *Why not 503:* during a provider outage sign-in, current status, my shifts, reports and employee management keep working and clock requests answer 503 themselves; taking the instance out of the load balancer would turn a partial outage into a full one.
  - The response lists each check's status, description and data, never exception details or connection strings.
- **Login rate limiting:** 10 attempts per minute per client IP address (fixed window, no queue), then 429 with `Retry-After`. Only `POST /api/auth/login` is limited. Settings `RateLimiting:Login:PermitLimit` and `Window`.
  - *Limits of IP-based limiting:* users behind one shared address (a corporate NAT or proxy) share the budget, so legitimate users can be blocked together; a distributed attack from many addresses stays under the limit. It slows down password guessing from one source; it does **not** solve the account-lockout problem (section 8).
  - *Behind a reverse proxy* the client address must come from forwarded headers of trusted proxies only (deployment configuration, Phase 7); otherwise every user shares the proxy's address.
  - *Production improvement:* combine per-IP limits with per-account limits (attempts per email across all addresses) and progressive delays, so neither a shared address nor a distributed attack defeats the limit.
- **HSTS** outside Development (the API already requires HTTPS).
- **Provider URLs:** HTTPS only. Plain HTTP is accepted only for a loopback host (`localhost`, `127.0.0.1`, `[::1]`) and only outside Production, for local stubs such as the load test's WireMock. Production rejects HTTP at startup even for loopback.
- **Load test** (`tests/load`, report in `docs/load-test/report.md`): k6 against the real API (Release build) and a dedicated SQL Server container; WireMock stands in for both time providers.
  - Steady: 40 virtual users for 3 minutes (36 employees clocking in and out with think time and sequential replays, 4 admins reading reports). Contention: bursts of 10 parallel requests per employee with the same and with different request IDs. Both: no 5xx, every functional check passes.
  - *Latency target:* p95 under 500 ms, enforced for the steady load only. It was first set for both scenarios, without a prior benchmark, capacity analysis or business requirement. Contention missed it in all three runs (671, 832, 904 ms) while every answer and every invariant was correct; the cause is queueing of ~100 simultaneous requests on a shared 4-core laptop. Decision (user, Phase 6 review): contention is a correctness and data-integrity test; its latency is measured and reported, not enforced. The workload stays as it is, and there is no performance tuning without profiling evidence. The original target and all results stay in the report.
  - Afterwards: database invariants (at most one open shift per employee, no duplicate request IDs, no clock-out before clock-in, no overlap, no cross-tenant row) and WireMock request counts.
  - *Provider calls:* a replay after the commit must not call the provider (steady: calls = created operations, exactly). Parallel requests with the same request ID may each call the provider before the first commit; that is accepted by design (section 5), so contention only bounds the count (at least one call per created operation, at most one per request).
  - *What it shows:* how this application behaves under the tested load on the tested machine. It says nothing about the real providers' latency, rate limits or capacity.
- **CI** (`.github/workflows/ci.yml`, GitHub Actions on push and pull request to `main`): backend restore, Release build (warnings are errors) and all tests, including the integration tests against SQL Server through Testcontainers; web `npm ci`, Vitest, type check and build. The load test is not in CI: it takes about 6 minutes and its latency depends on the host, so a shared runner would make the threshold noisy. The live provider tests skip themselves (no API keys in CI).

## 6. Edge cases
| Case | Handling |
|---|---|
| Two clock-ins at once, different keys | Open-shift index lets one win; the other gets 409 |
| Same request sent twice (retry, double click) | Request-ID index; the original result is returned |
| Two concurrent clock-outs | `rowversion` conflict; original result or 409 |
| Two confirmed clock-ins closing the same open shift | `rowversion`; the loser gets `ConfirmationRequired` for the now-open shift |
| Forgot to clock out | Next clock-in asks for confirmation; old shift becomes `Incomplete` |
| Both time providers down | 503, nothing written; replays of completed requests still succeed |
| Providers disagree by a few seconds | Clock-out earlier than clock-in: 503 `time_inconsistent`, nothing written, retry with the same ID; check constraint as backstop; time source stored per timestamp |
| Same request ID sent by another employee or another company | A new request for them; lookup and unique indexes are per tenant and employee |
| Request ID of a clock-in reused for a clock-out (or the reverse) | 422 `request_id_reused` |
| Confirmed clock-in: the new shift's insert fails | One transaction: the old shift stays `Open`, row version unchanged |
| A lost race finds a different state (shift closed elsewhere) | 409 `shift_changed`; the client refreshes |
| Overnight shift, DST change during a shift | UTC storage; local display via the tenant's IANA zone |
| Request without a tenant in context | Query filters match nothing; writes are rejected |
| Detached or forged entity of another tenant attached/updated | Interceptor rejects it, or the `TenantId` concurrency token makes the write match no row |
| Status written in another letter case (`'open'`) | Binary collation; the check constraint rejects it |
| Two admins create the same email at once | One succeeds; the unique index rejects the other, returned as 409 |
| Role assignment fails after the user row is written | Same transaction: the user row is rolled back |
| Admin deactivates an employee who is signed in | Session rejected at the next revalidation (within 1 minute) |
| Admin tries to deactivate themselves | 409 |
| Double click on Clock in / Clock out | One request: in-memory flag plus disabled button |
| Response lost after the server saved the shift; user refreshes | Operation kept in `sessionStorage`; Retry sends the same request ID; the API returns the stored shift (no second shift, no provider call) |
| Request never reached the server (network down, API stopped) | Operation kept; Retry with the same request ID executes it once |
| Session expires while an operation is unresolved | Login screen; the operation is kept and offered again to the same user |
| Another user signs in on the same browser tab | The first user's operation is neither shown nor resumed |

## 6a. Database setup and seeding
- One EF Core migration history in Infrastructure; `dotnet-ef` is a local tool (`dotnet tool restore`).
- **Roles** are seeded by a migration, so they exist in every environment.
- **Development:** the API applies migrations and seeds two demo tenants at startup (`Zurich Demo AG` / `Europe/Zurich`, `New York Demo Inc` / `America/New_York`, to exercise a second zone and other DST dates), each with one admin and one employee. Seeding is idempotent.
  - The demo password is in `appsettings.Development.json`. It is committed on purpose so a reviewer can log in right after cloning; it is not a real credential and the accounts exist only in a local Development database.
- **Other environments:** migrations are never applied at startup; they are applied with an idempotent SQL script or a migration bundle as a deployment step.
  - *Why:* several instances starting at once would race on migrations, and the app's database user should not need schema rights.

## 7. What we chose not to do
Payroll, vacations, manual attendance corrections, tenant self-service management, public registration, a maximum shift duration, microservices/CQRS/MediatR. For accounts: creating admins, reactivation, password change and reset (no email infrastructure).

## 8. Known limitations
- A late clock-out can record a very long shift (for example 30 hours). There is no correction feature; payroll review must handle it.
- **Cross-operation request-ID race (accepted trade-off).** "A request ID used for clock-in cannot be used for clock-out, and the reverse" (422 `request_id_reused`) is checked in code, not by the database. Two concurrent requests from the same employee that send the same request ID K to clock-in and to clock-out can both succeed, when one request's commit lands between the other's request-ID lookup and its open-shift read (two consecutive queries, a window of milliseconds):
  - *Scenario A, K on two shifts:* shift S1 is open. Clock-out K and clock-in K both look up K and find nothing. Clock-out K closes S1 with `ClockOutRequestId = K` and commits. Clock-in K then reads no open shift (so no confirmation is needed) and inserts S2 with `ClockInRequestId = K`. Both return 200 instead of one 422.
  - *Scenario B, K on both columns of one shift:* no shift is open. Clock-in K inserts S1 with `ClockInRequestId = K`. Clock-out K looked up K just before that commit and reads the open shift just after it, so it closes S1 with `ClockOutRequestId = K`; S1 is unchanged since it was read, so the row version matches.
  - *Why the indexes cannot catch it:* `UX_Shifts_ClockInRequestId` and `UX_Shifts_ClockOutRequestId` are each unique within one column. A unique index cannot compare a value in one column with values in another column, and in scenario A the two values are on different rows. A check constraint `ClockOutRequestId <> ClockInRequestId` would only cover scenario B (same row).
  - *Already caught:* when both requests change the same open shift (a confirmed clock-in and a clock-out of S1), the row version lets only one save succeed and the other is answered with 422.
  - *What stays correct:* every stored shift satisfies all database constraints. Each operation the client sent happened exactly once, every timestamp came from the external provider, there is at most one open shift, no duplicate shift and no invented clock-out. What can be violated is the cross-operation idempotency contract: the second request is not refused with 422, and in scenario A a later replay of the clock-out K finds S2 first (the clock-in match) and answers 422 instead of returning S1. Replays never write.
  - *Risk:* the Phase 5 client generates a fresh UUID v4 with `crypto.randomUUID()` for each logical operation. UUID v4 has 122 random bits, so an accidental collision is practically impossible. The race additionally needs the same tenant, the same employee, two different operation types and concurrent timing within milliseconds. Only a defective or deliberately non-compliant API client can trigger it, and such a client cannot use it to bypass tenant isolation, reach another employee's shifts, falsify the externally provided timestamps or create a second open shift: the session, the tenant query filter, the external time provider and the database constraints still apply.
  - *Decision:* accepted deliberately. The practical risk is negligible under normal use, and a dedicated request-ID table (section 9) would add complexity out of proportion to that risk and to the assignment's scope. This is an explicit engineering trade-off, not an overlooked bug.
- Report and "my shifts" ranges are limited to 366 days and are not paged.
- **Web UI:** an unresolved operation lives in `sessionStorage`, so it is per tab and lost when the tab is closed (the server state stays correct; the user sees it on the next load). The UI is English only and has no automated browser end-to-end tests (checked manually per phase; Vitest covers the client logic).
- A change to a tenant's time zone reaches existing sessions at the next session revalidation (within 1 minute). No feature changes it today.
- Account lockout lets someone who knows an email lock that user out for 15 minutes. The per-IP login rate limit (section 5b) slows this down from one address but does not prevent it: a distributed attack stays under the limit, and users behind one shared address can be rate limited together. Combined per-IP and per-account limiting is a production improvement (section 9).
- TimeZoneDB's free tier is for non-commercial use and limited to 1 request/second; production needs a paid plan or another fallback. ipgeolocation.io's free plan allows 1,000 requests/day.
- Provider responses are checked for consistency, not accuracy (see section 4).
- The provider must return the zone name exactly as requested. A tenant configured with an alias (for example `Asia/Calcutta` instead of `Asia/Kolkata`) may be answered with the canonical name and rejected; tenant zones should use canonical IANA names.
- While the primary provider is down, every clock action waits for its timeout (up to 2 s) before the fallback is asked. A circuit breaker would remove that delay.

## 9. Production readiness
Written in Phase 7: what is still missing for paying customers, and what is already in the code.

Production improvements identified so far:
- **Request-ID table (full fix for the cross-operation race in section 8):** a `RequestIds` table with a unique key on `(TenantId, EmployeeId, RequestId)` and the operation type. The request ID must be registered in the same `SaveChanges` (one transaction) as the attendance change, so the database refuses any second use of an ID, whatever the operation, and a replay is answered from that table.
- **Time providers (section 4):** retries, a circuit breaker, caching, parallel provider calls, paid plans.
- **Login protection (section 5b):** per-account limits in addition to per-IP limits, progressive delays, and forwarded-header configuration for the real client address behind a proxy.
