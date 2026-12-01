# Phase 1: domain and persistence

Goal: the database schema enforces the agreed rules, and tenant isolation is proven against a real SQL Server. No endpoints, login or time providers.

## Approved plan (summary)
1. Domain: `Tenant` (IANA time zone validated), `Shift` (`Open`/`Closed`/`Incomplete`, clock-in and clock-out fields, request IDs), `TimeReading`, `ITenantOwned`.
2. Persistence: `AppUser : IdentityUser<Guid>` in Infrastructure; `ICurrentTenant` in Application; fail-closed query filter on `Shift`; `TenantSaveChangesInterceptor`; UTC value converter; one `InitialSchema` migration with indexes, check constraints, `rowversion` and a composite FK.
3. Development-only migration and seeding of two tenants; scripts or bundles elsewhere.
4. Unit tests for Shift rules; Testcontainers integration tests for isolation and every constraint.
5. Repositories deferred to the phases that use them (`EmployeeRepository` in Phase 2, `ShiftRepository` in Phase 4).

## User feedback and changes
- **During planning:** for Phase 3, one adapter per time provider behind a common interface, and a separate fallback component. Documented in DECISIONS.md and 01-design-status.md; not implemented in this phase.
- **At approval:**
  - Tenant write protection must also cover detached entities and `Attach`/`Update`, with integration tests.
  - Idempotency keys scoped per tenant, employee and operation.
  - `TenantId` is passed explicitly to `Shift.Open()`; the interceptor only enforces ownership (the plan had it fill `TenantId` on insert).
  - Database constraints must reject invalid status values.

## How the feedback was implemented
- **Detached and forged entities.** Two cases, two mechanisms:
  - A detached entity that still carries the other tenant's `TenantId`: the interceptor checks the *original* `TenantId` of every modified or deleted entity and rejects it.
  - A forged entity that claims the current tenant but carries another tenant's row ID passes any in-memory check. `TenantId` is a concurrency token, so it is part of the `UPDATE`/`DELETE` `WHERE` clause; the write matches no row and fails, even with the correct `RowVersion`. Claude raised this gap while implementing the feedback; it is not visible from the interceptor alone.
- **Explicit TenantId:** `Shift.Open(tenantId, employeeId, requestId, reading)`; the interceptor never assigns `TenantId`.
- **Status:** `CK_Shifts_Status` lists the three values; `CK_Shifts_StatusMatchesClockOut` ties each status to its clock-out fields.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The build failed: EF Core SQL Server brings `System.Security.Cryptography.Pkcs` 9.0.11, which has two known vulnerabilities (GHSA-2fmv-rv2c-59x7, GHSA-846f-f764-76mx). | NuGet audit, as an error because warnings are errors | Pinned the transitive package to 10.0.14 with central transitive pinning, with a comment to remove the pin once SqlClient ships a fixed version |
| The status check constraint accepted `'open'`. SQL Server's default collation is case-insensitive, so the constraint and the open-shift index filter treated `'open'` as `'Open'`; EF would then fail to read the row. | Integration test with a lower-case status | `Status` uses the binary collation `Latin1_General_100_BIN2`; migration regenerated (it was not committed yet) |
| `dotnet ef migrations remove` tried to connect to the database to check whether the migration was applied, and failed. | Tool error | Used `--force`; the migration had never been applied anywhere |
| The `RowVersion` shadow-property name was an `internal` constant, so tests could not use it. | Compile error | Moved to `AttendanceDbContext.RowVersionProperty` |

## Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors |
| Unit tests (`Attendance.UnitTests`) | 20/20 passed: Shift transitions and rules, UTC-only `TimeReading`, IANA-only tenant time zones |
| Integration tests (`Attendance.IntegrationTests`, real SQL Server 2022 via Testcontainers) | 33/33 passed, including the 4 Phase 0 startup tests |
| Read isolation | Other tenant's shifts invisible; no tenant sees nothing; `ExecuteUpdate`/`ExecuteDelete` of another tenant's row affect 0 rows |
| Write isolation | Rejected: add without tenant, add for another tenant, change of `TenantId`; detached shift of another tenant via `Update`, `Attach`+modify, `Attach`+`Remove`, `Remove`; forged shift claiming the current tenant (with the real `RowVersion`) via `Update`, `Attach`+modify, `Attach`+`Remove` |
| Constraints | Second open shift → 2601; incomplete + new open shift in one `SaveChanges` succeeds; request IDs unique per tenant, employee and operation; invalid status (`Bogus`, `open`), clock-out before clock-in, and status/clock-out mismatches → 547; shift for another tenant's employee → FK 547; concurrent updates → `DbUpdateConcurrencyException`; timestamps read back as UTC |
| `dotnet ef migrations script --idempotent` | Generates the full schema, including the binary collation on `Status` |
| API in Development against the docker-compose database | First start: applied `InitialSchema`, seeded 2 tenants, `/health/live` 200. Second start: no migration, no seeding (idempotent), `/health/live` 200 |
| Dev database contents (queried in the container) | Tenants `Zurich Demo AG` / `Europe/Zurich` and `New York Demo Inc` / `America/New_York`; the 3 check constraints and 3 unique indexes on `Shifts` with the expected filters; `Status` collation `Latin1_General_100_BIN2` |
