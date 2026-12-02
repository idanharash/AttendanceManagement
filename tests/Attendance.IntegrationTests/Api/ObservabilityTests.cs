using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Attendance.Application.Attendance;
using Attendance.IntegrationTests.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Attendance.IntegrationTests.Api;

/// <summary>Logs carry TraceId, TenantId and UserId and no secrets; the attendance metric has low-cardinality tags.</summary>
public sealed class ObservabilityTests(SqlServerFixture db) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly ScopeCapturingLoggerProvider _logs = new();
    private AppFactory? _app;

    private AppFactory App => _app ??= new AppFactory(db, services => services.AddSingleton<ILoggerProvider>(_logs));

    [Fact]
    public async Task Request_logs_carry_trace_tenant_and_user_ids_and_no_credentials()
    {
        var tenant = await App.CreateTenantAsync();
        using var client = App.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);
        var csrfToken = client.Http.DefaultRequestHeaders.GetValues("X-XSRF-TOKEN").Single();

        using (var response = await client.ClockInAsync(Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (await client.Http.PostAsJsonAsync("/api/auth/login", new { email = tenant.Admin.Email, password = "Wrong-Password-987" }, Ct)) { }

        var requestLog = Assert.Single(_logs.Entries, e =>
            e.Category == "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware" && e.Message.Contains("/api/attendance/clock-in"));
        Assert.Equal(tenant.Id.ToString(), requestLog.Scopes["TenantId"]);
        Assert.Equal(tenant.Employee.Id.ToString(), requestLog.Scopes["UserId"]);
        Assert.Matches("^[0-9a-f]{32}$", requestLog.Scopes["TraceId"]);
        Assert.Contains("StatusCode: 200", requestLog.Message);

        var everything = string.Join('\n', _logs.Entries.Select(e => e.ToString()));
        Assert.DoesNotContain(AppFactory.Password, everything);
        Assert.DoesNotContain("Wrong-Password-987", everything);
        Assert.DoesNotContain(tenant.Employee.Email, everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(tenant.Admin.Email, everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(csrfToken, everything);
        Assert.DoesNotContain("attendance.auth", everything); // the session cookie's name, let alone its value
    }

    [Fact]
    public async Task Attendance_operations_are_counted_by_operation_and_outcome_only()
    {
        var tenant = await App.CreateTenantAsync();
        using var client = App.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);
        var measurements = new ConcurrentQueue<Dictionary<string, string>>();
        var meterFactory = App.Services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            // Only this app's meter: other tests run their own apps in parallel.
            if (instrument.Meter.Name == AttendanceMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, meterFactory))
                l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            Assert.Equal(1, value);
            measurements.Enqueue(tags.ToArray().ToDictionary(t => t.Key, t => t.Value?.ToString() ?? ""));
        });
        listener.Start();

        var clockInId = Guid.NewGuid();
        var opened = await (await client.ClockInAsync(clockInId)).ReadShiftAsync();
        (await client.ClockInAsync(clockInId)).Dispose();                                    // replay
        (await client.ClockInAsync(Guid.NewGuid())).Dispose();                               // confirmation_required
        (await client.ClockOutAsync(clockInId)).Dispose();                                   // request_id_reused
        App.Time.Unavailable = true;
        (await client.ClockOutAsync(Guid.NewGuid())).Dispose();                              // time_unavailable
        App.Time.Unavailable = false;
        (await client.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: opened.Id)).Dispose();  // created (confirmed)

        Assert.Equal(
        [
            "clock_in/created", "clock_in/replayed", "clock_in/confirmation_required",
            "clock_out/request_id_reused", "clock_out/time_unavailable", "clock_in/created",
        ], measurements.Select(m => $"{m["operation"]}/{m["outcome"]}"));
        Assert.All(measurements, m => Assert.Equal(["operation", "outcome"], m.Keys.Order()));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }

    /// <summary>Captures every log entry with the values of all active scopes (as the JSON console formatter writes them).</summary>
    private sealed class ScopeCapturingLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

        public ConcurrentQueue<Entry> Entries { get; } = new();

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, this);
        public void Dispose() { }

        public sealed record Entry(string Category, string Message, Dictionary<string, string> Scopes, string State)
        {
            public override string ToString() => $"{Category} {Message} {State} {string.Join(' ', Scopes.Select(s => $"{s.Key}={s.Value}"))}";
        }

        private sealed class Logger(string category, ScopeCapturingLoggerProvider provider) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => provider._scopes.Push(state);
            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var scopes = new Dictionary<string, string>();
                provider._scopes.ForEachScope((scope, values) =>
                {
                    if (scope is IEnumerable<KeyValuePair<string, object?>> pairs)
                        foreach (var (key, value) in pairs)
                            values[key] = value?.ToString() ?? "";
                    else if (scope is not null)
                        values[$"scope{values.Count}"] = scope.ToString() ?? "";
                }, scopes);
                var stateText = state is IEnumerable<KeyValuePair<string, object?>> fields
                    ? string.Join(' ', fields.Select(f => $"{f.Key}={f.Value}"))
                    : state?.ToString() ?? "";
                provider.Entries.Enqueue(new Entry(category, formatter(state, exception), scopes, $"{stateText} {exception}"));
            }
        }
    }
}
