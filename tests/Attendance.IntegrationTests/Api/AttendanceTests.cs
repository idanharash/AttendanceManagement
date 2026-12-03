using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Attendance.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using static Attendance.IntegrationTests.Api.AttendanceTestSupport;

namespace Attendance.IntegrationTests.Api;

public sealed class AttendanceTests(SqlServerFixture db) : IAsyncDisposable
{
    private readonly AppFactory _app = new(db);

    // ---------- Clock in and out ----------

    [Fact]
    public async Task Clock_in_and_out_store_the_provider_time_and_source_in_the_tenant_zone()
    {
        var tenant = await _app.CreateTenantAsync("Asia/Kathmandu");
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(Utc(2026, 12, 1, 3, 15), Utc(2026, 12, 1, 11, 45));

        using var clockIn = await client.ClockInAsync(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, clockIn.StatusCode);
        var opened = await clockIn.ReadShiftAsync();
        Assert.Equal("Open", opened.Status);
        Assert.Equal(Utc(2026, 12, 1, 3, 15), opened.ClockInUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromMinutes(345)), opened.ClockInLocal);
        Assert.Equal(TestTimeProvider.Source, opened.ClockInSource);
        Assert.Equal(opened.Id, (await client.GetJsonAsync<ShiftView>("/api/attendance/current")).Id);

        using var clockOut = await client.ClockOutAsync(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, clockOut.StatusCode);
        var closed = await clockOut.ReadShiftAsync();
        Assert.Equal("Closed", closed.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 17, 30, 0, TimeSpan.FromMinutes(345)), closed.ClockOutLocal);
        Assert.Equal(TimeSpan.FromHours(8.5), closed.Duration);

        Assert.All(_app.Time.RequestedZones, z => Assert.Equal("Asia/Kathmandu", z));
        using var current = await client.GetAsync("/api/attendance/current");
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        var stored = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal((ShiftStatus.Closed, TestTimeProvider.Source, Utc(2026, 12, 1, 11, 45)), (stored.Status, stored.ClockOutSource, stored.ClockOutUtc));
    }

    [Fact]
    public async Task A_company_admin_can_clock_in_too()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.ClockInAsync(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Clock_out_without_an_open_shift_is_a_conflict()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);

        using var response = await client.ClockOutAsync(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("no_open_shift", await response.ProblemCodeAsync());
        Assert.Equal(0, _app.Time.Calls);
    }

    [Fact]
    public async Task Clock_out_is_allowed_after_any_shift_length()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(Utc(2026, 12, 1, 7, 0), Utc(2026, 12, 3, 13, 0));
        (await client.ClockInAsync(Guid.NewGuid())).Dispose();

        using var response = await client.ClockOutAsync(Guid.NewGuid());

        Assert.Equal(TimeSpan.FromHours(54), (await response.ReadShiftAsync()).Duration);
    }

    [Theory]
    [InlineData("/api/attendance/clock-in", """{"requestId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("/api/attendance/clock-in", "{}")]
    [InlineData("/api/attendance/clock-out", "{}")]
    public async Task A_missing_or_empty_request_id_is_rejected(string url, string body)
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);

        using var response = await client.Http.PostAsync(url, new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, _app.Time.Calls);
    }

    [Fact]
    public async Task Clock_in_requires_a_session_and_a_csrf_token()
    {
        using var anonymous = _app.CreateApiClient();
        await anonymous.RefreshCsrfAsync();
        using (var response = await anonymous.ClockInAsync(Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        client.Http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");
        using (var response = await client.ClockInAsync(Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
    }

    // ---------- Clock-in while a shift is open ----------

    [Fact]
    public async Task Clock_in_with_an_open_shift_asks_for_confirmation_and_changes_nothing()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(Utc(2026, 12, 1, 7, 0));
        var open = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();

        using var response = await client.ClockInAsync(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.ReadProblemAsync();
        Assert.Equal("confirmation_required", problem.GetProperty("code").GetString());
        Assert.Equal(open.Id, problem.GetProperty("openShiftId").GetGuid());
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.FromHours(1)), problem.GetProperty("openShiftClockInLocal").GetDateTimeOffset());
        Assert.Equal(1, _app.Time.Calls); // the refused request did not ask the provider
        Assert.Equal(ShiftStatus.Open, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);
    }

    [Fact]
    public async Task Confirmed_clock_in_marks_the_open_shift_incomplete_and_opens_a_new_one()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var old = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();

        using var response = await client.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: old.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = await response.ReadShiftAsync();
        var shifts = await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id);
        Assert.Equal(2, shifts.Count);
        var incomplete = shifts.Single(s => s.Id == old.Id);
        Assert.Equal(ShiftStatus.Incomplete, incomplete.Status);
        Assert.Null(incomplete.ClockOutUtc); // no invented clock-out time
        Assert.Equal(ShiftStatus.Open, shifts.Single(s => s.Id == created.Id).Status);
    }

    [Fact]
    public async Task Confirmation_for_a_shift_that_is_not_the_open_one_is_refused()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var open = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();

        using var response = await client.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(open.Id, (await response.ReadProblemAsync()).GetProperty("openShiftId").GetGuid());
        Assert.Equal(ShiftStatus.Open, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);
    }

    [Fact]
    public async Task If_inserting_the_new_shift_fails_the_previous_shift_stays_open_and_unchanged()
    {
        // The INSERT reaches the database and then fails. The UPDATE of the old shift runs before it in the same
        // transaction, so the test proves the UPDATE is rolled back, not merely never sent.
        var commands = new ConcurrentQueue<string>();
        await using var failing = new AppFactory(db, s => s.AddSingleton<IInterceptor>(new FailAfterShiftInsert(commands)));
        var tenant = await _app.CreateTenantAsync();
        var old = await db.AddOpenShiftAsync(tenant.Id, tenant.Employee.Id);
        var rowVersionBefore = await db.RowVersionAsync(tenant.Id, old.Id);
        using var client = failing.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);

        using var response = await client.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: old.Id);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var stored = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal((old.Id, ShiftStatus.Open), (stored.Id, stored.Status));
        Assert.Equal(rowVersionBefore, await db.RowVersionAsync(tenant.Id, old.Id));

        // Order: the UPDATE that releases the open-shift index runs before the INSERT that takes it.
        var sql = string.Join("\n", commands);
        var update = sql.IndexOf("UPDATE [Shifts]", StringComparison.Ordinal);
        var insert = sql.IndexOf("INSERT INTO [Shifts]", StringComparison.Ordinal);
        Assert.True(update >= 0 && insert > update, $"Expected UPDATE before INSERT, got:\n{sql}");
    }

    // ---------- Idempotency ----------

    [Fact]
    public async Task Replayed_clock_in_and_out_return_the_stored_shift_without_asking_the_provider()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var clockInId = Guid.NewGuid();
        var clockOutId = Guid.NewGuid();
        var opened = await (await client.ClockInAsync(clockInId)).ReadShiftAsync();
        var closed = await (await client.ClockOutAsync(clockOutId)).ReadShiftAsync();
        var calls = _app.Time.Calls;

        _app.Time.Unavailable = true; // a replay succeeds even when both providers are down
        using var replayIn = await client.ClockInAsync(clockInId);
        using var replayOut = await client.ClockOutAsync(clockOutId);

        Assert.Equal(HttpStatusCode.OK, replayIn.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replayOut.StatusCode);
        Assert.Equal(closed, await replayIn.ReadShiftAsync()); // the shift as it is now
        Assert.Equal(closed, await replayOut.ReadShiftAsync());
        Assert.Equal(opened.Id, closed.Id);
        Assert.Equal(calls, _app.Time.Calls);
        Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
    }

    // ---------- Clock-out names the shift it closes (independent review, Phase 7) ----------

    [Fact]
    public async Task A_late_clock_out_retry_cannot_close_a_newer_shift()
    {
        var tenant = await _app.CreateTenantAsync();
        using var deviceA = await SignedInAsync(tenant.Employee);
        using var deviceB = await SignedInAsync(tenant.Employee);
        var first = await (await deviceA.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var pendingOnA = Guid.NewGuid(); // device A's clock-out of the first shift; it never reached the server
        (await deviceB.ClockOutAsync(Guid.NewGuid(), first.Id)).Dispose();
        var second = await (await deviceB.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var rowVersion = await db.RowVersionAsync(tenant.Id, second.Id);
        var calls = _app.Time.Calls;

        using var retry = await deviceA.ClockOutAsync(pendingOnA, first.Id);

        Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
        Assert.Equal("shift_changed", await retry.ProblemCodeAsync());
        Assert.Equal(calls, _app.Time.Calls);
        Assert.Equal(rowVersion, await db.RowVersionAsync(tenant.Id, second.Id));
        var stored = (await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Single(s => s.Id == second.Id);
        Assert.Equal(ShiftStatus.Open, stored.Status);
        Assert.DoesNotContain(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id),
            r => r.ShiftId == second.Id && r.Operation == ShiftOperation.ClockOut);
    }

    [Fact]
    public async Task A_clock_out_that_succeeded_is_replayed_even_after_a_newer_shift_opened()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var first = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var clockOutId = Guid.NewGuid();
        var closed = await (await client.ClockOutAsync(clockOutId, first.Id)).ReadShiftAsync(); // response lost
        var second = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var calls = _app.Time.Calls;

        using var replay = await client.ClockOutAsync(clockOutId, first.Id); // the retry finds its stored result first

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(closed, await replay.ReadShiftAsync());
        Assert.Equal(calls, _app.Time.Calls);
        Assert.Equal(second.Id, await client.OpenShiftIdAsync());
    }

    [Theory]
    [InlineData("""{"requestId":"6d1f8a52-35c3-4a8e-9e3b-2f0d6a1c9b11"}""")]
    [InlineData("""{"requestId":"6d1f8a52-35c3-4a8e-9e3b-2f0d6a1c9b11","expectedShiftId":null}""")]
    [InlineData("""{"requestId":"6d1f8a52-35c3-4a8e-9e3b-2f0d6a1c9b11","expectedShiftId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"requestId":"6d1f8a52-35c3-4a8e-9e3b-2f0d6a1c9b11","expectedShiftId":"not-a-guid"}""")]
    public async Task A_missing_or_invalid_expected_shift_id_is_rejected(string body)
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var open = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var calls = _app.Time.Calls;

        using var response = await client.Http.PostAsync("/api/attendance/clock-out",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(calls, _app.Time.Calls);
        Assert.Equal(open.Id, await client.OpenShiftIdAsync());
    }

    [Fact]
    public async Task A_request_id_used_for_the_other_operation_is_unprocessable()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var clockInId = Guid.NewGuid();
        var clockOutId = Guid.NewGuid();
        (await client.ClockInAsync(clockInId)).Dispose();

        using (var response = await client.ClockOutAsync(clockInId))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("request_id_reused", await response.ProblemCodeAsync());
        }

        (await client.ClockOutAsync(clockOutId)).Dispose();
        using (var response = await client.ClockInAsync(clockOutId))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(ShiftStatus.Closed, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);
    }

    [Fact]
    public async Task Request_ids_are_scoped_to_the_tenant_and_the_employee()
    {
        // The same request ID used by another employee of the same tenant and by an employee of another tenant
        // is a new request for each of them, never a replay of someone else's shift.
        var tenant = await _app.CreateTenantAsync();
        var colleague = await _app.CreateUserAsync(tenant.Id, "Employee");
        var otherTenant = await _app.CreateTenantAsync();
        var requestId = Guid.NewGuid();

        var ids = new List<Guid>();
        foreach (var user in new[] { tenant.Employee, colleague, otherTenant.Employee })
        {
            using var client = await SignedInAsync(user);
            using var response = await client.ClockInAsync(requestId);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            ids.Add((await response.ReadShiftAsync()).Id);
        }

        Assert.Equal(3, ids.Distinct().Count());
        Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, colleague.Id));
        Assert.Single(await db.ShiftsInDatabaseAsync(otherTenant.Id, otherTenant.Employee.Id));
    }

    // ---------- Time provider failures ----------

    [Fact]
    public async Task When_no_time_is_available_nothing_is_written_and_the_same_request_can_be_retried()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        var requestId = Guid.NewGuid();
        _app.Time.Unavailable = true;

        using (var response = await client.ClockInAsync(requestId))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("time_unavailable", await response.ProblemCodeAsync());
        }
        Assert.Empty(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));

        _app.Time.Unavailable = false;
        using (var retry = await client.ClockInAsync(requestId))
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);

        _app.Time.Unavailable = true;
        var clockOutId = Guid.NewGuid();
        using (var response = await client.ClockOutAsync(clockOutId))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(ShiftStatus.Open, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);
    }

    [Fact]
    public async Task A_clock_out_time_earlier_than_the_clock_in_is_refused_and_can_be_retried()
    {
        // The two providers' clocks can differ: clock-in from one, an earlier clock-out from the other.
        var tenant = await _app.CreateTenantAsync();
        using var client = await SignedInAsync(tenant.Employee);
        _app.Time.Enqueue(Utc(2026, 12, 1, 7, 0), Utc(2026, 12, 1, 6, 59), Utc(2026, 12, 1, 15, 0));
        (await client.ClockInAsync(Guid.NewGuid())).Dispose();
        var clockOutId = Guid.NewGuid();

        using (var response = await client.ClockOutAsync(clockOutId))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("time_inconsistent", await response.ProblemCodeAsync());
        }
        Assert.Equal(ShiftStatus.Open, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);

        using var retry = await client.ClockOutAsync(clockOutId);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(TimeSpan.FromHours(8), (await retry.ReadShiftAsync()).Duration);
    }

    // ---------- Helpers ----------

    private async Task<ApiClient> SignedInAsync(TestUser user)
    {
        var client = _app.CreateApiClient();
        await client.SignInAsync(user.Email);
        return client;
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Records every command; lets a command that inserts a shift run, then fails it.</summary>
    private sealed class FailAfterShiftInsert(ConcurrentQueue<string> commands) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            commands.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            commands.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) =>
            IsShiftInsert(command) ? throw new InvalidOperationException("Simulated failure after the shift insert.") : ValueTask.FromResult(result);

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            IsShiftInsert(command) ? throw new InvalidOperationException("Simulated failure after the shift insert.") : ValueTask.FromResult(result);

        private static bool IsShiftInsert(DbCommand command) => command.CommandText.Contains("INSERT INTO [Shifts]", StringComparison.Ordinal);
    }
}
