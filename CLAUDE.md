# CLAUDE.md

Multi-tenant attendance (clock in / clock out) system, built as a home assignment and treated as a production product.
Every Clock In / Clock Out timestamp must come from an external time API, never from the server or browser clock.

Design source of truth: [DECISIONS.md](DECISIONS.md). Working notes: [docs/ai-workflow/](docs/ai-workflow/).

## Stack
.NET 10 (ASP.NET Core, EF Core), SQL Server, React. xUnit v3 on Microsoft.Testing.Platform, Testcontainers, k6. CI: GitHub Actions (`.github/workflows/ci.yml`: build and all tests, no load test).

## Layout and dependency direction
```
src/Attendance.Domain          entities and rules; no dependencies
src/Attendance.Application     use cases, repository interfaces, read models  -> Domain
src/Attendance.Infrastructure  EF Core, Identity (AppUser), repositories, time providers  -> Application, Domain
src/Attendance.Api             controllers, auth/CSRF setup, composition root; serves the built UI from wwwroot  -> Application, Infrastructure
src/Attendance.Web             React + TypeScript UI (Vite); talks to /api only through src/api.ts
tests/Attendance.IntegrationTests  real API in memory (WebApplicationFactory), real SQL Server (Testcontainers)
```
- Domain and Application never reference EF Core, SqlClient or ASP.NET Identity.
- `Program.cs` is the only composition root. Settings are strongly typed and validated at startup; a missing setting must stop the app with a message that names the setting and never prints its value.

## Rules that must not be broken
- **No server clock for attendance.** `DateTime.Now/UtcNow`, `DateTimeOffset.Now/UtcNow` and `TimeProvider.System` are banned in Domain and Application (`src/BannedSymbols.AttendanceClock.txt`, error RS0030). Infrastructure and Api may use the clock for logging, metrics, timeouts and similar, never to produce an attendance timestamp. Administrator corrections (`ShiftCorrectionService`) receive the injected `TimeProvider` for their audit timestamp and the future-date check only; clock-in and clock-out never do. The one exception is the Docker demo: `TimeProviders:Mode=Demo` (`DemoClockTimeProvider`, source `demo-clock`, UI banner) is accepted only in the `Demo` ASP.NET environment, never in Production or Development.
- **Tenancy fails closed.** Global Query Filters are the only tenant filter; with no tenant they match nothing. Repository methods take no `tenantId`. New entities get `TenantId` passed explicitly (`Shift.Open(tenantId, ...)`); the `SaveChanges` interceptor only enforces it, and `TenantId` is a concurrency token so forged detached entities cannot reach another tenant's row. No raw SQL writes outside migrations and tests. The one explicit filter is in `EmployeeRepository`.
- **Repositories:** specific, with meaningful methods, never generic, never returning `IQueryable`. Add one only for a concrete use case.
- **API:** controllers deriving from `ApiControllerBase`. Expected failures are `Result`/`Error` from the Application layer, mapped to problem responses; exceptions only for bugs. Every endpoint requires a session unless `[AllowAnonymous]`; every unsafe method is CSRF-checked by the global `ValidateCsrfTokenFilter`.
- **Identity writes** that must be atomic use one `SaveChanges` (Identity's `AutoSaveChanges = false`), not an explicit transaction around Identity's own saves: that deadlocked under concurrency.
- **Concurrency:** call the time provider before touching the database; rely on unique indexes, check constraints and `rowversion`; one `SaveChanges` per operation, explicit transactions only when needed.
- **Idempotency:** look up the request ID before calling the time provider, so a replay works even when both providers are down. Request IDs live only in `ShiftRequests` (primary key per tenant, employee and request ID, whatever the operation); `Shift.Open` and `Shift.ClockOut` record them, saved in the same `SaveChanges` as the shift.
- **Corrections:** only `Shift.Correct` changes a closed or incomplete shift's times; it records a `ShiftCorrection` (append-only audit, previous values) in the same `SaveChanges`. Concurrency by the `expectedRowVersion` from the report, no request ID.
- No business rules that the assignment does not define (for example, no maximum shift duration).
- Logs and metrics: never log bodies, cookies, credentials or keys; never use `TenantId`/`UserId` as metric tags (log scope only).
- Never commit secrets: `.env`, user-secrets and the time provider API keys stay outside Git. Provider request URLs carry the key: never log a URL, response body or HttpRequestException of a time provider.

## Commands
```powershell
docker compose up -d                 # local SQL Server (needs .env, see .env.example)
dotnet build                         # warnings are errors
dotnet test                          # all tests
dotnet run --project src/Attendance.Api --launch-profile https   # Secure cookies need HTTPS
npm ci --prefix src/Attendance.Web          # web dependencies (exact versions, lock file)
npm run dev --prefix src/Attendance.Web     # http://localhost:5173, proxies /api to the API
npm test --prefix src/Attendance.Web        # Vitest
npm run build --prefix src/Attendance.Web   # type check + build into src/Attendance.Api/wwwroot (not committed)
./tests/load/run-loadtest.ps1               # load test (k6 + WireMock + own SQL Server container), ~6 min; not in CI
docker compose --profile observability up -d   # optional Aspire dashboard for OTLP metrics
docker compose -f docker-compose.demo.yml up --build   # reviewer demo: Docker only, https://localhost:8443, simulated time
```

## Web UI rules
- The backend is the source of truth: re-read attendance state after answers; no polling, no Redux, no router.
- Clock requests: one `crypto.randomUUID()` per logical operation, stored in `sessionStorage` (`attendance.pending.{tenantId}.{userId}.{operation}`) before sending; Retry reuses it, and a clock-out also keeps its `expectedShiftId` (the shift it was started for); never resend automatically; never read another user's entry (`src/pendingOperations.ts`, `src/clockOperation.ts`).
- Show attendance times as the API returns them (company zone, numeric UTC offset); the browser clock is used only to pre-fill date filters.

## Working agreement
- Work in phases. Present the phase plan and wait for approval before implementing.
- After implementing: build, run the tests, check the result end to end, and report. **Never commit without explicit approval.** One commit per approved phase.
- Keep `README.md`, `DECISIONS.md` and `docs/ai-workflow/phases/phase-N.md` current in the same phase as the change.
- Record in the phase notes where Claude was corrected, by the user or by a failing check.
- Do not reopen agreed decisions unless there is a concrete technical problem; then say what it is.
