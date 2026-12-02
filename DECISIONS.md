# Decisions

Design agreed before implementation; implemented phase by phase. Each section says what was chosen, what else was considered, and why.
Status: implemented through **Phase 2** (skeleton, configuration, server-clock guard; domain model, schema, tenant isolation, seeding; login, sessions, CSRF, employee management). Time providers, attendance and the UI are agreed design not yet built.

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
- **Clock-in while a shift is open** always needs confirmation (no duration rule; the assignment defines none). The client confirms with `closeOpenShiftId`; the old shift becomes `Incomplete` with no invented clock-out time and the new one opens, in one `SaveChanges`. If the ID no longer matches the open shift, a new 409 `ConfirmationRequired` is returned.
- **Clock-out** is always allowed, whatever the shift's length.
- **Schema rules** (all enforced by SQL Server, tested with raw SQL that bypasses the domain):
  - `Status` must be `Open`, `Closed` or `Incomplete`. The column uses a binary (case-sensitive) collation; with the default case-insensitive collation, `'open'` passed both the check constraint and the open-shift index filter.
  - `Closed` has every clock-out field; `Open` and `Incomplete` have none, so no clock-out time can be invented.
  - `ClockOutUtc >= ClockInUtc`.
  - Timestamps are `datetime2(7)` in UTC; a value converter refuses non-UTC values and reads values back as UTC.
- **Idempotency:** client-generated `ClockInRequestId` (required) and `ClockOutRequestId` (set only on clock-out), each unique per tenant, employee and operation. The request ID is checked **before** calling the time provider, so a replay succeeds even when both providers are down. A key reused for the other operation returns 422.
- **Concurrency:** constraints and `rowversion`, not locks. The time provider is called before the database, so no locks are held during HTTP calls. A single `SaveChanges` is the transaction; explicit transactions only where one operation needs more.
- **Provider clock skew:** check constraint `ClockOutUtc >= ClockInUtc`; violation returns a retryable error. `ClockInSource` and `ClockOutSource` record which provider supplied each timestamp.

## 6. Edge cases
| Case | Handling |
|---|---|
| Two clock-ins at once, different keys | Open-shift index lets one win; the other gets 409 |
| Same request sent twice (retry, double click) | Request-ID index; the original result is returned |
| Two concurrent clock-outs | `rowversion` conflict; original result or 409 |
| Two confirmed clock-ins closing the same open shift | `rowversion`; the loser gets `ConfirmationRequired` for the now-open shift |
| Forgot to clock out | Next clock-in asks for confirmation; old shift becomes `Incomplete` |
| Both time providers down | 503, nothing written; replays of completed requests still succeed |
| Providers disagree by a few seconds | Check constraint + retryable error; time source stored per timestamp |
| Overnight shift, DST change during a shift | UTC storage; local display via the tenant's IANA zone |
| Request without a tenant in context | Query filters match nothing; writes are rejected |
| Detached or forged entity of another tenant attached/updated | Interceptor rejects it, or the `TenantId` concurrency token makes the write match no row |
| Status written in another letter case (`'open'`) | Binary collation; the check constraint rejects it |
| Two admins create the same email at once | One succeeds; the unique index rejects the other, returned as 409 |
| Role assignment fails after the user row is written | Same transaction: the user row is rolled back |
| Admin deactivates an employee who is signed in | Session rejected at the next revalidation (within 1 minute) |
| Admin tries to deactivate themselves | 409 |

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
- A change to a tenant's time zone reaches existing sessions at the next session revalidation (within 1 minute). No feature changes it today.
- Account lockout lets someone who knows an email lock that user out for 15 minutes. Per-IP rate limiting on login belongs in production hardening.
- TimeZoneDB's free tier is for non-commercial use and limited to 1 request/second; production needs a paid plan or another fallback. ipgeolocation.io's free plan allows 1,000 requests/day.
- Provider responses are checked for consistency, not accuracy (see section 4).
- The provider must return the zone name exactly as requested. A tenant configured with an alias (for example `Asia/Calcutta` instead of `Asia/Kolkata`) may be answered with the canonical name and rejected; tenant zones should use canonical IANA names.
- While the primary provider is down, every clock action waits for its timeout (up to 2 s) before the fallback is asked. A circuit breaker would remove that delay.

## 9. Production readiness
Written in Phase 7: what is still missing for paying customers, and what is already in the code.
