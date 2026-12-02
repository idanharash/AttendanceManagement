using System.Net;
using System.Text.Json;
using Attendance.Application.Time;
using Attendance.Infrastructure.Time;
using Attendance.IntegrationTests.Persistence;
using Attendance.IntegrationTests.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// /health/ready: the database decides readiness (Unhealthy → 503); time providers can at worst make it Degraded
/// (still 200), from their latest real calls only. A provider outage leaves everything except clock-in/out working.
/// </summary>
public sealed class HealthTests(SqlServerFixture db) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly AppFactory _app = new(db);

    [Fact]
    public async Task Ready_is_healthy_and_providers_are_unknown_before_any_call()
    {
        using var client = _app.CreateApiClient();

        var (status, body) = await ReadyAsync(client.Http);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", body.GetProperty("status").GetString());
        Assert.Equal("Healthy", Check(body, "database").GetProperty("status").GetString());
        var providers = Check(body, "time-providers");
        Assert.Equal("Healthy", providers.GetProperty("status").GetString());
        Assert.Equal("unknown", providers.GetProperty("data").GetProperty("IpGeolocation").GetString());
        Assert.Equal("unknown", providers.GetProperty("data").GetProperty("TimeZoneDb").GetString());
        Assert.Equal(0, _app.Time.Calls); // a health probe never asks a time provider
    }

    [Fact]
    public async Task A_failed_provider_call_makes_ready_degraded_but_still_200()
    {
        using var client = _app.CreateApiClient();
        var status = _app.Services.GetRequiredService<TimeProviderStatus>();
        status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Timeout);
        status.Record(TimeProviderNames.TimeZoneDb, TimeProviderMetrics.Success);

        var (code, body) = await ReadyAsync(client.Http);

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("Degraded", body.GetProperty("status").GetString());
        var data = Check(body, "time-providers").GetProperty("data");
        Assert.Equal("failed (timeout)", data.GetProperty("IpGeolocation").GetString());
        Assert.Equal("healthy", data.GetProperty("TimeZoneDb").GetString());

        status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Success);
        Assert.Equal("Healthy", (await ReadyAsync(client.Http)).Body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Real_provider_failures_are_reported_as_degraded()
    {
        // The real provider chain against a closed loopback port (plain HTTP to loopback is allowed outside Production).
        await using var factory = new ApiFactory(db.ConnectionString, new Dictionary<string, string?>
        {
            ["TimeProviders:IpGeolocation:BaseUrl"] = "http://127.0.0.1:1/",
            ["TimeProviders:TimeZoneDb:BaseUrl"] = "http://127.0.0.1:1/",
        });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<IExternalTimeProvider>().GetCurrentTimeAsync("Europe/Zurich", Ct);
            Assert.Same(IExternalTimeProvider.TimeUnavailable, result.Error);
        }

        var (code, body) = await ReadyAsync(client);

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("Degraded", body.GetProperty("status").GetString());
        var data = Check(body, "time-providers").GetProperty("data");
        // "error" (connection refused) or "timeout" (Windows retries a refused connection until the attempt times out).
        Assert.Matches(@"^failed \((error|timeout)\)$", data.GetProperty("IpGeolocation").GetString());
        Assert.Matches(@"^failed \((error|timeout)\)$", data.GetProperty("TimeZoneDb").GetString());
    }

    [Fact]
    public async Task An_unreachable_database_makes_ready_unhealthy_503_while_live_stays_200()
    {
        await using var factory = new ApiFactory("Server=127.0.0.1,1;Database=Attendance;User Id=sa;Password=unused;Connect Timeout=2;TrustServerCertificate=True");
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        var (code, body) = await ReadyAsync(client);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, code);
        Assert.Equal("Unhealthy", body.GetProperty("status").GetString());
        var database = Check(body, "database");
        Assert.Equal("Unhealthy", database.GetProperty("status").GetString());
        Assert.DoesNotContain("Password", body.GetRawText()); // no exception or connection details
        using var live = await client.GetAsync("/health/live", Ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task During_a_provider_outage_only_clock_in_and_out_fail()
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = _app.CreateApiClient();
        await employee.SignInAsync(tenant.Employee.Email);
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();
        _app.Time.Unavailable = true;

        using (var clockOut = await employee.ClockOutAsync(Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, clockOut.StatusCode);
        using (var current = await employee.GetAsync("/api/attendance/current"))
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        using (var shifts = await employee.GetAsync("/api/attendance/shifts?from=2026-12-01&to=2026-12-31"))
            Assert.Equal(HttpStatusCode.OK, shifts.StatusCode);

        using var admin = _app.CreateApiClient();
        await admin.SignInAsync(tenant.Admin.Email);
        using (var report = await admin.GetAsync("/api/reports/attendance?from=2026-12-01&to=2026-12-31"))
            Assert.Equal(HttpStatusCode.OK, report.StatusCode);
        using (var employees = await admin.GetAsync("/api/employees"))
            Assert.Equal(HttpStatusCode.OK, employees.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReadyAsync(admin.Http)).Status);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ReadyAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/health/ready", Ct);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.Clone();
        return (response.StatusCode, body);
    }

    private static JsonElement Check(JsonElement body, string name) => body.GetProperty("checks").GetProperty(name);

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
