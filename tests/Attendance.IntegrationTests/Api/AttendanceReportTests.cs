using System.Net;
using Attendance.Application.Attendance;
using Attendance.IntegrationTests.Persistence;
using static Attendance.IntegrationTests.Api.AttendanceTestSupport;

namespace Attendance.IntegrationTests.Api;

/// <summary>My shifts and the company report: local times in the tenant's zone, overnight and DST nights, totals, isolation.</summary>
public sealed class AttendanceReportTests(SqlServerFixture db) : IAsyncDisposable
{
    private readonly AppFactory _app = new(db);

    // ---------- Overnight shifts across a DST change ----------

    public static TheoryData<string, DateTime, DateTime, string, string, string, double> DstNights => new()
    {
        // Zurich, spring: 2026-03-28 22:00 (+01:00) to 2026-03-29 06:00 (+02:00), the clock jumps 02:00 -> 03:00.
        { "Europe/Zurich", Utc(2026, 3, 28, 21), Utc(2026, 3, 29, 4), "2026-03-28", "2026-03-28T22:00:00+01:00", "2026-03-29T06:00:00+02:00", 7 },
        // Zurich, autumn: 2026-10-24 22:00 (+02:00) to 2026-10-25 06:00 (+01:00), 03:00 -> 02:00 is repeated.
        { "Europe/Zurich", Utc(2026, 10, 24, 20), Utc(2026, 10, 25, 5), "2026-10-24", "2026-10-24T22:00:00+02:00", "2026-10-25T06:00:00+01:00", 9 },
        // New York, spring: 2026-03-07 22:00 (-05:00) to 2026-03-08 06:00 (-04:00).
        { "America/New_York", Utc(2026, 3, 8, 3), Utc(2026, 3, 8, 10), "2026-03-07", "2026-03-07T22:00:00-05:00", "2026-03-08T06:00:00-04:00", 7 },
        // New York, autumn: 2026-10-31 22:00 (-04:00) to 2026-11-01 06:00 (-05:00).
        { "America/New_York", Utc(2026, 11, 1, 2), Utc(2026, 11, 1, 11), "2026-10-31", "2026-10-31T22:00:00-04:00", "2026-11-01T06:00:00-05:00", 9 },
    };

    [Theory]
    [MemberData(nameof(DstNights))]
    public async Task An_overnight_shift_across_a_DST_change_has_its_real_duration_and_local_times(
        string zone, DateTime clockInUtc, DateTime clockOutUtc, string startDate, string localIn, string localOut, double hours)
    {
        var tenant = await _app.CreateTenantAsync(zone);
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(clockInUtc, clockOutUtc);
        (await client.ClockInAsync(Guid.NewGuid())).Dispose();
        (await client.ClockOutAsync(Guid.NewGuid())).Dispose();

        var shift = Assert.Single(await client.GetJsonAsync<List<ShiftView>>($"/api/attendance/shifts?from={startDate}&to={startDate}"));

        Assert.Equal(TimeSpan.FromHours(hours), shift.Duration);
        Assert.Equal(DateTimeOffset.Parse(localIn), shift.ClockInLocal);
        Assert.Equal(DateTimeOffset.Parse(localIn).Offset, shift.ClockInLocal.Offset);
        Assert.Equal(DateTimeOffset.Parse(localOut).Offset, shift.ClockOutLocal!.Value.Offset);
        Assert.Equal(DateTimeOffset.Parse(localOut), shift.ClockOutLocal);

        // The shift belongs to the local date it started on.
        var nextDay = DateOnly.Parse(startDate).AddDays(1).ToString("yyyy-MM-dd");
        Assert.Empty(await client.GetJsonAsync<List<ShiftView>>($"/api/attendance/shifts?from={nextDay}&to={nextDay}"));

        using var admin = await SignedInAsync(tenant.Admin);
        var report = await admin.GetJsonAsync<AttendanceReport>($"/api/reports/attendance?from={startDate}&to={startDate}");
        Assert.Equal(TimeSpan.FromHours(hours), Assert.Single(report.Employees).WorkedTime);
    }

    [Fact]
    public async Task Local_dates_are_cut_at_local_midnight_in_the_tenant_zone()
    {
        // 2026-03-29 00:30 Zurich is 2026-03-28 23:30 UTC: it belongs to the 29th; 23:30 local on the 28th does not.
        var tenant = await _app.CreateTenantAsync("Europe/Zurich");
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(Utc(2026, 3, 28, 22, 30), Utc(2026, 3, 28, 22, 45), Utc(2026, 3, 28, 23, 30), Utc(2026, 3, 28, 23, 45));
        foreach (var _ in Enumerable.Range(0, 2))
        {
            (await client.ClockInAsync(Guid.NewGuid())).Dispose();
            (await client.ClockOutAsync(Guid.NewGuid())).Dispose();
        }

        var shift = Assert.Single(await client.GetJsonAsync<List<ShiftView>>("/api/attendance/shifts?from=2026-03-29&to=2026-03-29"));

        Assert.Equal(Utc(2026, 3, 28, 23, 30), shift.ClockInUtc);
    }

    // ---------- Report ----------

    [Fact]
    public async Task Report_lists_every_shift_but_counts_only_closed_shifts_in_worked_time()
    {
        var tenant = await _app.CreateTenantAsync();
        var colleague = await _app.CreateUserAsync(tenant.Id, "Employee");
        using var employee = await SignedInAsync(tenant.Employee);
        using var other = await SignedInAsync(colleague);

        // Employee: closed 8 h, then an open shift that is confirmed away (Incomplete), then a new open shift.
        _app.Time.Enqueue(Utc(2026, 12, 1, 7, 0), Utc(2026, 12, 1, 15, 0), Utc(2026, 12, 2, 7, 0), Utc(2026, 12, 3, 7, 0));
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();
        (await employee.ClockOutAsync(Guid.NewGuid())).Dispose();
        var forgotten = await (await employee.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        (await employee.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: forgotten.Id)).Dispose();
        // Colleague: closed 4 h 30 min.
        _app.Time.Enqueue(Utc(2026, 12, 2, 8, 0), Utc(2026, 12, 2, 12, 30));
        (await other.ClockInAsync(Guid.NewGuid())).Dispose();
        (await other.ClockOutAsync(Guid.NewGuid())).Dispose();
        // Another tenant's shift in the same period must not appear.
        var otherTenant = await _app.CreateTenantAsync();
        using (var stranger = await SignedInAsync(otherTenant.Employee))
            (await stranger.ClockInAsync(Guid.NewGuid())).Dispose();

        using var admin = await SignedInAsync(tenant.Admin);
        var report = await admin.GetJsonAsync<AttendanceReport>("/api/reports/attendance?from=2026-12-01&to=2026-12-31");

        Assert.Equal("Europe/Zurich", report.TimeZoneId);
        Assert.Equal(4, report.Shifts.Count); // employee: closed, incomplete, open; colleague: closed
        Assert.All(report.Shifts, s => Assert.Contains(s.EmployeeId, new[] { tenant.Employee.Id, colleague.Id }));
        var mine = report.Employees.Single(e => e.EmployeeId == tenant.Employee.Id);
        Assert.Equal((1, 1, 1, TimeSpan.FromHours(8)), (mine.ClosedShifts, mine.OpenShifts, mine.IncompleteShifts, mine.WorkedTime));
        Assert.Equal(TimeSpan.FromHours(4.5), report.Employees.Single(e => e.EmployeeId == colleague.Id).WorkedTime);
        Assert.Null(report.Shifts.Single(s => s.Shift.Id == forgotten.Id).Shift.Duration);
        Assert.Equal(tenant.Employee.Email, report.Shifts.First(s => s.EmployeeId == tenant.Employee.Id).EmployeeEmail);

        var filtered = await admin.GetJsonAsync<AttendanceReport>($"/api/reports/attendance?from=2026-12-01&to=2026-12-31&employeeId={colleague.Id}");
        Assert.Equal(colleague.Id, Assert.Single(filtered.Shifts).EmployeeId);
    }

    [Fact]
    public async Task Report_is_for_company_admins_of_the_same_tenant_only()
    {
        var tenant = await _app.CreateTenantAsync();
        var otherTenant = await _app.CreateTenantAsync();

        using var employee = await SignedInAsync(tenant.Employee);
        using (var response = await employee.GetAsync("/api/reports/attendance?from=2026-12-01&to=2026-12-31"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var admin = await SignedInAsync(tenant.Admin);
        using (var response = await admin.GetAsync($"/api/reports/attendance?from=2026-12-01&to=2026-12-31&employeeId={otherTenant.Employee.Id}"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/reports/attendance?from=2026-12-31&to=2026-12-01")]
    [InlineData("/api/reports/attendance?from=2026-01-01&to=2027-01-02")] // 367 days; 366 is the maximum
    [InlineData("/api/reports/attendance?to=2026-12-01")]
    [InlineData("/api/reports/attendance?from=2026-12-01&to=not-a-date")]
    [InlineData("/api/attendance/shifts?from=2026-12-31&to=2026-12-01")]
    [InlineData("/api/attendance/shifts?from=2026-12-01")]
    // Dates whose UTC range cannot be represented (review finding 3; the test tenant is in Europe/Zurich, ahead of UTC)
    [InlineData("/api/attendance/shifts?from=9999-12-01&to=9999-12-31")]
    [InlineData("/api/reports/attendance?from=9999-12-01&to=9999-12-31")]
    [InlineData("/api/attendance/shifts?from=0001-01-01&to=0001-01-31")]
    public async Task Invalid_date_ranges_are_rejected(string url)
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_full_year_is_accepted()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.GetAsync("/api/reports/attendance?from=2028-01-01&to=2028-12-31"); // leap year, 366 days

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<ApiClient> SignedInAsync(TestUser user)
    {
        var client = _app.CreateApiClient();
        await client.SignInAsync(user.Email);
        return client;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
