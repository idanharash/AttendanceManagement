# Delivery checklist

Every requirement of the home assignment, where it is met, and what proves it. Checked in Phase 7 against the code and the tests, not only against the documentation ([phase-7.md](ai-workflow/phases/phase-7.md)).

## The system
| Requirement (assignment) | Where | Proof |
|---|---|---|
| Employees clock in and out of shifts | `AttendanceService`, `AttendanceController`, Clock screen | `AttendanceTests`, `ShiftTests`; clean-clone run (Phase 7) |
| Treated as a production product | DECISIONS §1–6, §9 | Startup validation, tenant isolation, idempotency, logs, metrics, health, CI; §9 lists what production still needs |
| Sold as a service to companies; each company manages its own employees | Shared schema with `TenantId`; query filters, `SaveChanges` interceptor, composite foreign key; employee management for company admins | `TenantIsolationTests`, `EmployeeTests`, `AttendanceReportTests` (admins of the same tenant only) |
| First customer in Zurich | Tenant `TimeZoneId`, seeded `Europe/Zurich` (a second demo tenant in `America/New_York`) | `LocalTimeTests`, DST tests in `AttendanceReportTests` |
| Salaries will be calculated from the stored data (payroll not implemented) | One row per shift in UTC, both time sources, `Incomplete` without an invented clock-out, company report with worked time of closed shifts | `ShiftConstraintTests`, `AttendanceReportTests`; payroll out of scope (DECISIONS §7) |
| ASP.NET Core backend, SQL Server, React frontend; a simple UI, the emphasis on the backend | .NET 10 API, SQL Server 2022, React 19 UI with four screens | Build and tests in CI |
| Every Clock In / Clock Out time from an external API for Europe/Zurich; never the browser or server clock | ipgeolocation.io with TimeZoneDB as fallback, called with the tenant's zone; server clock banned at compile time in Domain and Application; both providers down → 503, nothing written | `AttendanceTests` (time and source stored), `FallbackTimeProviderTests`, `ProviderAdapterTests`, RS0030 analyzer; live provider tests (opt-in); clean-clone run with the real providers |
| Built with Claude Code throughout | The whole repository | [ai-workflow](ai-workflow/README.md) |

## Deliverables
| Deliverable | Where | Status |
|---|---|---|
| GitHub repository with the full commit history | One commit per phase (0–7), small commits per item in Phase 8 | The user pushes `main` to a private repository |
| Reviewer access to the repository | GitHub settings | The user grants access to the reviewer named in the assignment |
| README with local run instructions, including the database | [README.md](../README.md) | Followed from a clean clone in Phase 7; the Docker quick start (Phase 8.4) run from a clean Docker state |
| DECISIONS.md: main decisions, alternatives considered, edge cases and their handling, what we chose not to do, known limitations | [DECISIONS.md](../DECISIONS.md) §1–8 | Done |
| Short production chapter: what is missing for paying customers, and what of it is already in the code | [DECISIONS.md](../DECISIONS.md) §9, §9a (more than one instance), §10 (future enhancements) | Done; it does not claim production readiness |
| Claude Code artifacts: CLAUDE.md, `.claude/`, work plans, where Claude helped and where it had to be corrected | [CLAUDE.md](../CLAUDE.md), [.claude/settings.json](../.claude/settings.json), [ai-workflow](ai-workflow/README.md) (plans, the user's feedback and a corrections table per phase) | Done |

## The user's own requirements (Phase 0 prompt)
| Requirement | Proof |
|---|---|
| Layered monolith, no microservices, CQRS or MediatR | Four projects; dependency direction in CLAUDE.md |
| Specific repositories with Global Query Filters; tenant from the authenticated identity; ownership checked for reads and writes | `TenantIsolationTests` (reads, bulk writes, forged and detached entities), `EmployeeTests` |
| Identity with Employee and CompanyAdmin roles | `AuthTests` (`An_employee_cannot_use_admin_endpoints`) |
| One record per shift, one open shift per employee by a filtered unique index | `ShiftConstraintTests` |
| UTC storage, company time zone, overnight shifts and DST | `LocalTimeTests`, `AttendanceReportTests` (overnight shift across a DST change) |
| Forgotten clock-out: confirmation, previous shift `Incomplete`, no invented clock-out | `AttendanceTests` (confirmation tests), `ShiftTests` |
| Client idempotency keys (stored in the Shift table until Phase 8.2, now in `ShiftRequests`); correctness under concurrency | `AttendanceTests` (replay, scoping, reuse), `AttendanceConcurrencyTests`, `CrossOperationRequestIdTests`, `ShiftRequestsMigrationTests`, load test integrity checks |
| Primary and fallback provider; both fail → 503 without changing data | `FallbackTimeProviderTests`, `AttendanceTests` (`When_no_time_is_available_nothing_is_written...`), `HealthTests` (provider outage) |
| Unit and integration tests against real SQL Server; concurrency, idempotency, tenant isolation, failures | 312 .NET tests (310 run, 2 live provider tests opt-in; Testcontainers SQL Server) and 52 Vitest tests (Phase 8.8) |
| Load tests | [load-test report](load-test/report.md) |
| Structured logging, metrics, health checks | `ObservabilityTests`, `HealthTests`, DECISIONS §5b |
| Simple UI; no payroll or vacations; manual corrections only by company admins, audited (added in Phase 8.3 at the user's request) | DECISIONS §5a, §5c, §7; `ShiftCorrectionTests` |
| Phased work, plan and approval before each phase, one commit per approved phase | Git history; [ai-workflow](ai-workflow/README.md) |

## Final checks (Phase 7, repeated in Phase 8.8)
| Check | Result |
|---|---|
| Clean clone, following the README | Passed; see [phase-7.md](ai-workflow/phases/phase-7.md) |
| Docker-only demo: build, start, sign in, clock in and out, replays, an incomplete shift, reports, corrections, restart | Passed from a clean Docker state in Phase 8.4 and again in Phase 8.8 (23 API checks, UI screenshots); see [phase-8.md](ai-workflow/phases/phase-8.md) |
| Secret scan of the whole Git history and the working tree | No real secret found (patterns, gitleaks, and the user's check of the real keys and passwords); see phase-7.md |
| Independent review before the push | 3 defects found and fixed with regression tests, mutation checks, an end-to-end run and a load-test re-run; see phase-7.md |
| CI on GitHub Actions after the push | Green for the latest pushed commit, `450ff64` (Phase 8.4); the README badge shows passing. The Phase 8.5–8.8 commits are checked after the user's final push |
| Release build and full suites (Phase 8.8) | `dotnet build -c Release` 0 warnings; 312 .NET tests: 310 passed, 2 skipped (opt-in), 0 failed; Vitest 52 passed; type check and web build clean |
