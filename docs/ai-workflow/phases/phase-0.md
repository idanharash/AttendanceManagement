# Phase 0: repository foundation

Goal: a clean, configured skeleton that builds, starts, and stops with a clear message when a setting is missing. No domain logic, database access or UI.

## Approved plan (summary)
1. Git on `main`; `.gitignore` and `.gitattributes`.
2. Solution: Domain, Application, Infrastructure, Api, IntegrationTests; `global.json`, `Directory.Build.props` (warnings as errors), `Directory.Packages.props` (central versions).
3. Typed, startup-validated settings; `ValidateOnBuild`; only `ConnectionStrings:Attendance` (empty in `appsettings.json`, value in user-secrets); `GET /health/live`.
4. `docker-compose.yml` with SQL Server 2022 and a health check; password in `.env` (ignored), `.env.example` committed.
5. Server-clock guard with Roslyn BannedApiAnalyzers.
6. `CLAUDE.md`, `.claude/settings.json`, `README.md`, `DECISIONS.md`, this folder.
7. Integration tests: app starts and liveness is 200; a missing connection string stops startup and names the setting.

## User feedback and changes before approval
- Removed `MaxShiftDuration` from the design entirely: the assignment defines no maximum shift duration, so the system must not invent one. Any open shift now requires confirmation before a new clock-in; Clock Out is never restricted.
- Approved Claude's refinement: the confirmation carries `closeOpenShiftId` rather than a boolean, so it can only close the shift the employee was shown.
- The server-clock ban must apply only to attendance timestamps, not to logging, metrics or other infrastructure. Result: the analyzer is enabled in Domain and Application only.
- The original assignment document stays local and is not committed.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The banned-symbols file was named `AttendanceClock.BannedSymbols.txt` and linked as `BannedSymbols.txt`. The analyzer matches the real file name, so nothing was banned and the build stayed green. | A probe file using `DateTime.UtcNow` built without errors | Renamed to `BannedSymbols.AttendanceClock.txt`; the probe now fails with RS0030 in Domain and Application and builds in Infrastructure |
| The xUnit template used VSTest, which the .NET 10 SDK no longer supports for Microsoft.Testing.Platform projects. | `dotnet test` failed | Opted in to Microsoft.Testing.Platform in `global.json`; removed `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` |

## Results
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
