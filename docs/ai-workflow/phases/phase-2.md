# Phase 2: authentication, tenant context and employee management

Goal: users log in with a cookie, every request runs in their tenant, and a company admin manages the company's employees. Another tenant's employee is 404.

## Approved plan (summary)
1. `AddIdentityCore` with roles (seeded by migration), password and lockout policy in configuration, cookie `HttpOnly`/`Secure`/`SameSite=Strict` with 401/403 instead of redirects, tenant claims at login, deny-by-default authorization.
2. Deactivation refuses login and ends sessions through the security stamp (`Session:SecurityStampValidationInterval`).
3. CSRF: token from `GET /api/auth/csrf`, echoed in `X-XSRF-TOKEN`, checked on every unsafe request including login.
4. Endpoints: csrf, login, logout, me; list, get, create and deactivate employees (CompanyAdmin).
5. `EmployeeService` (Application) over `IEmployeeRepository` (the one explicit tenant filter) and `IUserAccountService` (Identity writes); `Result`/`Error` for expected failures.
6. Development seeding of one admin and one employee per demo tenant; demo password in `appsettings.Development.json`.

## User feedback at approval
- Use **controllers** instead of minimal APIs.
- Creating a user and assigning the Employee role must be **atomic, in a database transaction**.
- **Concurrent duplicate email** creation must be handled at the database level and return 409.
- Add integration tests for the last two.

## How the feedback was implemented
- Controllers deriving from `ApiControllerBase`, which maps `Error` to problem responses.
- **Atomic create.** The first implementation wrapped Identity's `CreateAsync` and `AddToRoleAsync` in an explicit transaction. The concurrency test showed it was wrong (see corrections). Final version: Identity validates, hashes and stages without saving (`AutoSaveChanges = false`), the role row is staged through the user store, and **one `SaveChanges`** writes both rows. That is one database transaction, as requested, without Identity's reads running while insert locks are held.
- **Duplicate email at the database level.** Identity's validator catches sequential duplicates. When concurrent requests both pass it, the unique `EmailIndex`/`UserNameIndex` rejects the second insert (SQL error 2601), which is translated to 409.
- **Tests for both** (and both checked by breaking the code on purpose, see results):
  - 10 parallel requests with the same email: exactly one 201, nine 409, one user row.
  - Identity's validators removed: only the unique index can catch the duplicate, and it returns 409.
  - A command interceptor lets the role `INSERT` run in the database and then fails it: the user row is rolled back.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| MVC's `AutoValidateAntiforgeryTokenAttribute` threw at runtime: its filter is registered only with the view services, which `AddControllers` does not add. Every request failed with 500. | Integration tests | A small global `ValidateCsrfTokenFilter` using `IAntiforgery` |
| The explicit transaction around Identity's two saves **deadlocked** under concurrent duplicate emails (SQL error 1205): Identity re-reads the email and user-name indexes between its saves while holding the first insert's locks. Requests failed with 500 after about 11 s of lock waits. | The concurrent-creation test | One `SaveChanges` for user and role (see above) |
| The cast to the EF user store failed: in .NET 10 `UserStore` has a tenth type parameter (passkeys). | Integration tests (500 on create) | Cast to the 10-parameter store, via a type alias |
| `UserManager.AddToRoleAsync` also calls `Update` on the user, which turned the staged INSERT into an UPDATE; the role row then violated its foreign key. | Integration tests | Stage the role with the store's `AddToRoleAsync`, which does not touch the user |
| The first atomicity test replaced `UserManager.AddToRoleAsync`; after the redesign that method was no longer called, so the test would have proved nothing. | Review of the test after the redesign | Replaced by a command interceptor that fails *after* the role `INSERT` has run in the database |

## Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors |
| `dotnet test` | 77/77 passed (20 unit, 57 integration), in three consecutive runs |
| Login and session | `me` returns the user's tenant, time zone and role; logout ends the session; no session → 401 (no redirect) on `me` and admin endpoints |
| Uniform 401 | Unknown email, wrong password, deactivated, locked: same status and title |
| Roles and CSRF | Employee → 403 on admin endpoints; login and POST without CSRF token → 400 |
| Tenant isolation | Admin lists only their tenant; get/deactivate of another tenant's employee → 404 and the employee stays active |
| Create | 201 with `Location`, new employee can log in; duplicate email (same or other tenant, any letter case) → 409; invalid email or weak password → 400 |
| Concurrency and atomicity | 10 parallel creates → one 201, nine 409, one row; unique index alone → 409; failed role insert → user rolled back |
| Deactivate | Signed-in employee rejected on the next request; cannot log in again; admin cannot deactivate themselves (409) |
| Break-the-code checks | Saving the user separately → atomicity test fails (1 user left). Removing the database duplicate handling → both duplicate tests fail. Code restored afterwards |
| End to end, HTTPS, docker-compose database | Roles migration applied, 4 demo users seeded; both admins log in; Zurich admin sees only Zurich users; GET and deactivate of the New York employee → 404, still active; logout → `me` 401 |
