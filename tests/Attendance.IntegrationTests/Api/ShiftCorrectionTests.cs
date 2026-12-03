using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Persistence;
using Attendance.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Attendance.IntegrationTests.Api.AttendanceTestSupport;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// Administrator corrections through the API: audit history with the original values, the server clock (never the time
/// providers), local wall times, the row version against concurrent changes, authorization and tenant isolation.
/// </summary>
public sealed class ShiftCorrectionTests : IAsyncDisposable
{
    // The server clock in these tests. Shifts are clocked from 2026-12-01 07:00 UTC (TestTimeProvider), 08:00 in Zurich.
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly SqlServerFixture _db;
    private readonly AppFactory _app;
    private readonly FixedClock _clock = new(Now);
    private Action<Guid>? _afterShiftLoaded;

    public ShiftCorrectionTests(SqlServerFixture db)
    {
        _db = db;
        _app = new AppFactory(db, services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(_clock);
            // Lets a test change the shift after the service has read it and before it saves.
            var inner = services.Single(d => d.ServiceType == typeof(IShiftRepository));
            services.Remove(inner);
            services.AddScoped<IShiftRepository>(sp => new AfterLoadRepository(
                (IShiftRepository)ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!), id => _afterShiftLoaded?.Invoke(id)));
        });
    }

    [Fact]
    public async Task Correcting_an_incomplete_shift_closes_it_keeps_the_original_values_and_works_without_time_providers()
    {
        var tenant = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant); // clock-in 2026-12-01 08:00:00 Zurich
        using var admin = await SignedInAsync(tenant.Admin);
        _app.Time.Unavailable = true;
        var calls = _app.Time.Calls;

        using var response = await CorrectAsync(admin, shiftId, "2026-12-01T07:30", "2026-12-01T16:45", "  Forgot to clock out  ",
            await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var corrected = await response.Content.ReadFromJsonAsync<CorrectedShift>(Ct);
        Assert.Equal("Closed", corrected!.Shift.Status);
        Assert.Equal((Utc(2026, 12, 1, 6, 30), Shift.CorrectionSource), (corrected.Shift.ClockInUtc, corrected.Shift.ClockInSource));
        Assert.Equal((Utc(2026, 12, 1, 15, 45), Shift.CorrectionSource), (corrected.Shift.ClockOutUtc!.Value, corrected.Shift.ClockOutSource));
        Assert.Equal(_app.Time.Calls, calls); // no time provider call

        var audit = Assert.Single(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
        Assert.Equal((tenant.Admin.Id, Now.UtcDateTime, "Forgot to clock out"), (audit.CorrectedByUserId, audit.CorrectedAtUtc, audit.Reason));
        Assert.Equal((ShiftStatus.Incomplete, Utc(2026, 12, 1, 7), TestTimeProvider.Source, (DateTime?)null, (string?)null),
            (audit.PreviousStatus, audit.PreviousClockInUtc, audit.PreviousClockInSource, audit.PreviousClockOutUtc, audit.PreviousClockOutSource));
        Assert.Equal((Utc(2026, 12, 1, 6, 30), Utc(2026, 12, 1, 15, 45)), (audit.ClockInUtc, audit.ClockOutUtc));

        // The report now counts it as a closed shift.
        var report = await admin.GetJsonAsync<AttendanceReport>("/api/reports/attendance?from=2026-12-01&to=2026-12-31");
        var total = Assert.Single(report.Employees, e => e.EmployeeId == tenant.Employee.Id);
        Assert.Equal((1, 0, TimeSpan.FromHours(9.25)), (total.ClosedShifts, total.IncompleteShifts, total.WorkedTime));
    }

    [Fact]
    public async Task A_second_correction_uses_the_returned_row_version_and_the_history_keeps_both()
    {
        var tenant = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant);
        using var admin = await SignedInAsync(tenant.Admin);

        using var first = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "First", await ReportRowVersionAsync(admin, shiftId));
        var version = Convert.ToBase64String((await first.Content.ReadFromJsonAsync<CorrectedShift>(Ct))!.RowVersion);
        _clock.Now = Now.AddMinutes(5);
        using var second = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T16:00", "Second", version);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var shift = (await second.Content.ReadFromJsonAsync<CorrectedShift>(Ct))!.Shift;
        Assert.Equal(TestTimeProvider.Source, shift.ClockInSource); // 08:00 was never changed
        var history = await admin.GetJsonAsync<List<ShiftCorrectionView>>($"/api/shifts/{shiftId}/corrections");
        Assert.Equal(["Second", "First"], history.Select(h => h.Reason));
        Assert.Equal("Incomplete", history[1].PreviousStatus); // the first correction keeps the original values
        Assert.Equal(TestTimeProvider.Source, history[1].PreviousClockInSource);
        Assert.Equal(("Closed", Shift.CorrectionSource), (history[0].PreviousStatus, history[0].PreviousClockOutSource));
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T17:00:00+01:00"), history[0].PreviousClockOutLocal);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 13, 5, 0, TimeSpan.FromHours(1)), history[0].CorrectedAtLocal);
        Assert.Equal(tenant.Admin.Id, history[0].CorrectedByUserId);
    }

    [Fact]
    public async Task A_stale_row_version_or_a_repeated_request_is_refused_and_changes_nothing()
    {
        var tenant = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant);
        using var admin = await SignedInAsync(tenant.Admin);
        var version = await ReportRowVersionAsync(admin, shiftId);
        (await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Once", version)).Dispose();

        using var repeated = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Once", version);
        using var stale = await CorrectAsync(admin, shiftId, "2026-12-01T09:00", "2026-12-01T17:00", "Other admin", version);

        Assert.Equal((HttpStatusCode.Conflict, "shift_changed"), (repeated.StatusCode, await repeated.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.Conflict, "shift_changed"), (stale.StatusCode, await stale.ProblemCodeAsync()));
        Assert.Single(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
        Assert.Equal(Utc(2026, 12, 1, 7), (await _db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Single(s => s.Id == shiftId).ClockInUtc);
    }

    [Fact]
    public async Task A_change_saved_between_reading_and_saving_the_shift_is_detected_by_the_row_version()
    {
        var tenant = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant);
        using var admin = await SignedInAsync(tenant.Admin);
        var version = await ReportRowVersionAsync(admin, shiftId);
        // After the service has read the shift (with the expected version), another writer updates the row.
        _afterShiftLoaded = id =>
        {
            using var other = _db.CreateContext(tenant.Id);
            other.Database.ExecuteSql($"UPDATE Shifts SET Status = Status WHERE Id = {id}");
        };

        using var response = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Racing", version);

        Assert.Equal((HttpStatusCode.Conflict, "shift_changed"), (response.StatusCode, await response.ProblemCodeAsync()));
        Assert.Empty(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
        Assert.Equal(ShiftStatus.Incomplete, (await _db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Single(s => s.Id == shiftId).Status);
    }

    public static TheoryData<string?, string?, string?, string?, string> InvalidRequests => new()
    {
        // clock-in, clock-out, reason, row version ("current" = the shift's), field with the error
        { "2026-12-01T08:00", "2026-12-01T07:59", "Reason", "current", "clockOutLocal" },        // clock-out before clock-in
        { "2026-12-10T12:00", "2026-12-10T13:01", "Reason", "current", "clockOutLocal" },        // in the future (13:00 local is now)
        { "2026-12-01T08:00", "2026-12-01T17:00", " ", "current", "Reason" },                  // [Required] rejects whitespace
        { "2026-12-01T08:00", "2026-12-01T17:00", null, "current", "Reason" },
        { "2026-12-01T08:00", "2026-12-01T17:00", new string('x', 501), "current", "reason" },
        { "2026-03-29T02:30", "2026-03-29T09:00", "Reason", "current", "clockInLocal" },         // skipped by DST in Zurich
        { "2026-10-25T02:30", "2026-10-25T09:00", "Reason", "current", "clockInLocal" },         // repeated by DST in Zurich
        { "2026-12-01T08:00+01:00", "2026-12-01T17:00", "Reason", "current", "clockInLocal" },   // an offset is not a local time
        { "2026-12-01T08:00", null, "Reason", "current", "ClockOutLocal" },
        { "2026-12-01T08:00", "2026-12-01T17:00", "Reason", null, "ExpectedRowVersion" },
        { "2026-12-01T08:00", "2026-12-01T17:00", "Reason", "not base64!", "$.expectedRowVersion" },
        { "2026-12-01T08:00", "2026-12-01T17:00", "Reason", "", "expectedRowVersion" },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task An_invalid_correction_is_rejected_with_the_field_and_changes_nothing(
        string? clockIn, string? clockOut, string? reason, string? version, string field)
    {
        var tenant = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant);
        using var admin = await SignedInAsync(tenant.Admin);
        if (version == "current")
            version = await ReportRowVersionAsync(admin, shiftId);

        using var response = await CorrectAsync(admin, shiftId, clockIn, clockOut, reason, version);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ReadProblemAsync()).GetProperty("errors").TryGetProperty(field, out _), field);
        Assert.Empty(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
    }

    // Regression (Phase 8.3 end-to-end check): the UI's datetime-local input has minute precision, so a time the admin
    // did not edit came back rounded and was stored as a correction. The unchanged time is sent with its seconds and
    // keeps its stored instant and source, also in the hour repeated by the autumn DST change.
    [Theory]
    [InlineData("2026-12-01T07:00:10.123Z", "2026-12-01T08:00:10.123", "2026-12-01T17:00")]
    [InlineData("2026-10-25T01:30:00Z", "2026-10-25T02:30:00", "2026-10-25T09:00")] // 02:30 +01:00, the second 02:30
    public async Task A_clock_in_sent_back_unchanged_keeps_its_exact_time_and_source(string clockInUtc, string sentBack, string clockOut)
    {
        var tenant = await _app.CreateTenantAsync();
        var original = DateTime.Parse(clockInUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var shiftId = await IncompleteShiftAsync(tenant, original);
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await CorrectAsync(admin, shiftId, sentBack, clockOut, "Clock-out only", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var shift = (await response.Content.ReadFromJsonAsync<CorrectedShift>(Ct))!.Shift;
        Assert.Equal((original, TestTimeProvider.Source), (shift.ClockInUtc, shift.ClockInSource));
        Assert.Equal(Shift.CorrectionSource, shift.ClockOutSource);
    }

    [Fact]
    public async Task A_correction_that_changes_nothing_is_rejected()
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();  // 07:00:00 UTC
        (await employee.ClockOutAsync(Guid.NewGuid())).Dispose(); // 07:00:01 UTC
        var shiftId = (await _db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Single().Id;
        using var admin = await SignedInAsync(tenant.Admin);
        using var first = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Real times", await ReportRowVersionAsync(admin, shiftId));

        using var same = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Again",
            Convert.ToBase64String((await first.Content.ReadFromJsonAsync<CorrectedShift>(Ct))!.RowVersion));

        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Single(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
    }

    [Fact]
    public async Task An_open_shift_cannot_be_corrected()
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();
        var shiftId = (await employee.OpenShiftIdAsync())!.Value;
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Reason", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal((HttpStatusCode.Conflict, "shift_not_correctable"), (response.StatusCode, await response.ProblemCodeAsync()));
        Assert.Equal(ShiftStatus.Open, (await _db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Single().Status);
    }

    [Fact]
    public async Task An_administrator_can_correct_their_own_shift()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);
        _app.Time.Enqueue(Utc(2026, 12, 1, 7), Utc(2026, 12, 2, 7));
        (await admin.ClockInAsync(Guid.NewGuid())).Dispose();
        (await admin.ClockInAsync(Guid.NewGuid(), await admin.OpenShiftIdAsync())).Dispose(); // the first becomes Incomplete
        var shiftId = (await _db.ShiftsInDatabaseAsync(tenant.Id, tenant.Admin.Id)).First().Id;

        using var response = await CorrectAsync(admin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Own shift", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(tenant.Admin.Id, Assert.Single(await CorrectionsInDatabaseAsync(tenant.Id, shiftId)).CorrectedByUserId);
    }

    [Fact]
    public async Task Only_admins_of_the_same_company_can_correct_or_read_corrections()
    {
        var tenant = await _app.CreateTenantAsync();
        var other = await _app.CreateTenantAsync();
        var shiftId = await IncompleteShiftAsync(tenant);
        using var admin = await SignedInAsync(tenant.Admin);
        var version = await ReportRowVersionAsync(admin, shiftId);
        using var employee = await SignedInAsync(tenant.Employee);
        using var otherAdmin = await SignedInAsync(other.Admin);

        using var byEmployee = await CorrectAsync(employee, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Reason", version);
        using var historyByEmployee = await employee.GetAsync($"/api/shifts/{shiftId}/corrections");
        using var byOtherCompany = await CorrectAsync(otherAdmin, shiftId, "2026-12-01T08:00", "2026-12-01T17:00", "Reason", version);
        using var historyByOtherCompany = await otherAdmin.GetAsync($"/api/shifts/{shiftId}/corrections");

        Assert.Equal(HttpStatusCode.Forbidden, byEmployee.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, historyByEmployee.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, "shift_not_found"), (byOtherCompany.StatusCode, await byOtherCompany.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.NotFound, historyByOtherCompany.StatusCode);
        Assert.Empty(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
    }

    [Fact]
    public async Task The_row_version_is_in_the_company_report_only()
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();

        using var mine = await employee.GetAsync("/api/attendance/shifts?from=2026-12-01&to=2026-12-31");
        using var current = await employee.GetAsync("/api/attendance/current");

        Assert.DoesNotContain("rowVersion", await mine.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("rowVersion", await current.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    // The shift corrected below: 2026-12-02 09:00-17:00 in Zurich. Its neighbour: 2026-12-03 09:00-17:00 (local times).
    public static TheoryData<string, string, HttpStatusCode> NextToAClosedShift => new()
    {
        { "2026-12-03T12:00", "2026-12-03T18:00", HttpStatusCode.Conflict }, // starts inside the neighbour
        { "2026-12-03T06:00", "2026-12-03T10:00", HttpStatusCode.Conflict }, // ends inside it
        { "2026-12-03T08:00", "2026-12-03T18:00", HttpStatusCode.Conflict }, // contains it
        { "2026-12-03T10:00", "2026-12-03T11:00", HttpStatusCode.Conflict }, // inside it
        { "2026-12-03T09:00", "2026-12-03T17:00", HttpStatusCode.Conflict }, // the same times
        { "2026-12-03T06:00", "2026-12-03T09:00", HttpStatusCode.OK },       // ends when the neighbour starts
        { "2026-12-03T17:00", "2026-12-03T20:00", HttpStatusCode.OK },       // starts when the neighbour ends
        { "2026-12-02T08:00", "2026-12-02T18:00", HttpStatusCode.OK },       // over its own previous times
    };

    [Theory]
    [MemberData(nameof(NextToAClosedShift))]
    public async Task A_correction_may_not_overlap_another_closed_shift_of_the_employee(string clockIn, string clockOut, HttpStatusCode expected)
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        var shiftId = await ClosedShiftAsync(employee, Utc(2026, 12, 2, 8), Utc(2026, 12, 2, 16));
        await ClosedShiftAsync(employee, Utc(2026, 12, 3, 8), Utc(2026, 12, 3, 16));
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await CorrectAsync(admin, shiftId, clockIn, clockOut, "Overlap check", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Conflict)
        {
            Assert.Equal("shift_overlap", await response.ProblemCodeAsync());
            Assert.Empty(await CorrectionsInDatabaseAsync(tenant.Id, shiftId));
        }
    }

    [Theory]
    [InlineData("2026-12-03T10:00", HttpStatusCode.Conflict)] // after the open shift's clock-in
    [InlineData("2026-12-03T09:00", HttpStatusCode.OK)]       // at its clock-in
    public async Task A_correction_may_not_reach_into_an_open_shift(string clockOut, HttpStatusCode expected)
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        var shiftId = await ClosedShiftAsync(employee, Utc(2026, 12, 2, 8), Utc(2026, 12, 2, 16));
        _app.Time.Enqueue(Utc(2026, 12, 3, 8));
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose(); // open since 2026-12-03 09:00 in Zurich
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await CorrectAsync(admin, shiftId, "2026-12-02T09:00", clockOut, "Overlap check", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("2026-12-03T12:00", HttpStatusCode.Conflict)] // past the incomplete shift's clock-in
    [InlineData("2026-12-03T09:00", HttpStatusCode.OK)]       // at its clock-in: an incomplete shift is only that instant
    public async Task A_correction_may_not_cover_the_clock_in_of_an_incomplete_shift(string clockOut, HttpStatusCode expected)
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        var shiftId = await ClosedShiftAsync(employee, Utc(2026, 12, 2, 8), Utc(2026, 12, 2, 16));
        _app.Time.Enqueue(Utc(2026, 12, 3, 8), Utc(2026, 12, 4, 8));
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();
        (await employee.ClockInAsync(Guid.NewGuid(), (await employee.OpenShiftIdAsync())!.Value)).Dispose(); // the 12-03 shift becomes Incomplete
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await CorrectAsync(admin, shiftId, "2026-12-02T09:00", clockOut, "Overlap check", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Shifts_of_another_employee_or_another_company_at_the_same_times_do_not_count()
    {
        var tenant = await _app.CreateTenantAsync();
        var other = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        var shiftId = await ClosedShiftAsync(employee, Utc(2026, 12, 2, 8), Utc(2026, 12, 2, 16));
        using var admin = await SignedInAsync(tenant.Admin);
        await ClosedShiftAsync(admin, Utc(2026, 12, 3, 8), Utc(2026, 12, 3, 16)); // the admin's own shift
        using (var otherEmployee = await SignedInAsync(other.Employee))
            await ClosedShiftAsync(otherEmployee, Utc(2026, 12, 3, 8), Utc(2026, 12, 3, 16));

        using var response = await CorrectAsync(admin, shiftId, "2026-12-03T09:00", "2026-12-03T17:00", "Moved", await ReportRowVersionAsync(admin, shiftId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<Guid> ClosedShiftAsync(ApiClient client, DateTime clockInUtc, DateTime clockOutUtc)
    {
        _app.Time.Enqueue(clockInUtc, clockOutUtc);
        (await client.ClockInAsync(Guid.NewGuid())).Dispose();
        var id = (await client.OpenShiftIdAsync())!.Value;
        (await client.ClockOutAsync(Guid.NewGuid(), id)).Dispose();
        return id;
    }

    /// <summary>
    /// An incomplete shift (clock-in 2026-12-01 08:00 in Zurich unless given); the employee's next shift, still open,
    /// starts a day later, so correcting the incomplete one within that day does not overlap it.
    /// </summary>
    private async Task<Guid> IncompleteShiftAsync(TestTenant tenant, DateTime? clockInUtc = null)
    {
        var clockIn = clockInUtc ?? Utc(2026, 12, 1, 7);
        _app.Time.Enqueue(clockIn, clockIn.AddDays(1));
        using var employee = await SignedInAsync(tenant.Employee);
        (await employee.ClockInAsync(Guid.NewGuid())).Dispose();
        var first = (await employee.OpenShiftIdAsync())!.Value;
        (await employee.ClockInAsync(Guid.NewGuid(), first)).Dispose(); // confirmed: the first becomes Incomplete
        return first;
    }

    private static Task<HttpResponseMessage> CorrectAsync(ApiClient client, Guid shiftId, string? clockIn, string? clockOut, string? reason, string? version) =>
        client.PostAsync($"/api/shifts/{shiftId}/correction",
            new { clockInLocal = clockIn, clockOutLocal = clockOut, reason, expectedRowVersion = version });

    private static async Task<string> ReportRowVersionAsync(ApiClient admin, Guid shiftId)
    {
        var report = await admin.GetJsonAsync<JsonElement>("/api/reports/attendance?from=2026-10-01&to=2026-12-31");
        return report.GetProperty("shifts").EnumerateArray()
            .Single(s => s.GetProperty("shift").GetProperty("id").GetGuid() == shiftId)
            .GetProperty("rowVersion").GetString()!;
    }

    private async Task<List<ShiftCorrection>> CorrectionsInDatabaseAsync(Guid tenantId, Guid shiftId)
    {
        await using var context = _db.CreateContext(tenantId);
        return await context.ShiftCorrections.AsNoTracking().Where(c => c.ShiftId == shiftId).ToListAsync(Ct);
    }

    private async Task<ApiClient> SignedInAsync(TestUser user)
    {
        var client = _app.CreateApiClient();
        await client.SignInAsync(user.Email);
        return client;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Runs a callback after a shift is loaded for a correction, before the service saves it.</summary>
    private sealed class AfterLoadRepository(IShiftRepository inner, Action<Guid> afterLoad) : IShiftRepository
    {
        public async Task<Shift?> GetShiftAsync(Guid shiftId, CancellationToken cancellationToken)
        {
            var shift = await inner.GetShiftAsync(shiftId, cancellationToken);
            afterLoad(shiftId);
            return shift;
        }

        public byte[] RowVersionOf(Shift shift) => inner.RowVersionOf(shift);
        public Task<bool> HasOverlappingShiftAsync(Guid employeeId, Guid excludedShiftId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
            inner.HasOverlappingShiftAsync(employeeId, excludedShiftId, fromUtc, toUtc, cancellationToken);
        public Task<IReadOnlyList<ShiftCorrectionRow>> GetCorrectionsAsync(Guid shiftId, CancellationToken cancellationToken) =>
            inner.GetCorrectionsAsync(shiftId, cancellationToken);
        public Task<ShiftRequestMatch?> FindByRequestIdAsync(Guid employeeId, Guid requestId, CancellationToken cancellationToken) =>
            inner.FindByRequestIdAsync(employeeId, requestId, cancellationToken);
        public Task<Shift?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken) => inner.GetOpenShiftAsync(employeeId, cancellationToken);
        public void Add(Shift shift) => inner.Add(shift);
        public Task<SaveOutcome> SaveAsync(CancellationToken cancellationToken) => inner.SaveAsync(cancellationToken);
        public Task<IReadOnlyList<Shift>> GetEmployeeShiftsAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
            inner.GetEmployeeShiftsAsync(employeeId, fromUtc, toUtc, cancellationToken);
        public Task<IReadOnlyList<TenantShift>> GetTenantShiftsAsync(DateTime fromUtc, DateTime toUtc, Guid? employeeId, CancellationToken cancellationToken) =>
            inner.GetTenantShiftsAsync(fromUtc, toUtc, employeeId, cancellationToken);
    }
}
