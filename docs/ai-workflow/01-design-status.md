# Design status after the initial discussion

Date: 2026-12-01. Written in Claude Code after re-reading the assignment and
[00-initial-design-discussion.md](00-initial-design-discussion.md).

All architecture decisions are now agreed. The only remaining check is to verify the external time providers, which is the first step of Phase 3. No implementation has started.

## Process and environment
- Stack: .NET 10, EF Core, SQL Server, React, with a simple UI. No payroll, vacations or manual corrections.
- Layered monolith with four projects: API, Application, Domain, Infrastructure. No microservices, CQRS or MediatR.
- Implementation continues in the local Claude Code environment, in this folder.
- Work moves by milestone, not by date:
  - **A, Foundation:** phases 0–2.
  - **B, Working system:** phases 3–5.
  - **C, Production readiness and docs:** phases 6–7.
- Each phase passes the same gate: plan approved → implemented → tests pass → end-to-end check → user review → commit only with the user's approval → AI workflow notes saved.
- Git is initialized locally. The user creates the private GitHub repository and gives the reviewer access.
- Prompts, plans, feedback and corrections are kept in `docs/ai-workflow/`.
- A resolved decision is reopened only when a concrete technical problem is found.
- The original assignment document stays in the project folder locally and is not committed (`/*.docx` in `.gitignore`).
- The server-clock ban (Roslyn BannedApiAnalyzers) applies only to Domain and Application, where attendance timestamps are handled. Logging, metrics and other infrastructure in Infrastructure and Api may use the clock.

## Data access and tenancy
- Use specific repositories with meaningful method names, not a generic repository. Their interfaces live in Application and their implementations in Infrastructure. They never return `IQueryable`.
- Add a repository only for a concrete business use case, never one per entity by default.
- Global Query Filters are the only place tenant filtering happens. Repository methods take no `tenantId`. The filter returns nothing when there is no tenant.
- A `SaveChanges` interceptor sets `TenantId` on new rows and rejects writes to another tenant's data.
- Repositories turn SQL error 2601/2627 and `DbUpdateConcurrencyException` into typed application errors.
- One exception: users can't be filtered globally, because login runs before a tenant is known. `EmployeeRepository` filters by tenant explicitly, and tests cover it.
- `AppUser : IdentityUser` lives in Infrastructure, so Domain does not depend on ASP.NET Identity. Repositories return Application read models such as `EmployeeSummary`. Domain holds `Tenant` and `Shift`.
- Repositories, to be confirmed in the Phase 1 plan:
  - `IShiftRepository`: `GetOpenShiftAsync`, `FindByRequestIdAsync`, `Add`, `GetEmployeeShiftsAsync`, `GetTenantReportAsync`.
  - `IEmployeeRepository`: `GetByIdAsync`, `ListAsync`, `EmailExistsAsync`.

## Authentication
- ASP.NET Core Identity with cookie authentication and two roles, Employee and CompanyAdmin. No public registration.
- The cookie is `HttpOnly`, `Secure` and `SameSite=Strict`. The React app is served from the same origin as the API; in development, a dev-server proxy provides this.
- CSRF protection: ASP.NET Core antiforgery. The token is read from a cookie and sent in a request header on every state-changing request, and the API validates it.
- The API returns 401 and 403 instead of redirecting to a login page.

## Current tenant context (no `ITenantRepository`)
- `ITenantRepository` is dropped. Its only use was to read the company's `TimeZoneId`, which does not justify a repository.
- At login, a custom `UserClaimsPrincipalFactory` in Infrastructure adds two claims: `tenant_id` and `tenant_tz`, the tenant's IANA `TimeZoneId`.
- `ICurrentTenant` exposes `TenantId` and `TimeZoneId` from these claims. It feeds the query filters, the `SaveChanges` interceptor, the external time provider and local-time display.
- The `Tenant` entity and table stay, for the foreign key and seed data. Tenants are seeded; managing them is out of scope.
- Known limitation: a change to a tenant's time zone takes effect only after its users log in again. No feature changes the time zone, so this does not happen in practice.

## Time zone
- `TimeZoneId` is stored per tenant. `Europe/Zurich` is not hardcoded; it is the seeded value for the first customer.
- The external time provider is called with the current tenant's `TimeZoneId`. The result is converted to UTC using the offset the provider returns, and stored in UTC.
- Local times for reports and "my shifts" are calculated from the tenant's `TimeZoneId`, including overnight shifts and DST transitions.
- Both providers must accept any IANA zone, and each response is checked against the zone that was requested.

## External time providers
- Primary: **ipgeolocation.io** (changed in Phase 3: TimeAPI.io failed the live check, see phase-3.md). Fallback: **TimeZoneDB**.
- Structure (decided during Phase 1 planning, implemented in Phase 3): one adapter per provider (`IpGeolocationAdapter`, `TimeZoneDbAdapter`) behind a common `ITimeProviderAdapter` interface in Infrastructure, and a separate `FallbackTimeProvider` that implements the Application-facing `IExternalTimeProvider`. Adapters own HTTP, settings and response validation; the fallback component owns ordering, timeouts and failure logging, with no provider-specific code.
- Each call has about a 2-second timeout and one attempt, then the next provider is tried. If both fail, the API returns 503 and changes nothing.
- The server and browser clocks are never used for attendance timestamps.
- The TimeZoneDB key is kept outside Git: user-secrets in development, an environment variable or secret store elsewhere. It is never logged.
- **Before Phase 3 starts**, re-check both providers: that they are up, that they accept any IANA zone and return the current time with its UTC offset, and their usage terms and rate limits. If either fails the check, propose a replacement before implementing.

## Attendance
- One record per shift, stored in UTC.
- Only one `Open` shift per employee, enforced by a filtered unique index on `Status = Open`. It is not on `ClockOut IS NULL`, because `Incomplete` shifts also have no clock-out time.
- Check constraint: `ClockOutUtc >= ClockInUtc`. This catches clock differences between the two providers. A violation returns a retryable error.
- The time source is stored separately for each timestamp: `ClockInSource` and `ClockOutSource`.

## Idempotency
- The client generates the keys. Shift has two nullable columns, `ClockInRequestId` and `ClockOutRequestId`.
- Uniqueness is scoped per tenant, employee and operation:
  - a unique filtered index on `(TenantId, EmployeeId, ClockInRequestId) WHERE ClockInRequestId IS NOT NULL`
  - the same for `ClockOutRequestId`.
- A key that already exists for the other operation returns 422. This rule spans two columns, so it is checked in code, not by an index.
- Order of each clock-in or clock-out request:
  1. Look up the request ID for this employee and operation. If it exists, return the stored result. **A replay succeeds even when both time providers are down.**
  2. Only then call the external time provider.
  3. Write. If a concurrent duplicate wins the race, the unique index rejects the second write; read the result back and return it.
- A request that fails with 503 stores nothing, so the client can safely retry with the same key.

## Concurrency
- `rowversion` and database constraints protect concurrent writes. The time provider is called before the database is touched, so no locks are held during HTTP calls.
- Use a single `SaveChanges` (one implicit transaction) wherever it is enough, including the case of "mark the old shift `Incomplete` and open a new one". Use explicit transactions only where one operation needs more than one `SaveChanges`.

| Race | Outcome |
|---|---|
| Two clock-ins with different keys | The open-shift index stops the second one; 409 |
| Two requests with the same key | The request-ID index stops the second one; read back and return the original result |
| Two concurrent clock-outs | `rowversion` conflict; read back and return the original result, or 409 |

## Clock-in while a shift is open
- The assignment defines no maximum shift duration, so the system adds none. There is no `MaxShiftDuration` setting, no "stale shift" rule and no long-shift warning.
- Clock-in while the employee has an open shift always requires explicit confirmation. The age of the open shift does not matter.
- The confirmation names the shift it applies to: the client sends `closeOpenShiftId`, the ID of the open shift it showed to the employee. If that shift is no longer the open shift (for example, another device closed it or replaced it in the meantime), the request is rejected with a new 409 `ConfirmationRequired` for the current state. A plain boolean flag could close a shift the employee never saw.

| Situation | Response |
|---|---|
| No open shift, user clocks in | A new shift opens |
| Open shift exists, user clocks in without confirmation | 409 `ConfirmationRequired`, with the open shift's ID and its clock-in time in the tenant's time zone; nothing changes |
| Open shift exists, user clocks in with `closeOpenShiftId` matching it | The old shift becomes `Incomplete` with no invented clock-out time, and a new shift opens, in one `SaveChanges` |
| `closeOpenShiftId` does not match the current open shift | 409 `ConfirmationRequired` for the current open shift; nothing changes |
| User clocks out of the open shift, whatever its duration | Allowed; the shift is closed with the external time |

- Two confirmed clock-ins racing for the same open shift: `rowversion` on the old shift lets only one succeed. The other gets 409 `ConfirmationRequired` for the shift that is now open.
- The UI shows the open shift's start time in the confirmation dialog, so an employee who is still working does not close their own shift by mistake.
- Known limitation: a late clock-out can record a very long shift, for example 30 hours. The system does not judge shift length; manual correction is out of scope, so payroll review must handle it.

## Monitoring and health
- Liveness: the process is up. Readiness: checks the database only.
- A time provider being down is reported as `Degraded` and in metrics. It does not make the app unready.
- Structured JSON logs and OpenTelemetry metrics (Phase 6).

## Testing
- Unit tests for business rules. Integration tests against a real SQL Server through Testcontainers, using `WebApplicationFactory`. Tests replace the time provider, so the production build contains no fake code.
- Load tests with k6. During load tests, the provider URLs point to a WireMock container that returns the current time.
- After the load test, a SQL check confirms there are no duplicate open shifts.

## Resolved during the discussion
- **`ITenantRepository`:** removed; replaced by the `tenant_tz` claim on `ICurrentTenant`.
- **Maximum shift duration:** first a global 16-hour `MaxShiftDuration`, then removed, because the assignment defines no such limit and the system should not invent business restrictions. Any open shift requires confirmation before a new clock-in; Clock Out is never restricted by duration.
- **Time zone sent to the external API:** the tenant's `TimeZoneId`, not a hardcoded `Europe/Zurich`.
- **Long-shift warning:** dropped together with `MaxShiftDuration`.
- **Where to implement, authentication, `AppUser` location, TimeZoneDB key, Git setup:** see the sections above.

## Notes on the preserved record
- `00-initial-design-discussion.md` is a verbatim copy of the Claude Chat export (byte-identical to the original).
- The export is incomplete. The original chat's tool calls appear only as "not supported on your current device" placeholders, and the attached assignment document is not included.
- Claude Code deletes transcripts after 30 days by default. Raising `cleanupPeriodDays` in `~/.claude/settings.json` keeps them longer and should be done before Phase 0.
