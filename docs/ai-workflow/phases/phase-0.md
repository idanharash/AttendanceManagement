# Phase 0: design discussion and repository foundation

Phase 0 has two parts: the architecture discussion before any code (2026-12-01), then the repository foundation. The current design is in [DECISIONS.md](../../../DECISIONS.md); this file records how it started and what changed later.

## 1. Initial design discussion (Claude Chat, before any code)
The discussion ran in Claude Chat, with the assignment document attached; implementation then moved to Claude Code in this repository. The user's prompts below are verbatim. Claude's answers are condensed: the export of that chat had lost the tool calls and the attachment, and its full text added nothing beyond the decisions listed here.

### The user's opening prompt (verbatim, 2026-12-01 13:35 UTC)
> Read the attached home assignment.
> Before writing any code, I want us to agree on the architecture and implementation plan.
> Here are my initial architectural decisions:
>
> **Architecture**
> * .NET 10, EF Core, SQL Server, React.
> * Layered Monolith: API, Application, Domain, and Infrastructure.
> * No Microservices, CQRS, MediatR or unnecessary design patterns.
>
> **Multi-Tenancy and Security**
> * Shared database and schema with TenantId.
> * Repositories and Global Query Filters.
> * TenantId must come from the authenticated identity.
> * ASP.NET Core Identity with Employee and CompanyAdmin roles.
> * Validate tenant ownership for both reads and writes.
>
> **Attendance**
> * One record per shift.
> * Multiple shifts per day are allowed, but only one active shift per employee.
> * Enforce this with a filtered unique index.
> * Store timestamps in UTC and configure the company's TimeZoneId.
> * Support overnight shifts and daylight saving time.
> * If an employee forgot to clock out, ask for confirmation before opening a new shift. Mark the previous shift as Incomplete without inventing a Clock Out timestamp.
>
> **Concurrency and Idempotency**
> * Client-generated idempotency keys.
> * Store the keys in the Shift table.
> * Use database constraints and transactions where necessary.
> * Ensure correctness when multiple requests arrive concurrently.
>
> **External Time API**
> * Primary and fallback external time providers.
> * Research and recommend suitable providers.
> * If both fail, return 503 without modifying attendance data.
> * Never use the local server or browser clock for attendance timestamps.
>
> **Testing and Monitoring**
> * Unit tests and integration tests against real SQL Server.
> * Test concurrency, idempotency, tenant isolation, and failure scenarios.
> * Include load tests.
> * Structured logging, metrics and health checks.
>
> **Scope**
> Keep the UI simple. Do not implement payroll, vacations, manual attendance corrections or unrelated features.
>
> **Development process**
> * Divide development into small phases.
> * Present a plan before implementing each phase.
> * Wait for my approval.
> * Implement, test, and report the results.
> * Each approved phase should have its own Git commit.
> * Do not commit without my approval.
>
> Maintain README.md, DECISIONS.md, CLAUDE.md and the .claude directory according to the assignment.
> Preserve our actual prompts, plans, feedback, and corrections under docs/ai-workflow. Explain how we can reliably export and preserve the complete conversation history.
> For now, do not write code.
> Review my decisions, identify potential problems, suggest alternatives where necessary, and present an incremental implementation plan for my approval.
> Keep it simple. Avoid overengineering.

### Claude's review (condensed)
1. Drop repositories and use the `DbContext` directly behind Global Query Filters, plus a `SaveChanges` interceptor for writes. Traps named: login breaks if users are filtered; the filter must fail closed; unique indexes must include `TenantId` where data is tenant-scoped.
2. Idempotency keys in the Shift table need two columns, `ClockInRequestId` and `ClockOutRequestId`, each with a filtered unique index; a key reused for the other operation → 422; a failed (503) request stores nothing, so it can be retried with the same key.
3. "Forgot to clock out" needs a staleness rule: a global `MaxShiftDuration` (16 h). The open-shift index must be on `Status = Open`, not `ClockOut IS NULL`, because Incomplete shifts have no clock-out either.
4. Constraints instead of locks: call the time API before touching the database; unique indexes and `rowversion` decide races.
5. New edge case: clock skew between the two providers can put a clock-out before its clock-in → check constraint `ClockOutUtc >= ClockInUtc`, a retryable error, and the time source stored per timestamp.
6. Readiness checks the database only; a provider outage is reported as Degraded and in metrics.
7. Providers: TimeAPI.io (primary, no key) and TimeZoneDB (fallback, free key, non-commercial, 1 request/second). Rejected: WorldTimeAPI (poor availability) and Google Time Zone API (returns an offset, not the current time). Rejected "fetch once, then add elapsed time": it bends the no-server-clock rule.
8. Tests: Testcontainers SQL Server; k6 with WireMock standing in for the providers; a SQL check after the load test.
9. Implement in Claude Code on the user's machine. Conversation history: raise `cleanupPeriodDays`, export per phase, never commit raw transcripts, commit curated notes (prompts, plans, feedback, corrections).
10. A phased plan with dates and four open questions: where to implement, cookies or bearer tokens, the stale-shift threshold, the fallback provider.

### The user's follow-up prompts (verbatim)
13:46 UTC:
> Do not divide the implementation plan by days or assign dates to individual phases.
> I want to progress based on completed milestones, not a calendar.
> Once a phase is implemented, tested, reviewed, approved, and committed, we can immediately proceed to the next phase.
> My goal is to have a complete, working system as early as possible, leaving enough room for code review, improvements, and interview preparation.
> Please update the implementation plan accordingly.
> Do not start implementation yet. I still need to review your architectural suggestions.

Claude's answer: the same phases without dates, grouped into milestones (A foundation: 0–2; B working system: 3–5; C production readiness and documentation: 6–7), each phase passing one gate: plan approved → implemented → tests → end-to-end check → user review → commit with approval → notes saved.

13:52 UTC:
> I prefer to keep the Repository layer.
> I want to centralize database queries, joins and persistence operations rather than expose EF Core directly to the business logic.
> Use specific repositories with meaningful methods, not a generic repository.
> Global Query Filters should remain responsible for automatic tenant filtering. Do not duplicate the filtering logic in every repository method.
> I agree with using a SaveChanges interceptor to enforce tenant isolation on writes.

Claude agreed: specific repositories keep EF Core and SqlClient out of the Application layer, a cleaner dependency direction than its own `IAppDbContext` suggestion. Interfaces in Application, implementations in Infrastructure, no `IQueryable`, no `tenantId` parameters, one `SaveChanges` per operation; repositories translate SQL errors 2601/2627 and concurrency exceptions into typed errors; `EmployeeRepository` is the one explicit tenant filter (users cannot be globally filtered, because login runs before a tenant is known).

## 2. The design agreed before Phase 0, and what changed later
Agreed in Claude Code on 2026-12-01 after re-reading the assignment, with the user's answers to the four questions: implement in Claude Code locally; cookie authentication (`HttpOnly`, `Secure`, `SameSite=Strict`, same origin, antiforgery token in a header, 401/403 instead of redirects); fallback TimeZoneDB with its key outside Git; the user creates the private GitHub repository and gives the reviewer access.

Decisions that held unchanged (current wording in DECISIONS.md): layered monolith with four projects; shared schema with `TenantId`; specific repositories; Global Query Filters as the only tenant filter, failing closed; `SaveChanges` interceptor; `AppUser` in Infrastructure so Domain has no Identity dependency; tenant `TimeZoneId` per company (Europe/Zurich is the seeded first customer, not hard-coded); UTC storage with local times computed from the zone; one `Open` shift per employee by a filtered unique index on `Status`; two request-ID columns, unique per tenant, employee and operation; the request-ID lookup before the provider call, so a replay works with both providers down; `ClockOutUtc >= ClockInUtc` and the time source per timestamp; the provider called before the database; one attempt per provider with a ~2 s timeout, both failing → 503 and no change; Testcontainers and k6 with WireMock.

| Initial decision | Changed | By whom and why | Now |
|---|---|---|---|
| No repositories, `DbContext` behind an `IAppDbContext` (Claude's proposal) | Before Phase 0 | User: keep specific repositories to keep EF Core out of the business logic | DECISIONS §1–2 |
| `ITenantRepository` to read the company's time zone | Before Phase 0 | Claude, agreed: one value does not justify a repository; `tenant_id` and `tenant_tz` claims at login, exposed by `ICurrentTenant` | DECISIONS §2 |
| `MaxShiftDuration` (16 h) decides when an open shift is stale; clock-out of an older shift rejected | Before Phase 0 | User: the assignment defines no maximum duration, so the system must not invent one. Every open shift needs confirmation before a new clock-in; clock-out is never restricted | DECISIONS §5, §8 |
| Confirmation as a boolean flag | Before Phase 0 | Claude's refinement, approved by the user: `closeOpenShiftId`, so a confirmation can only close the shift the employee was shown | DECISIONS §5 |
| Server-clock ban everywhere | Before Phase 0 | User: only attendance timestamps; the analyzer applies to Domain and Application, not to logging or metrics | CLAUDE.md, DECISIONS §4 |
| Primary provider TimeAPI.io | Phase 3 | The live check failed (4–10 s first byte, 5 of 11 calls 502, no terms); replaced by ipgeolocation.io | phase-3.md, DECISIONS §4 |
| Explicit transaction where one operation writes more than once (Identity user + role) | Phase 2 | The concurrency test showed the explicit transaction deadlocked; one `SaveChanges` with Identity's auto-save off | phase-2.md, CLAUDE.md |
| Two requests with the same key: "the index rejects the second; return the original" | Phase 4 | Unchanged for one operation; the cross-operation race (one ID used for clock-in and clock-out at the same moment) cannot be caught by per-column indexes. User decision: documented as an accepted limitation, no migration | phase-4.md, DECISIONS §8 |
| Idempotency keys in two `Shifts` columns (user's Phase 0 prompt) | Phase 8.2 | User's review: enforce cross-operation uniqueness in the database; after comparing both options the user chose to remove the columns so `ShiftRequests` is the single source of request IDs | DECISIONS §5, phase-8.md |
| Readiness checks the database only; providers reported in metrics | Phase 6 | User: readiness also reports the providers from real calls (`unknown`/`healthy`/`failed`), Degraded with HTTP 200, never Unhealthy, and without spending provider quota | phase-6.md, DECISIONS §5b |
| Export each session into `docs/ai-workflow/sessions/` | Phase 0–7 | The curated phase notes became the record; raw transcripts and full exports are not committed (they are unencrypted and may contain anything a tool read). In Phase 7 the two standalone design files were merged into this file | [README](../README.md) |

## 3. Repository foundation

Goal: a clean, configured skeleton that builds, starts, and stops with a clear message when a setting is missing. No domain logic, database access or UI.

### Approved plan (summary)
1. Git on `main`; `.gitignore` and `.gitattributes`.
2. Solution: Domain, Application, Infrastructure, Api, IntegrationTests; `global.json`, `Directory.Build.props` (warnings as errors), `Directory.Packages.props` (central versions).
3. Typed, startup-validated settings; `ValidateOnBuild`; only `ConnectionStrings:Attendance` (empty in `appsettings.json`, value in user-secrets); `GET /health/live`.
4. `docker-compose.yml` with SQL Server 2022 and a health check; password in `.env` (ignored), `.env.example` committed.
5. Server-clock guard with Roslyn BannedApiAnalyzers.
6. `CLAUDE.md`, `.claude/settings.json`, `README.md`, `DECISIONS.md`, this folder.
7. Integration tests: app starts and liveness is 200; a missing connection string stops startup and names the setting.

### User feedback and changes before approval
- Removed `MaxShiftDuration` from the design entirely (see the table above).
- Approved Claude's refinement: the confirmation carries `closeOpenShiftId` rather than a boolean.
- The server-clock ban must apply only to attendance timestamps, not to logging, metrics or other infrastructure. Result: the analyzer is enabled in Domain and Application only.
- The original assignment document stays local and is not committed (`/*.docx` in `.gitignore`).

### Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The banned-symbols file was named `AttendanceClock.BannedSymbols.txt` and linked as `BannedSymbols.txt`. The analyzer matches the real file name, so nothing was banned and the build stayed green. | A probe file using `DateTime.UtcNow` built without errors | Renamed to `BannedSymbols.AttendanceClock.txt`; the probe now fails with RS0030 in Domain and Application and builds in Infrastructure |
| The xUnit template used VSTest, which the .NET 10 SDK no longer supports for Microsoft.Testing.Platform projects. | `dotnet test` failed | Opted in to Microsoft.Testing.Platform in `global.json`; removed `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` |

### Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors (warnings are errors) |
| `dotnet test` | 4/4 passed: liveness 200; startup stops for a missing, empty and whitespace connection string, naming `ConnectionStrings:Attendance` |
| Server-clock probe (`DateTime.UtcNow`) | RS0030 error in Domain and Application; allowed in Infrastructure |
| `dotnet run` without a connection string | Stops with `OptionsValidationException`: `ConnectionStrings:Attendance is required.` |
| `dotnet run` with a connection string, `GET /health/live` | `Healthy`, HTTP 200 |
| `docker compose config` | Valid; without `MSSQL_SA_PASSWORD` it stops with a message pointing to `.env.example` |
| `docker compose up -d` reaching `healthy` | Healthy after about 20 s, on `localhost:14333` (run after the user started Docker Desktop and created `.env`) |
| Files Git would add | No secrets; `.env`, `bin/`, `obj/` and the assignment `.docx` are ignored |
