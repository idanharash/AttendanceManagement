# Attendance Management

A multi-tenant clock-in / clock-out system. Companies manage their own employees; every attendance timestamp comes from an external time API in the company's time zone.

> Status: Phase 0 (solution skeleton, configuration, local SQL Server). Features are added phase by phase; see [docs/ai-workflow](docs/ai-workflow/).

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
4. Run the API:
   ```powershell
   dotnet run --project src/Attendance.Api
   ```
   `GET http://localhost:5288/health/live` returns `Healthy`.

If a required setting is missing, the API stops at startup with a message naming the setting.

## Tests
```powershell
dotnet test
```

## Documentation
- [DECISIONS.md](DECISIONS.md): design decisions, alternatives, edge cases, limitations.
- [CLAUDE.md](CLAUDE.md) and [.claude/](.claude/): Claude Code instructions and permissions.
- [docs/ai-workflow/](docs/ai-workflow/): prompts, plans, feedback and corrections from working with Claude Code.
