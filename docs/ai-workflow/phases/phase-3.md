# Phase 3: external time providers

Goal: the Application layer can ask for "the current time in this tenant's zone" and get a `TimeReading` from an external provider, with a fallback, a per-attempt timeout and 503 when no provider answers. Clock in and out use it in Phase 4.

## Provider verification before the plan (2026-12-02)
The design named TimeAPI.io as primary, subject to re-verification. Live checks:

| Provider | Finding | Decision |
|---|---|---|
| TimeAPI.io | 4-10 s to first byte; 5 of 11 calls returned 502; no published terms | Dropped |
| WorldTimeAPI | Connections failed | Rejected |
| worldclockapi.com | HTTP only, minute precision | Rejected |
| API Ninjas | Free tier non-commercial | Rejected |
| ipgeolocation.io v3 | HTTPS; UTC unix time with milliseconds; 1,000 requests/day free, commercial use allowed. Key in the query string only (documentation checked) | **Primary** |
| TimeZoneDB v2.1 | HTTPS, about 0.5 s; `timestamp` is local time as unix seconds (UTC = timestamp - gmtOffset); free tier non-commercial, 1 request/second | **Fallback** |

## Approved plan (summary)
1. `IExternalTimeProvider` in Application (`Result<TimeReading>`), `ErrorType.Unavailable` mapped to 503.
2. One adapter per provider behind `ITimeProviderAdapter`; a separate `FallbackTimeProvider` with the configured order, per-attempt timeout, logs and metrics.
3. Response checks in the adapters: requested zone, plausible instant, offset equal to the server's time zone data.
4. General settings in `appsettings.json`, each provider in its own file, keys in user-secrets.
5. Tests with fake HTTP handlers, startup validation tests, an opt-in live smoke test.

## User feedback at approval
1. Validate the API keys of **all enabled providers** at startup; allow a single provider only when the fallback is **explicitly disabled**.
2. The timeout must cover the **entire provider operation, including reading the body**; distinguish **provider timeout from caller cancellation**.
3. API keys must never appear in application logs, automatic HttpClient logs, exceptions or tracing data.
4. Document that zone and offset validation ensures consistency but **cannot guarantee accuracy**.
5. Circuit breaker, retries, caching and parallel calls stay out of scope, documented as production improvements.
6. Verify both providers against real API responses before finalizing the adapters.

## How the feedback was implemented
1. `TimeProvidersOptionsValidator` (`ValidateOnStart`): every provider in `EnabledProviders` needs an HTTPS `BaseUrl` and an `ApiKey`. `Fallback` is required unless `FallbackEnabled=false`; then the disabled provider needs no key. Messages name the setting only. Integration tests: missing key of either provider stops startup; empty fallback stops startup unless explicitly disabled, then the API starts.
2. `FallbackTimeProvider` creates a linked token per attempt with `CancelAfter(AttemptTimeout)`. `GetAsync` buffers the full body under that token, and parsing uses it too. `OperationCanceledException` while the caller's token is cancelled → rethrown, no fallback; otherwise → timeout, next provider. Tests: hanging primary falls back; a body that never finishes falls back within the timeout; caller cancellation throws and does not ask the fallback.
3. Our logs never contain the URL, body or exception object (categories only); `RemoveAllLoggers` on both clients; exception messages are fixed texts. The integration test runs the real DI registrations against a closed port and captures logs at every level, all `Activity` data and the `System.Net.Http` event payloads: no key. Finding: .NET 10 already redacts query strings (`?*`) in those three places; `RemoveAllLoggers` is kept as defence in depth.
4. DECISIONS.md section 4 ("Response checks") and section 8.
5. DECISIONS.md section 4 ("Out of scope for now") and section 8 (the timeout delay a circuit breaker would remove).
6. ipgeolocation.io's documented response matches the adapter's fields (`time_zone.name`, `current_time_unix`, `offset_with_dst`). Both adapters then ran unchanged against the real APIs with real keys (see results): no adapter change was needed. An opt-in live test also checks the real fallback path: a rejected primary key (HTTP 401) falls back to TimeZoneDB.

Small deviation from the plan: the order is configured as `Primary` and `Fallback` settings instead of an `Order` list, because configuration arrays merge by index and are error-prone to override from environment variables.

## Corrections during implementation
| What went wrong | Caught by | Fix |
|---|---|---|
| The key-leak test expected the transport-failure log line, but on Windows a refused connection to a closed port takes about 2 s, so the attempt ended as a timeout | The integration test | Assert on any failure line for the provider |
| Removing `RemoveAllLoggers` did not make the key-leak test fail | Break-the-code check | Investigated: .NET 10 redacts the query string itself (captured output shows `?*`). The test still guards our own log messages, traces and events; documented `RemoveAllLoggers` as defence in depth |

## Results
| Check | Result |
|---|---|
| `dotnet build` | Passed, 0 warnings, 0 errors |
| `dotnet test` | 127 passed, 0 failed (66 unit, 61 integration); the 2 live tests are skipped by default |
| Adapters | Zurich winter and summer, New York on both sides of the DST change, Kolkata (+5:30), Kathmandu (+5:45); milliseconds kept for ipgeolocation.io; wrong zone, wrong offset, implausible instant, missing fields, non-JSON, HTTP errors and `status != OK` rejected |
| Fallback | Primary OK → fallback not asked; transport error, invalid response, timeout → fallback; both fail → `time_unavailable`; caller cancellation → throws; configured order; disabled fallback never asked; slow body → timeout |
| Keys | Absent from logs, exceptions, validation messages, Activities and HTTP events |
| Live providers (2026-12-02, real keys) | 2/2 live tests passed, twice. Every zone passed all adapter checks with each provider alone; the two providers differed by 0.03-0.98 s (TimeZoneDB truncates to whole seconds, calls are sequential). Sample run: |
| | Europe/Zurich: ipgeolocation.io 08:23:15.973Z, timezonedb.com 08:23:16Z |
| | America/New_York: 08:23:17.612Z, 08:23:17Z |
| | Asia/Kolkata (+5:30): 08:23:19.206Z, 08:23:19Z |
| | Asia/Kathmandu (+5:45): 08:23:20.984Z, 08:23:21Z |
| Live fallback | Primary with a rejected key: logged "Time provider IpGeolocation returned an unusable response: The provider answered HTTP 401." (no key in the log), answer from timezonedb.com |
| API end to end | `dotnet run --launch-profile https` with the keys in user-secrets: starts, `/health/live` 200, anonymous `/api/auth/me` 401, no key in the console log. Same run with `TimeProviders__TimeZoneDb__ApiKey` set to empty: startup stops with "TimeProviders:TimeZoneDb:ApiKey is required because this time provider is enabled." No endpoint reads the time yet; clock in and out use it in Phase 4 |
