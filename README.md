# Attendance Management

A multi-tenant clock-in / clock-out system. Companies manage their own employees; every attendance timestamp comes from an external time API in the company's time zone.

> Status: Phase 6 (production readiness: structured logs, metrics, health checks, login rate limiting, CI and a load test). Features are added phase by phase; see [docs/ai-workflow](docs/ai-workflow/).

## Prerequisites
- .NET SDK 10.0.100 or later
- Docker Desktop (for the local SQL Server)
- Node.js 20.15 or later with npm (for the web UI)

## Run locally

1. Create `.env` from the example and set a strong SA password:
   ```powershell
   Copy-Item .env.example .env
   ```
2. Start SQL Server and wait until it is `healthy`:
   ```powershell
   docker compose up -d
   docker compose ps
   ```
3. Give the API its connection string through user-secrets (never committed). Use the same password as in `.env`:
   ```powershell
   dotnet user-secrets set "ConnectionStrings:Attendance" "Server=localhost,14333;Database=Attendance;User Id=sa;Password=<your-password>;TrustServerCertificate=True" --project src/Attendance.Api
   ```
4. Create free accounts at [ipgeolocation.io](https://ipgeolocation.io/) and [TimeZoneDB](https://timezonedb.com/register), then store both API keys in user-secrets (never committed):
   ```powershell
   dotnet user-secrets set "TimeProviders:IpGeolocation:ApiKey" "<ipgeolocation-key>" --project src/Attendance.Api
   dotnet user-secrets set "TimeProviders:TimeZoneDb:ApiKey" "<timezonedb-key>" --project src/Attendance.Api
   ```
   To run with one provider only, set `TimeProviders:FallbackEnabled` to `false` (the fallback then needs no key).
5. Trust the .NET development certificate once (the session cookie is `Secure`, so the API runs on HTTPS):
   ```powershell
   dotnet dev-certs https --trust
   ```
6. Run the API:
   ```powershell
   dotnet run --project src/Attendance.Api --launch-profile https
   ```
   In Development the API creates the database, applies migrations and seeds the demo tenants and users on startup.
   `GET https://localhost:7093/health/live` returns `Healthy`.

If a required setting is missing, the API stops at startup with a message naming the setting.

### Web UI
The React app in `src/Attendance.Web` runs on the same origin as the API (the session cookie is `SameSite=Strict`). Install its dependencies once:
```powershell
npm ci --prefix src/Attendance.Web
```
- **Development** (hot reload): keep the API running and start the dev server, then open `http://localhost:5173`. It proxies `/api` to `https://localhost:7093`.
  ```powershell
  npm run dev --prefix src/Attendance.Web
  ```
- **Served by the API:** build the app into the API's `wwwroot` (not committed), run the API, and open `https://localhost:7093`.
  ```powershell
  npm run build --prefix src/Attendance.Web
  ```

Employees see Clock and My shifts; company admins also see Employees and Report. Times are shown in the company's time zone with the UTC offset (for example `2026-03-29 06:00 UTC+02:00`). If a clock request is not confirmed (network error, 503, page refresh, expired session), the Clock screen shows it with **Retry**, which sends the same request ID so it is never recorded twice, and **Discard**.

### Demo accounts (Development only)
The password for all four is `DevelopmentSeed:DemoPassword` in `src/Attendance.Api/appsettings.Development.json`.

| Company (time zone) | Admin | Employee |
|---|---|---|
| Zurich Demo AG (`Europe/Zurich`) | `admin@zurich.example.com` | `employee@zurich.example.com` |
| New York Demo Inc (`America/New_York`) | `admin@newyork.example.com` | `employee@newyork.example.com` |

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
| `POST /api/attendance/clock-out` | signed in | `{ "requestId" }` → the closed shift |
| `GET /api/attendance/shifts?from=&to=` | signed in | The user's shifts that started on these local dates |
| `GET /api/reports/attendance?from=&to=&employeeId=` | CompanyAdmin | The company's shifts and worked time per employee (closed shifts only) |

`requestId` is a client-generated GUID, one per operation. Sending the same request again returns the stored shift without calling the time provider, even when the providers are down. Times are returned in UTC and in the company's local time with its offset; query dates are local dates, both inclusive, at most 366 days. If no time provider answers, the API returns 503 and stores nothing: retry with the same `requestId`.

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
- [DECISIONS.md](DECISIONS.md): design decisions, alternatives, edge cases, limitations.
- [CLAUDE.md](CLAUDE.md) and [.claude/](.claude/): Claude Code instructions and permissions.
- [docs/ai-workflow/](docs/ai-workflow/): prompts, plans, feedback and corrections from working with Claude Code.
