# Attendance system architecture plan

Exported from Claude Chat. The visible user and assistant message text is preserved below in export order. Internal tool traces and the original document attachment are not included.

## User — 2026-12-01T13:35:29.137942Z

Read the attached home assignment.
Before writing any code, I want us to agree on the architecture and implementation plan.
Here are my initial architectural decisions:
Architecture

* .NET 10, EF Core, SQL Server, React.
* Layered Monolith: API, Application, Domain, and Infrastructure.
* No Microservices, CQRS, MediatR or unnecessary design patterns.

Multi-Tenancy and Security

* Shared database and schema with TenantId.
* Repositories and Global Query Filters.
* TenantId must come from the authenticated identity.
* ASP.NET Core Identity with Employee and CompanyAdmin roles.
* Validate tenant ownership for both reads and writes.

Attendance

* One record per shift.
* Multiple shifts per day are allowed, but only one active shift per employee.
* Enforce this with a filtered unique index.
* Store timestamps in UTC and configure the company's TimeZoneId.
* Support overnight shifts and daylight saving time.
* If an employee forgot to clock out, ask for confirmation before opening a new shift. Mark the previous shift as Incomplete without inventing a Clock Out timestamp.

Concurrency and Idempotency

* Client-generated idempotency keys.
* Store the keys in the Shift table.
* Use database constraints and transactions where necessary.
* Ensure correctness when multiple requests arrive concurrently.

External Time API

* Primary and fallback external time providers.
* Research and recommend suitable providers.
* If both fail, return 503 without modifying attendance data.
* Never use the local server or browser clock for attendance timestamps.

Testing and Monitoring

* Unit tests and integration tests against real SQL Server.
* Test concurrency, idempotency, tenant isolation, and failure scenarios.
* Include load tests.
* Structured logging, metrics and health checks.

Scope
Keep the UI simple. Do not implement payroll, vacations, manual attendance corrections or unrelated features.
Development process

* Divide development into small phases.
* Present a plan before implementing each phase.
* Wait for my approval.
* Implement, test, and report the results.
* Each approved phase should have its own Git commit.
* Do not commit without my approval.

Maintain README.md, DECISIONS.md, CLAUDE.md and the .claude directory according to the assignment.
Preserve our actual prompts, plans, feedback, and corrections under docs/ai-workflow. Explain how we can reliably export and preserve the complete conversation history.
For now, do not write code.
Review my decisions, identify potential problems, suggest alternatives where necessary, and present an incremental implementation plan for my approval.
Keep it simple. Avoid overengineering.

---

## Claude — 2026-12-01T13:37:37.789983Z

I'll read the assignment and your engineering preferences, then review your decisions and propose a phased plan.
```
This block is not supported on your current device yet.
```

```
This block is not supported on your current device yet.
```



```
This block is not supported on your current device yet.
```

```
This block is not supported on your current device yet.
```

```
This block is not supported on your current device yet.
```




```
This block is not supported on your current device yet.
```

I've read the assignment. Two things in it shape the plan. The deadline is **Sunday 6/12 at 10:00**, so about 4.5 working days. And they will review your Claude Code artifacts (CLAUDE.md, `.claude/`, plans, and where you had to correct the tool) as closely as the code.

Most of your decisions hold up. Below are the ones I'd change, the gaps I found, and a phased plan for your approval.

## Decisions I'd change

**1. Drop repositories and keep Global Query Filters.** EF Core's `DbContext` already acts as a repository and unit of work. Putting repositories on top of global filters gives you two tenant mechanisms to keep in sync. Instead I'd use:
- Global query filters on tenant-owned data (Shift).
- A `SaveChanges` interceptor that sets `TenantId` from the current identity on insert, and rejects any modified entity whose `TenantId` doesn't match.
- Application services that use the DbContext directly, through a small `IAppDbContext` interface.

Three traps to handle:
- **Login breaks if the Users table is filtered.** At login nobody is authenticated yet, so a filter on users hides every user. I'd leave `AppUser` unfiltered and scope employee queries explicitly in one service, with tests covering it.
- **The filter must fail closed.** When there is no tenant in context, it should match nothing. Writing it as `currentTenant == null || ...` would expose every tenant's data.
- **Unique indexes must include `TenantId`** where the data is tenant-scoped. Login email can be globally unique; that's simpler, and I'd document it.

**2. Idempotency keys in the Shift table work, but you need two columns.** A shift has two operations, so it needs `ClockInRequestId` and `ClockOutRequestId`. Each gets a unique filtered index (`WHERE NOT NULL`). A side benefit of this design: a request that fails with 503 stores nothing, so the client can safely retry with the same key. If a key is reused for a different operation, return 422.

**3. "Forgot to clock out" needs a rule for what counts as stale.** I'd add a single config setting, `MaxShiftDuration` (say 16h). Behaviour:

| Situation | Response |
|---|---|
| Open shift younger than the limit, user clocks in | 409 "already clocked in" |
| Open shift older than the limit, user clocks in, no confirmation | 409 `ConfirmationRequired`, nothing changes |
| Same, with `closePreviousAsIncomplete=true` | Old shift marked `Incomplete`, new shift opened, in one `SaveChanges` (which is already a transaction) |
| User clocks out of a shift older than the limit | Rejected; otherwise it would record a 30-hour shift |

The filtered unique index then has to be on `Status = Open`, not on `ClockOut IS NULL`, because Incomplete shifts also have no clock-out time.

**4. Constraints instead of explicit transactions and locks.** Order of each request:
1. Call the external time API **before** touching the database. Never hold locks during an HTTP call.
2. Write.
3. Let constraints decide races:
   - Two clock-ins with different keys: the open-shift index stops the second one, so return 409.
   - Two requests with the same key: the key index stops the second one, so re-read and return the original result.
   - Two concurrent clock-outs: a `rowversion` column catches it, so re-read and either return the original result or 409.

You only need explicit transactions where one request writes more than once, and that never happens here.

**5. A new edge case: clock skew between the two time providers.** If the primary records the clock-in and the fallback records the clock-out a few seconds behind, the clock-out can come out earlier than the clock-in. I'd add a database check constraint `ClockOutUtc >= ClockInUtc` and return a retryable error when it fails. I'd also store a `TimeSource` column on each timestamp. It costs nothing and helps with payroll audits.

**6. Readiness health check covers the database only.** If a third-party time API being down made the app "unready", the orchestrator would take the whole app out of rotation. Report provider failures as `Degraded` and in metrics instead.

## External time providers

- **Primary: TimeAPI.io** (`/api/time/current/zone?timeZone=Europe/Zurich`). No signup or API key, and it is entirely free. It is run by a single independent publisher with no SLA.
- **Fallback: TimeZoneDB.** It needs a free key. The free tier is for personal and non-commercial use, limited to one request per second; commercial use requires the premium plan. That limit belongs in the production chapter.
- **Not WorldTimeAPI.** Its status page once showed it up for only 15.48% of a month, and its FAQ says the project runs at a loss and may be shut down.
- **Not Google Time Zone API.** It returns a zone's offset for a timestamp you send it, not the current time, so it can't serve as a clock.

How I'd call them:
- Each provider gets a short timeout (about 2 seconds) and one attempt, then the next provider is tried. If both fail, return 503.
- Responses are validated: the zone must be correct and the value must parse.
- We store UTC, and convert to local time only for display, using .NET's built-in IANA zone support.

I considered "fetch once, then add elapsed time from a monotonic counter". It would avoid rate limits, but it bends the "no server clock" rule, so I'd reject it and explain why in DECISIONS.md.

## Testing and load tests

- **Integration tests:** Testcontainers with real SQL Server. Tests replace the time provider through `WebApplicationFactory`, so there's no fake code in the production build.
- **Load tests:** k6 against the app, with the provider URLs pointed at a WireMock container from docker-compose. WireMock's templating can return the current Zurich time with no code on our side. Load tests can't hit the real providers because of the 1 request/second limit.
- **What the load test checks:** after the run, a SQL query confirms there are no duplicate open shifts.

## One practical issue: where the code gets built

This chat can't build the project: package installs are blocked here, and there's no SQL Server or Docker. The assignment also says to use Claude Code throughout. I recommend running the implementation phases in **Claude Code on your machine, inside the repo**. This review becomes the first entry in `docs/ai-workflow/`.

**Preserving the conversation history reliably:**
- **Raise transcript retention first.** Claude Code stores each session as plaintext JSONL under `~/.claude/projects/<encoded-cwd>/` and deletes them after 30 days unless `cleanupPeriodDays` is set higher. Set it in your **user** settings (`~/.claude/settings.json`), not the project's. There's an open bug where a project-level value controls the machine-wide sweep.
- **Export after each phase.** `/export <file>` writes the current conversation to a file. Run it into `docs/ai-workflow/sessions/phase-N.md`.
- **Keep the raw JSONL out of git.** Back it up privately instead. Transcripts are not encrypted, and any credential a tool reads ends up in them.
- **Curate what you commit.** Per phase: the prompt, the plan, your feedback, and a short "corrections" log of where Claude got something wrong. That log is what the reviewers asked to see.
- **This chat:** save it manually now (copy the text, or use the account data export in Settings).

## Implementation plan (one commit per phase)

| # | Phase | Main tests | Target |
|---|---|---|---|
| 0 | Repo setup, 4-project solution, docker-compose SQL Server, settings checked at startup, CLAUDE.md, `.claude/settings.json`, empty README/DECISIONS, ai-workflow folder with this review | Build passes, app starts | Tue |
| 1 | Domain and persistence: Tenant, AppUser, Shift; tenant filters and interceptor; indexes, check constraint, rowversion; migrations; seed 2 tenants | Test harness on real SQL Server; tenant isolation for reads and writes | Tue–Wed |
| 2 | Auth: Identity with cookies, no public registration; login/logout/me; roles; tenant claim; admin creates, lists and deactivates employees | Cross-tenant requests return 404; role checks; deactivated users blocked | Wed |
| 3 | Time providers: two HTTP clients, fallback, validation, timeouts, 503, logs and metrics | Primary fails then fallback used; both fail gives 503 with no data written; bad response rejected | Wed–Thu |
| 4 | Attendance: clock in/out, stale shift plus confirmation, idempotency, race handling; my shifts; admin report in company time zone | Parallel clock-ins; replayed keys; overnight and DST-night durations; skew case | Thu |
| 5 | React UI: login, clock button with status, confirmation dialog, my shifts, admin pages | Manual end-to-end run | Fri |
| 6 | Monitoring and load tests: JSON logs, OpenTelemetry metrics, live/ready checks; k6 with WireMock | Load report plus duplicate-shift check | Fri |
| 7 | Docs: README, DECISIONS, production chapter, ai-workflow cleanup; final end-to-end check | Clean clone runs from README | Sat (buffer) |

**What I need you to confirm before Phase 0:**
1. **Implementation location:** in Claude Code on your machine (my recommendation)?
2. **Authentication:** cookies with the frontend on the same origin, or bearer tokens? I recommend cookies with SameSite=Strict, which is simpler and safer for a single-page app. Integration tests handle cookies fine.
3. **Stale-shift threshold:** one global `MaxShiftDuration` setting of 16h, or a per-company value?
4. **Fallback provider:** TimeZoneDB, which needs you to register a free key that we'd keep in user-secrets, never committed?

Once you approve these and the changes above, I'll write the detailed Phase 0 plan.

---

## User — 2026-12-01T13:46:01.345641Z

Do not divide the implementation plan by days or assign dates to individual phases.
I want to progress based on completed milestones, not a calendar.
Once a phase is implemented, tested, reviewed, approved, and committed, we can immediately proceed to the next phase.
My goal is to have a complete, working system as early as possible, leaving enough room for code review, improvements, and interview preparation.
Please update the implementation plan accordingly.
Do not start implementation yet. I still need to review your architectural suggestions.

---

## Claude — 2026-12-01T13:46:14.286915Z

Here's the updated plan. The phases have no dates now; each one ends at a completion gate, and the next starts as soon as the previous one is committed.

**The gate for every phase:** plan approved → implemented → tests pass → end-to-end check → you review → you approve the commit → the phase's AI workflow notes are exported to `docs/ai-workflow/`.

To get a complete working system as early as possible, the phases fall into three milestones. All the core features are done at Milestone B. Everything after that hardens and documents a system that already works, which leaves the remaining time for code review, improvements and interview preparation.

### Milestone A: Foundation

| # | Phase | Done when |
|---|---|---|
| 0 | Repo setup: 4-project solution, docker-compose SQL Server, settings checked at startup, CLAUDE.md, `.claude/settings.json`, empty README and DECISIONS, ai-workflow folder with this review | Clean clone builds; app starts; a missing setting stops startup with a clear message |
| 1 | Domain and persistence: Tenant, AppUser, Shift; tenant filters and `SaveChanges` interceptor; indexes, check constraint, rowversion; migrations; seed 2 tenants | Integration tests run on real SQL Server; tenant isolation tests pass for reads and writes |
| 2 | Auth and tenancy: Identity login/logout/me, roles, tenant claim; admin creates, lists and deactivates employees | Cross-tenant requests return 404; role checks and deactivated-user tests pass |

### Milestone B: Working system (all core features done)

| # | Phase | Done when |
|---|---|---|
| 3 | External time: TimeAPI.io as primary, TimeZoneDB as fallback, validation, timeouts, 503, logs and metrics | Tests pass for: fallback is used when the primary fails; both fail gives 503 with no data written; a bad response is rejected |
| 4 | Attendance: clock in/out, stale shift with confirmation, idempotency, race handling; my shifts; admin report in company time zone | Tests pass for: concurrent clock-ins, replayed keys, overnight and DST-night shifts, and the clock-skew case |
| 5 | React UI: login, clock button with status, confirmation dialog, my shifts, admin pages | Manual end-to-end run: an employee and an admin from two tenants complete the full flow from a clean database |

### Milestone C: Production readiness and submission

| # | Phase | Done when |
|---|---|---|
| 6 | Monitoring and load tests: JSON logs, OpenTelemetry metrics, live/ready health checks; k6 with WireMock | Load report committed; a check after the run finds no duplicate open shifts |
| 7 | Docs: README, DECISIONS, production chapter, ai-workflow cleanup | A fresh clone runs by following the README alone; every item the assignment asks for is present |

Phases 6 and 7 add no features. If time gets tight, they can be shortened without leaving any part of the system unfinished.

I won't start anything until you've reviewed the architectural suggestions and answered the four open questions from my previous message: where implementation runs, cookies or bearer tokens, the stale-shift threshold, and the fallback provider.

---

## User — 2026-12-01T13:52:53.446002Z

I prefer to keep the Repository layer.
I want to centralize database queries, joins and persistence operations rather than expose EF Core directly to the business logic.
Use specific repositories with meaningful methods, not a generic repository.
Global Query Filters should remain responsible for automatic tenant filtering. Do not duplicate the filtering logic in every repository method.
I agree with using a SaveChanges interceptor to enforce tenant isolation on writes.

---

## Claude — 2026-12-01T13:53:06.836598Z

Agreed. Specific repositories have one real advantage here: the Application layer won't reference EF Core or SqlClient at all, so the dependency direction is cleaner than my `IAppDbContext` suggestion.

### How it fits together

- **Interfaces in Application, implementations in Infrastructure.** Repositories return domain entities or read models, never `IQueryable`.
- **One `IUnitOfWork.SaveChangesAsync()`.** Repositories stage changes and the application service commits once. This keeps "mark the old shift Incomplete and open a new one" atomic in a single `SaveChanges`.
- **Tenant filtering stays in the Global Query Filters only.** Repository methods take no `tenantId` parameter, so a caller can't pass the wrong one. The interceptor sets `TenantId` on insert and rejects mismatched writes, as you approved.
- **The repository translates database errors.** SQL unique-index violations (errors 2601/2627) and `DbUpdateConcurrencyException` are caught in Infrastructure and rethrown as typed application errors: `OpenShiftAlreadyExists`, `DuplicateRequestId`, `ConcurrencyConflict`. The services then decide between "replay the original result" and 409 without knowing about EF. If this translation leaked into the services, the Application layer would depend on EF again.

### One exception to "filters only"

Users can't be globally filtered, because login runs before any tenant is known. So `EmployeeRepository` is the single place that filters by tenant explicitly, and integration tests cover it. Account creation and passwords go through Identity's `UserManager`; the repository handles queries only. I'll note this exception in DECISIONS.md.

### Initial repository methods

These are a starting point; I'd confirm them in the Phase 1 plan.

- **`IShiftRepository`**
  - `GetOpenShiftAsync(employeeId)`
  - `FindByRequestIdAsync(requestId)`
  - `Add(shift)`
  - `GetEmployeeShiftsAsync(employeeId, fromUtc, toUtc)`
  - `GetTenantReportAsync(fromUtc, toUtc)`: a projection with the employee name join
- **`IEmployeeRepository`**
  - `GetByIdAsync(id)`
  - `ListAsync()`
  - `EmailExistsAsync(email)`
- **`ITenantRepository`**
  - `GetCurrentAsync()`: used for the company's `TimeZoneId`

I'll add this to the architecture decisions for Phase 0. The four open questions from before are still waiting for your answer: where implementation runs, cookies or bearer tokens, the stale-shift threshold, and the fallback provider.
