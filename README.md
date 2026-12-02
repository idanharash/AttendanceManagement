# Attendance Management

A multi-tenant clock-in / clock-out system. Companies manage their own employees; every attendance timestamp comes from an external time API in the company's time zone.

> Status: Phase 4 (clock in and out, my shifts, company report; the React UI follows in Phase 5). Features are added phase by phase; see [docs/ai-workflow](docs/ai-workflow/).

## Prerequisites
- .NET SDK 10.0.100 or later
- Docker Desktop (for the local SQL Server)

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

### Demo accounts (Development only)
The password for all four is `DevelopmentSeed:DemoPassword` in `src/Attendance.Api/appsettings.Development.json`.

| Company (time zone) | Admin | Employee |
|---|---|---|
| Zurich Demo AG (`Europe/Zurich`) | `admin@zurich.example.com` | `employee@zurich.example.com` |
| New York Demo Inc (`America/New_York`) | `admin@newyork.example.com` | `employee@newyork.example.com` |

## API
All endpoints are under `/api` and need a session, except `GET /api/auth/csrf`, `POST /api/auth/login` and `/health/live`.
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
An opt-in smoke test calls both real time providers with the keys from user-secrets (about 5 requests each):
```powershell
$env:ATTENDANCE_LIVE_TIME_PROVIDERS = "1"; dotnet test --project tests/Attendance.IntegrationTests -- --filter-class "*LiveTimeProviderTests"
```

## Documentation
- [DECISIONS.md](DECISIONS.md): design decisions, alternatives, edge cases, limitations.
- [CLAUDE.md](CLAUDE.md) and [.claude/](.claude/): Claude Code instructions and permissions.
- [docs/ai-workflow/](docs/ai-workflow/): prompts, plans, feedback and corrections from working with Claude Code.
