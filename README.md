# Attendance Management

[![CI](https://github.com/idanharash/AttendanceManagement/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/idanharash/AttendanceManagement/actions/workflows/ci.yml?query=branch%3Amain)

## Quick start with Docker (no other tools needed)
**Prerequisites:** [Docker Desktop](https://www.docker.com/products/docker-desktop/) (or Docker Engine with Compose v2) and Git. No .NET SDK, Node.js, SQL Server, API keys or configuration.

```powershell
git clone https://github.com/idanharash/AttendanceManagement.git
```
```powershell
cd AttendanceManagement
```
```powershell
docker compose -f docker-compose.demo.yml up --build
```
The first run downloads and builds the images (about 3–4 GB, a few minutes). When the log shows `Now listening on: https://[::]:8443`, open **https://localhost:8443**.

- **Certificate warning (expected):** the demo creates its own self-signed certificate for `localhost` on the first run, so the browser warns that the connection is not private. Choose *Advanced* → *Proceed to localhost* (Chrome, Edge) or *Accept the Risk and Continue* (Firefox). The certificate stays on your machine, in a Docker volume.
- **Sign in** with a [demo account](#demo-accounts-development-and-the-docker-demo-only) (password `Demo-Attendance-2026`), for example `admin@zurich.example.com`.
- **Demo mode:** times come from a simulated clock, shown as "Demo Mode — Simulated Time Provider" in the UI and as the time source `demo-clock`. The application itself requires the external time APIs; only this demo stack (the `Demo` environment) may simulate them. To use the real providers instead, set `TIME_PROVIDERS_MODE=External`, `IPGEOLOCATION_API_KEY` and `TIMEZONEDB_API_KEY` (free keys, see [Prerequisites](#prerequisites)) in the shell or in `.env`, and run the same command.
- **What runs:** SQL Server (no port published), a one-shot `init` container (certificate and database migrations), and the API with the UI on `127.0.0.1:8443` only. Data and sign-ins persist across restarts.
- **Stop:** `docker compose -f docker-compose.demo.yml down`. **Reset** (delete the demo data, certificate and sessions): add `-v`.
- If port 8443 is taken, set `DEMO_HTTPS_PORT` (for example `$env:DEMO_HTTPS_PORT = "9443"`) before `up`.

The demo stack is separate from the development setup below: its own containers, database and volumes.

## About
A multi-tenant clock-in / clock-out system. Companies manage their own employees; every attendance timestamp comes from an external time API in the company's time zone.

> Status: complete (Phases 0–8), verified end to end in Phase 8.8. Built and verified phase by phase with Claude Code; see [docs/ai-workflow](docs/ai-workflow/). The system is not production-ready: [DECISIONS.md](DECISIONS.md) section 9 lists what is in the code and what is still missing before paying customers.

**Contents:** [Docker quick start](#quick-start-with-docker-no-other-tools-needed) · [Production readiness](#production-readiness--future-enhancements) · [Development setup](#development-setup-from-a-fresh-clone) · [Demo accounts](#demo-accounts-development-and-the-docker-demo-only) · [Web UI development](#web-ui-development) · [API](#api) · [Health, logs and metrics](#health-logs-and-metrics) · [Database migrations](#database-migrations) · [Tests](#tests) · [Documentation](#documentation)

## Production readiness & future enhancements
The system is **not production-ready**. What is already in the code, what is missing, and what comes next:
- **Production limitations:** [DECISIONS.md section 9, Production readiness](DECISIONS.md#9-production-readiness)
- **Horizontal scaling and load balancing:** [DECISIONS.md section 9a, Running more than one instance](DECISIONS.md#9a-running-more-than-one-instance-phase-86)
- **Future enhancements** (break management, password reset, tenant onboarding): [DECISIONS.md section 10](DECISIONS.md#10-future-enhancements-phase-87-not-implemented)

## Prerequisites
| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10.0.100 or later (`global.json`) | API, tests |
| Docker Desktop | running | Local SQL Server; integration tests (Testcontainers); load test |
| Node.js with npm | 20.x (20.15 or later), or 22 or later | Web UI |
| Free API keys | [ipgeolocation.io](https://ipgeolocation.io/) and [TimeZoneDB](https://timezonedb.com/register) | Every clock-in and clock-out time comes from these providers |

## Development setup (from a fresh clone)
For working on the code. Run every command from the repository root in PowerShell.

1. **Clone** the repository and open its folder:
   ```powershell
   git clone https://github.com/idanharash/AttendanceManagement.git
   ```
   ```powershell
   cd AttendanceManagement
   ```
2. **Database password:** create `.env` (ignored by Git) from the example and replace `<choose-a-strong-password>` with a strong SA password (at least 8 characters with three of: upper case, lower case, digits, symbols). `MSSQL_PORT` is the host port, 14333 by default; change it only if that port is taken.
   ```powershell
   Copy-Item .env.example .env
   ```
3. **Start SQL Server** (Docker) and wait until it is healthy:
   ```powershell
   docker compose up -d --wait
   ```
4. **Connection string** for the API, through user-secrets (never committed). Use the password from `.env` (and its port, if you changed it):
   ```powershell
   dotnet user-secrets set "ConnectionStrings:Attendance" "Server=localhost,14333;Database=Attendance;User Id=sa;Password=<your-password>;TrustServerCertificate=True" --project src/Attendance.Api
   ```
5. **Time provider keys:** create free accounts at [ipgeolocation.io](https://ipgeolocation.io/) (primary) and [TimeZoneDB](https://timezonedb.com/register) (fallback), then store both keys in user-secrets (never committed):
   ```powershell
   dotnet user-secrets set "TimeProviders:IpGeolocation:ApiKey" "<ipgeolocation-key>" --project src/Attendance.Api
   ```
   ```powershell
   dotnet user-secrets set "TimeProviders:TimeZoneDb:ApiKey" "<timezonedb-key>" --project src/Attendance.Api
   ```
   To run with the primary provider only, also set `TimeProviders:FallbackEnabled` to `false`; the fallback then needs no key.
6. **HTTPS certificate:** trust the .NET development certificate once (the session cookie is `Secure`, so the API runs on HTTPS):
   ```powershell
   dotnet dev-certs https --trust
   ```
7. **Build the web UI** into the API's `wwwroot` (not committed):
   ```powershell
   npm ci --prefix src/Attendance.Web
   ```
   ```powershell
   npm run build --prefix src/Attendance.Web
   ```
8. **Run the API**, which also serves the UI:
   ```powershell
   dotnet run --project src/Attendance.Api --launch-profile https
   ```
   In Development the API creates the database, applies the migrations and seeds the demo companies and users on startup. If a required setting is missing, it stops with a message naming the setting (never its value).
9. **Open** `https://localhost:7093` and sign in with a [demo account](#demo-accounts-development-and-the-docker-demo-only). `https://localhost:7093/health/ready` shows the database and time provider status.
10. **Run the tests** (Docker must be running; see [Tests](#tests) for details):
    ```powershell
    dotnet test
    ```
    ```powershell
    npm test --prefix src/Attendance.Web
    ```

To stop SQL Server afterwards: `docker compose down` (add `-v` to delete the database volume as well).

### Demo accounts (Development and the Docker demo only)
All four use the password `Demo-Attendance-2026` (`DevelopmentSeed:DemoPassword` in `appsettings.Development.json` and `appsettings.Demo.json`; demo data only, never seeded in Production).

| Company (time zone) | Admin | Employee |
|---|---|---|
| Zurich Demo AG (`Europe/Zurich`) | `admin@zurich.example.com` | `employee@zurich.example.com` |
| New York Demo Inc (`America/New_York`) | `admin@newyork.example.com` | `employee@newyork.example.com` |

Employees see Clock and My shifts; company admins also see Employees and Report, where **Correct** sets both times of a closed or incomplete shift with a reason (audited; corrected times show the source `admin-correction`). Times are shown in the company's time zone with the UTC offset (for example `2026-03-29 06:00 UTC+02:00`). If a clock request is not confirmed (network error, 503, page refresh, expired session), the Clock screen shows it with **Retry**, which sends the same request ID so it is never recorded twice, and **Discard**.

### Web UI development
The React app in `src/Attendance.Web` must run on the same origin as the API (the session cookie is `SameSite=Strict`). For hot reload, keep the API running, start the Vite dev server and open `http://localhost:5173`; it proxies `/api` to `https://localhost:7093`:
```powershell
npm run dev --prefix src/Attendance.Web
```

## API
All endpoints are under `/api` and need a session, except `GET /api/auth/csrf`, `POST /api/auth/login`, `/health/live` and `/health/ready`.
Every POST must send the CSRF token: call `GET /api/auth/csrf` and send the `XSRF-TOKEN` cookie's value in the `X-XSRF-TOKEN` header. Fetch a new token after login and logout. Errors are RFC 9457 problem responses.

| Endpoint | Role | Purpose |
|---|---|---|
| `GET /api/auth/csrf` | anyone | Issue a CSRF token |
| `POST /api/auth/login` | anyone | `{ "email", "password" }` → session cookie |
| `POST /api/auth/logout` | signed in | End the session |
| `GET /api/auth/me` | signed in | Current user, company and time zone |
| `GET /api/employees` | CompanyAdmin | Users of the admin's company |
| `GET /api/employees/{id}` | CompanyAdmin | One user (404 for other companies) |
| `POST /api/employees` | CompanyAdmin | `{ "email", "fullName", "password" }` → new Employee |
| `POST /api/employees/{id}/deactivate` | CompanyAdmin | Deactivate; ends the user's sessions |
| `GET /api/attendance/current` | signed in | The user's open shift (200) or none (204) |
| `POST /api/attendance/clock-in` | signed in | `{ "requestId", "closeOpenShiftId"? }` → the shift; 409 `confirmation_required` while a shift is open |
| `POST /api/attendance/clock-out` | signed in | `{ "requestId", "expectedShiftId" }` → the closed shift; 409 `shift_changed` if another shift is open |
| `GET /api/attendance/shifts?from=&to=` | signed in | The user's shifts that started on these local dates |
| `GET /api/reports/attendance?from=&to=&employeeId=` | CompanyAdmin | The company's shifts and worked time per employee (closed shifts only) |
| `POST /api/shifts/{id}/correction` | CompanyAdmin | `{ "clockInLocal", "clockOutLocal", "reason", "expectedRowVersion" }` → the closed shift and its new `rowVersion`; local wall times in the company's zone; 409 `shift_changed` if the shift changed since the report was loaded, 409 `shift_overlap` if the times overlap another shift of the employee |
| `GET /api/shifts/{id}/corrections` | CompanyAdmin | The shift's corrections, newest first, with the original values |

`requestId` is a client-generated GUID, one per operation; `expectedShiftId` (required) is the open shift the client showed, so a late retry cannot close a newer shift. Sending the same request again returns the stored shift without calling the time provider, even when the providers are down. Times are returned in UTC and in the company's local time with its offset; query dates are local dates, both inclusive, at most 366 days, between 0001-01-02 and 9999-12-30. If no time provider answers, the API returns 503 and stores nothing: retry with the same `requestId`.

Sign-in is limited to 10 attempts per minute per client IP address; further attempts get 429 with `Retry-After` (see [DECISIONS.md](DECISIONS.md) section 5b for the limits of IP-based limiting).

## Health, logs and metrics
- `GET /health/live`: 200 while the process runs.
- `GET /health/ready`: `database` (unreachable → `Unhealthy`, 503) and `time-providers` (from the latest real clock calls, never a probe call: `unknown`, `healthy` or `failed (...)`; a recent failure → `Degraded`, still 200).
- Logs: JSON lines on the console outside Development, with `TraceId`, and `TenantId`/`UserId` for signed-in requests. No bodies, cookies, passwords or keys.
- Metrics: exported over OTLP only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set. To see them locally in the Aspire dashboard (http://localhost:18888):
```powershell
docker compose --profile observability up -d
```
```powershell
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"; dotnet run --project src/Attendance.Api --launch-profile https
```

## Database migrations
`dotnet-ef` is a local tool:
```powershell
dotnet tool restore
```
Add a migration after changing the model:
```powershell
dotnet ef migrations add <Name> --project src/Attendance.Infrastructure --output-dir Persistence/Migrations
```
Outside Development, migrations are not applied at startup. Generate an idempotent script and run it as a deployment step:
```powershell
dotnet ef migrations script --idempotent --project src/Attendance.Infrastructure --output migrations.sql
```

## Tests
Docker Desktop must be running: integration tests start their own SQL Server container (Testcontainers).
```powershell
dotnet test
```
Web UI tests (Vitest, no browser or API needed) and the type check:
```powershell
npm test --prefix src/Attendance.Web
```
```powershell
npm run typecheck --prefix src/Attendance.Web
```
An opt-in smoke test calls both real time providers with the keys from user-secrets (about 5 requests each):
```powershell
$env:ATTENDANCE_LIVE_TIME_PROVIDERS = "1"; dotnet test --project tests/Attendance.IntegrationTests -- --filter-class "*LiveTimeProviderTests"
```

### Load test
k6 against the real API (Release build) with its own SQL Server container and WireMock in place of both time providers; it needs Docker and nothing else. About 6 minutes; the containers are removed at the end, and the development database is not touched:
```powershell
./tests/load/run-loadtest.ps1
```
Results are written to `tests/load/results` (not committed). The latest report: [docs/load-test/report.md](docs/load-test/report.md). The steady load must keep p95 under 500 ms; the contention bursts check correctness and integrity, and their latency is reported but not enforced (see DECISIONS.md section 5b).

### CI
GitHub Actions ([.github/workflows/ci.yml](.github/workflows/ci.yml)) runs on every push and pull request to `main`: the backend build and all tests (SQL Server through Testcontainers on the runner's Docker), and the web UI's `npm ci`, tests, type check and build. The load test runs only locally.

## Documentation
- [DECISIONS.md](DECISIONS.md): design decisions, alternatives, edge cases, what we chose not to do, known limitations, the production chapter (section 9: what is in the code and what is still missing; 9a: running more than one instance) and future enhancements (section 10).
- [CLAUDE.md](CLAUDE.md) and [.claude/](.claude/): Claude Code instructions and permissions.
- [docs/ai-workflow/](docs/ai-workflow/): the user's prompts, plans, feedback and corrections to Claude, phase by phase.
- [docs/load-test/report.md](docs/load-test/report.md): load test environment, workload and results.
- [docs/delivery-checklist.md](docs/delivery-checklist.md): every assignment requirement and where it is met.
