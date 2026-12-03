using System.Net;
using System.Net.Http.Json;
using Attendance.Application.Attendance;
using Attendance.IntegrationTests.Api;
using Attendance.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Options;

namespace Attendance.IntegrationTests.Startup;

/// <summary>
/// The reviewer demo (Demo environment): demo accounts seeded on startup and simulated time, marked as such. The
/// simulated time provider is refused in every other environment, so Production and Development always use the
/// external providers.
/// </summary>
public sealed class DemoModeTests(SqlServerFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    [InlineData("Testing")]
    public async Task Simulated_time_stops_startup_outside_the_demo_environment(string environment)
    {
        // A real database: Development migrates and seeds before the options are validated at start.
        await using var factory = new ApiFactory(db.ConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:Mode"] = "Demo" }, environment: environment);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("TimeProviders:Mode Demo (simulated time) is allowed only in the Demo environment.", exception.Message);
    }

    [Fact]
    public async Task The_demo_environment_seeds_the_demo_accounts_and_marks_simulated_time()
    {
        // appsettings.Demo.json: the demo password and TimeProviders:Mode Demo. No provider key is needed.
        await using var factory = new ApiFactory(db.ConnectionString, new Dictionary<string, string?>
        {
            ["TimeProviders:IpGeolocation:ApiKey"] = "",
            ["TimeProviders:TimeZoneDb:ApiKey"] = "",
        }, environment: "Demo");
        using var client = new ApiClient(factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
        }));

        using var login = await client.LoginAsync("employee@zurich.example.com", "Demo-Attendance-2026");
        Assert.Equal(HttpStatusCode.NoContent, login.StatusCode);
        var me = await client.GetJsonAsync<MeView>("/api/auth/me");
        using var clockIn = await client.PostAsync("/api/attendance/clock-in", new { requestId = Guid.NewGuid() });

        Assert.True(me.SimulatedTime);
        Assert.Equal(HttpStatusCode.OK, clockIn.StatusCode);
        Assert.Equal("demo-clock", (await clockIn.Content.ReadFromJsonAsync<ShiftView>(Ct))!.ClockInSource);
        using var clockOut = await client.PostAsync("/api/attendance/clock-out",
            new { requestId = Guid.NewGuid(), expectedShiftId = (await client.OpenShiftIdAsync())!.Value });
        Assert.Equal(HttpStatusCode.OK, clockOut.StatusCode);
    }

    [Fact]
    public async Task Outside_the_demo_environment_time_is_not_simulated()
    {
        await using var app = new AppFactory(db);
        var tenant = await app.CreateTenantAsync();
        using var client = app.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);

        Assert.False((await client.GetJsonAsync<MeView>("/api/auth/me")).SimulatedTime);
    }

    private sealed record MeView(bool SimulatedTime);
}
