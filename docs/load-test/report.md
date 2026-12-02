# Load test report

Run `20261202155051` on 2026-12-02 with `tests/load/run-loadtest.ps1` (Phase 6, final verification). Raw output (k6 summaries, API log, `run.json`) stays in `tests/load/results`, which is not committed.

> **Scope of these results.** The time providers were replaced by WireMock stubs. The results show how **this application** behaved under the tested load on the tested machine. They say nothing about the latency, rate limits, availability or capacity of the real providers (ipgeolocation.io and TimeZoneDB). In production every clock-in and clock-out depends on those providers; see DECISIONS.md sections 4 and 8 for their free-tier limits.

## Summary
| Target | Steady (40 VUs, 3 min) | Contention bursts |
|---|---|---|
| p95 under 500 ms | **Met: 207 ms** (enforced) | 869 ms: **measured and reported, not enforced** (see [Latency target](#latency-target)) |
| No 5xx, no failed connection | **Met:** 0 of 14,733 requests | **Met:** 0 of 2,146 requests |
| All functional checks | **Met:** 14,649 of 14,649 | **Met:** 322 of 322 |
| Database integrity | **Met:** all invariants hold | **Met:** all invariants hold |
| Provider calls | **Met:** calls = created operations, exactly | **Met:** within the agreed bounds |

All 25 runner assertions passed (exit code 0).

**Re-run after the independent review (Phase 7).** Clock-out now requires `expectedShiftId`, so the k6 scripts send the shift they saw open. Run `20261202164436`: all 25 assertions passed again; steady p95 196 ms (0 of 14,816 requests failed, 14,732 of 14,732 checks); contention p95 545 ms (reported only; 2,146 requests, 322 of 322 checks); provider calls = created operations, fallback not called. The figures below are from the Phase 6 run.

## Latency target
The plan set "p95 under 500 ms" for both scenarios. That number was not based on a prior benchmark, a capacity analysis or a business requirement. The contention bursts send about 100 clock requests at the same moment, roughly ten times what the steady load has in flight, and missed it in every run:

| Run | Steady p95 | Contention p95 | Contention target |
|---|---|---|---|
| 1 (first run, log capture fixed afterwards) | – | 671 ms | enforced: failed |
| 2 | – | 832 ms | enforced: failed |
| 3 (`20261202152959`) | 254 ms | 904 ms | enforced: failed |
| 4 (`20261202155051`, this report) | 207 ms | 869 ms | reported only |

In every one of these runs all contention answers were correct and every invariant held. The latency comes from queueing on this machine (see [Contention latency](#contention-latency)).

**Decision (user, Phase 6 review):** the 500 ms p95 threshold stays for the steady load. Contention is a correctness and data-integrity test: its latency is measured and reported, but no threshold is enforced. The workload was not reduced, and nothing was tuned without profiling evidence. See DECISIONS.md section 5b.

## Environment
| | |
|---|---|
| Machine | Laptop, Intel Core i7-1165G7 (4 cores, 8 logical processors), 15.7 GB RAM, Windows 11 Pro |
| Shared by | The API, SQL Server, WireMock and k6 all ran on this one machine (the last three in Docker Desktop 28.1.1 on WSL 2). No resource isolation between them. |
| API | .NET 10.0.403, Release build, Kestrel over HTTPS (`https://localhost:7093`, development certificate), `Development` environment for migrations and the demo seed, JSON console logs written to a file, one instance |
| Database | `mcr.microsoft.com/mssql/server:2022-CU28-ubuntu-22.04`, Developer edition, its own container and Compose project, created empty for the run and removed afterwards |
| Time providers | `wiremock/wiremock:3.13.2`: both providers' response formats, the current time via response templating, fixed UTC offsets (Zurich +1, New York −5; the runner checks they are right for the run date), lognormal delay with median 80 ms (σ 0.4) |
| Load generator | `grafana/k6:1.8.3` in Docker, connecting to the host through `host.docker.internal` (TLS certificate checks off: the development certificate is issued for `localhost`) |
| Settings changed for the run | Login rate limit raised to 100,000 per minute (all virtual users share one address); provider base URLs `http://127.0.0.1:8089/` (plain HTTP to loopback is allowed outside Production) |

## Workload
**Steady: 40 virtual users for 3 minutes** (constant).
- 36 employees, 18 in each demo company (Zurich, New York), one employee per virtual user, created through the admin API before the run.
  - Each iteration: `GET current`; clock in or out with a new request ID; in 25 % of iterations the same request is sent again (as the UI's Retry does after a lost response); every 4th iteration `GET shifts` for the month; then 0.5 to 1.5 s think time.
- 4 company admins (2 per company): the month's report and the employee list, then 1 to 2 s think time.
- Each virtual user signs in once at the start.

**Contention: 10 virtual users × 5 rounds**, one employee each (5 per company). Each round sends four bursts of 10 parallel requests for the same employee, then two sequential replays:
1. 10 × clock-in with the same request ID → all must return 200 and the same shift.
2. 10 × clock-out with the same request ID → all 200, the same closed shift.
3. 10 × clock-in with different request IDs → exactly one 200, nine 409 `confirmation_required`.
4. 10 × clock-out with different request IDs → exactly one 200, nine 409.
5. The request IDs of bursts 1 and 2 again, one at a time → 200 replays of the stored shift.

## Throughput and latency (k6, client side)
| | Steady | Contention |
|---|---|---|
| Duration | 186.3 s (with setup) | 19.6 s |
| Requests | 14,733 (79.1 per second) | 2,146 (109.2 per second) |
| Clock operations created | 2,746 clock-ins, 2,728 clock-outs (29.4 per second) | 100 clock-ins, 100 clock-outs |
| Sequential replays | 1,355 | 100 |
| Median | 23 ms | 574 ms |
| p90 | 163 ms | 797 ms |
| **p95** | **207 ms** | **869 ms** (reported only) |
| p99 | 475 ms | 1,321 ms |
| Max | 1,971 ms | 1,642 ms |
| 5xx or no response | 0 | 0 |

The 409 answers in contention are the expected outcomes of bursts 3 and 4 (k6 counts them as "failed" requests; the checks verify that exactly nine of ten are 409).

### Per endpoint (API side, from the request log; milliseconds)
Steady:
| Endpoint | Status | Requests | p50 | p95 | p99 |
|---|---|---|---|---|---|
| `POST /api/attendance/clock-in` | 200 | 3,420 | 104 | 236 | 501 |
| `POST /api/attendance/clock-out` | 200 | 3,409 | 103 | 223 | 451 |
| `GET /api/attendance/current` | 200/204 | 5,474 | 5 | 26 | 82 |
| `GET /api/attendance/shifts` | 200 | 1,382 | 6 | 31 | 76 |
| `GET /api/reports/attendance` | 200 | 443 | 22 | 117 | 243 |
| `GET /api/employees` | 200 | 443 | 5 | 28 | 98 |
| `POST /api/auth/login` | 204 | 42 | 827 | 1,039 | 1,074 |

(The clock counts include replays. A clock operation includes the stub's ~80 ms provider delay. The 40 sign-ins all happen in the first second; password hashing is deliberately CPU-expensive, so they queue behind each other. That is a start-up spike, not steady behaviour.)

Contention:
| Endpoint | Status | Requests | p50 | p95 | p99 |
|---|---|---|---|---|---|
| `POST /api/attendance/clock-in` | 200 | 600 | 496 | 740 | 856 |
| `POST /api/attendance/clock-in` | 409 | 450 | 600 | 929 | 1,160 |
| `POST /api/attendance/clock-out` | 200 | 600 | 449 | 721 | 1,128 |
| `POST /api/attendance/clock-out` | 409 | 450 | 474 | 812 | 1,127 |

## Contention latency
The time is spent inside the API (server-side p50 about 450 to 600 ms, against about 104 ms for the same operations under steady load), not in the network or in k6. During the bursts about 100 clock requests are in flight at once. Each needs the provider stub (~80 ms), several database round trips and session validation, on a 4-core laptop that is also running SQL Server, WireMock and k6. The API completed about 110 to 145 requests per second in the bursts. By Little's law, 100 requests in flight ÷ ~130 per second ≈ 0.75 s per request, which matches what was measured. This is a saturated machine queueing work, not an error path: no request failed, timed out or answered 5xx, and every invariant held.

Not measured, and therefore not claimed: how this splits between CPU, SQL Server and lock waits, or how the API behaves on separate, production-sized hosts. Any tuning would first need that profiling.

## Database integrity (after each scenario, for the employees that scenario created)
| Invariant | Steady | Contention |
|---|---|---|
| Clock-ins in the database = clock-ins k6 counted as created | 2,746 = 2,746 | 100 = 100 |
| Clock-outs in the database = clock-outs k6 counted as created | 2,728 = 2,728 | 100 = 100 |
| Employees with more than one open shift | 0 | 0 |
| Duplicate clock-in / clock-out request IDs per employee | 0 / 0 | 0 / 0 |
| Clock-out before clock-in | 0 | 0 |
| Overlapping shifts of one employee | 0 | 0 |
| Shift in another company than its employee | 0 | 0 |
| Timestamp from a source other than the provider stub | 0 | 0 |

## Time provider calls (WireMock request journal, reset between scenarios)
| | Steady | Contention |
|---|---|---|
| Primary (ipgeolocation stub) | 5,474 | 1,909 |
| Fallback (TimeZoneDB stub) | 0 | 0 |
| Created operations | 5,474 | 200 |
| Clock requests sent (bursts, replays excluded) | | 2,000 |
| Assertion | calls = created operations: **met** (the 1,355 replays made no call) | created ≤ calls ≤ requests sent: 200 ≤ 1,909 ≤ 2,000, **met** |

As agreed: a replay after the commit never calls the provider. Parallel requests with the same request ID can each call it before the first one commits (section 5 of DECISIONS.md). Here 1,909 calls produced 200 stored operations, and the database still holds each operation exactly once. With real providers, such bursts spend provider quota.

## Logs and health during the run
- 4,470 `clock-in` request log lines, all JSON, all with `TraceId`, `TenantId` and `UserId`.
- The whole API log (about 17,000 lines) contains none of the following: the employee or demo password, the SQL password, either stub API key, `apiKey=`, `XSRF-TOKEN` or the session cookie name.
- `/health/ready` after the run: `Healthy`. The database is `Healthy`; IpGeolocation is `healthy` (its latest real call succeeded); TimeZoneDb is `unknown` (never called).

## Reproduce
```powershell
./tests/load/run-loadtest.ps1
```
It needs Docker and the .NET SDK and takes about 6 minutes. The runner prints PASS or FAIL for each assertion and an INFO line with both p95 values, and exits with 1 when any assertion fails. It is not part of CI (DECISIONS.md section 5b).
