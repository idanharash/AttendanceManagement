# Decisions

Design agreed before implementation; implemented phase by phase. Each section says what was chosen, what else was considered, and why.
Status: implemented through **Phase 0** (skeleton, configuration, local SQL Server, server-clock guard). Later sections describe agreed design not yet built.

## 1. Architecture
- **Layered monolith:** Domain, Application, Infrastructure, Api. Domain and Application do not reference EF Core or ASP.NET Identity.
  - *Rejected:* microservices, CQRS, MediatR. The domain is small; they add moving parts without solving a problem here.
- **Specific repositories** (`IShiftRepository`, `IEmployeeRepository`) with meaningful methods; interfaces in Application, implementations in Infrastructure; no `IQueryable` leaves them.
  - *Alternative considered:* using `DbContext` directly behind a small interface. Rejected to keep queries, joins and persistence in one place and keep EF out of the Application layer.
  - *Rejected:* a generic repository. It would expose EF-shaped operations without meaning.
  - A repository is added only for a concrete use case. `ITenantRepository` was dropped: its only use was reading the tenant's time zone, now carried as a claim.
- **One composition root** in `Program.cs`. Service registrations are validated when the host is built; settings are typed and validated at startup. A missing setting stops the app with a message naming the setting, never its value.

## 2. Multi-tenancy
- Shared database and schema with `TenantId` on tenant-owned rows.
- **Global Query Filters are the only tenant filter for reads.** They fail closed: with no tenant in context they match nothing. Repository methods take no `tenantId`, so a caller cannot pass the wrong one.
- **Writes:** a `SaveChanges` interceptor sets `TenantId` on insert and rejects changes to another tenant's rows.
- **Exception:** users are not globally filtered, because login happens before a tenant is known. `EmployeeRepository` filters explicitly; tests cover it.
- **Tenant context:** at login, `tenant_id` and `tenant_tz` claims are added; `ICurrentTenant` exposes them. Cross-tenant access returns 404.

## 3. Authentication
- ASP.NET Core Identity, roles `Employee` and `CompanyAdmin`, no public registration. `AppUser` lives in Infrastructure.
- Cookie authentication (`HttpOnly`, `Secure`, `SameSite=Strict`), same origin as the React app, plus antiforgery tokens on state-changing requests. The API returns 401/403, never redirects.
  - *Alternative considered:* bearer tokens. Cookies avoid storing tokens in browser JavaScript and are simpler for a same-origin SPA.

## 4. Time
- **No server or browser clock for attendance.** Enforced at compile time: server-clock APIs are banned in Domain and Application (Roslyn BannedApiAnalyzers, error RS0030). Infrastructure and Api may still use the clock for logging, metrics and timeouts.
- **External providers:** TimeAPI.io (primary), TimeZoneDB (fallback; free key kept outside Git). About 2 s timeout and one attempt each. Both fail → 503 and no data change. Both are re-verified (availability, any IANA zone, usage terms) before Phase 3.
  - *Rejected:* WorldTimeAPI (poor availability record); Google Time Zone API (returns an offset for a given time, not the current time).
  - *Rejected:* fetching the time once and adding elapsed time from a local monotonic counter. It saves calls but bends the "no server clock" rule.
- **Time zones:** each tenant has an IANA `TimeZoneId` (the first customer: `Europe/Zurich`, seeded, not hardcoded). The provider is called with the tenant's zone; the response is checked against the requested zone and converted to UTC. All timestamps are stored in UTC; local time is calculated for display, including overnight shifts and DST.

## 5. Attendance, idempotency and concurrency
- One row per shift. At most one `Open` shift per employee: filtered unique index on `Status = Open`.
- **Clock-in while a shift is open** always needs confirmation (no duration rule; the assignment defines none). The client confirms with `closeOpenShiftId`; the old shift becomes `Incomplete` with no invented clock-out time and the new one opens, in one `SaveChanges`. If the ID no longer matches the open shift, a new 409 `ConfirmationRequired` is returned.
- **Clock-out** is always allowed, whatever the shift's length.
- **Idempotency:** client-generated `ClockInRequestId` and `ClockOutRequestId`, unique per tenant, employee and operation (filtered unique indexes). The request ID is checked **before** calling the time provider, so a replay succeeds even when both providers are down. A key reused for the other operation returns 422.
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
| Request without a tenant in context | Query filters match nothing |

## 7. What we chose not to do
Payroll, vacations, manual attendance corrections, tenant self-service management, public registration, a maximum shift duration, microservices/CQRS/MediatR.

## 8. Known limitations
- A late clock-out can record a very long shift (for example 30 hours). There is no correction feature; payroll review must handle it.
- A change to a tenant's time zone applies to its users only after they log in again (no feature changes it today).
- TimeZoneDB's free tier is for non-commercial use and limited to 1 request/second; production needs a paid plan or another fallback.

## 9. Production readiness
Written in Phase 7: what is still missing for paying customers, and what is already in the code.
