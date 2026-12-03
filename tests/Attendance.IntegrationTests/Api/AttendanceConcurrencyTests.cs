using System.Net;
using Attendance.Domain.Shifts;
using Attendance.IntegrationTests.Persistence;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// Races resolved by the database: the open-shift index, the request-ID indexes and the row version.
/// The time provider waits briefly before answering, so the requests are inside the operation at the same time.
/// </summary>
public sealed class AttendanceConcurrencyTests(SqlServerFixture db) : IAsyncDisposable
{
    private const int Parallel = 10;
    private readonly AppFactory _app = new(db);

    [Fact]
    public async Task Parallel_clock_ins_with_different_request_ids_open_exactly_one_shift()
    {
        var (tenant, client) = await EmployeeAsync();

        var responses = await RaceAsync(_ => client.ClockInAsync(Guid.NewGuid()));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var refused in responses.Where(r => r.StatusCode != HttpStatusCode.OK))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("confirmation_required", await refused.ProblemCodeAsync());
        }
        var shift = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal(ShiftStatus.Open, shift.Status);
    }

    [Fact]
    public async Task Parallel_clock_ins_with_the_same_request_id_return_the_same_shift_and_store_one()
    {
        var (tenant, client) = await EmployeeAsync();
        var requestId = Guid.NewGuid();

        var responses = await RaceAsync(_ => client.ClockInAsync(requestId));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var ids = await Task.WhenAll(responses.Select(async r => (await r.ReadShiftAsync()).Id));
        var stored = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.All(ids, id => Assert.Equal(stored.Id, id));
        var request = Assert.Single(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal((requestId, ShiftOperation.ClockIn, stored.Id), (request.RequestId, request.Operation, request.ShiftId));
    }

    [Fact]
    public async Task Parallel_clock_outs_with_different_request_ids_close_the_shift_once()
    {
        var (tenant, client) = await EmployeeAsync();
        var open = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var requestIds = Enumerable.Range(0, Parallel).Select(_ => Guid.NewGuid()).ToArray();

        var responses = await RaceAsync(i => client.ClockOutAsync(requestIds[i], open.Id));

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        foreach (var refused in responses.Where(r => r != winner))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains(await refused.ProblemCodeAsync(), new[] { "no_open_shift", "shift_changed" });
        }
        var shift = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal(ShiftStatus.Closed, shift.Status);
        Assert.Equal((await winner.ReadShiftAsync()).ClockOutUtc, shift.ClockOutUtc);
        var clockOut = Assert.Single(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id), r => r.Operation == ShiftOperation.ClockOut);
        Assert.Contains(clockOut.RequestId, requestIds);
    }

    [Fact]
    public async Task Parallel_clock_outs_with_the_same_request_id_all_return_the_closed_shift()
    {
        var (tenant, client) = await EmployeeAsync();
        var open = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var requestId = Guid.NewGuid();

        var responses = await RaceAsync(_ => client.ClockOutAsync(requestId, open.Id));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var shift = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal(ShiftStatus.Closed, shift.Status);
        var clockOut = Assert.Single(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id), r => r.Operation == ShiftOperation.ClockOut);
        Assert.Equal((requestId, shift.Id), (clockOut.RequestId, clockOut.ShiftId));
        foreach (var response in responses)
            Assert.Equal(shift.ClockOutUtc, (await response.ReadShiftAsync()).ClockOutUtc);
    }

    [Fact]
    public async Task Two_confirmed_clock_ins_closing_the_same_shift_let_one_win()
    {
        var (tenant, client) = await EmployeeAsync();
        var old = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();

        var responses = await RaceAsync(_ => client.ClockInAsync(Guid.NewGuid(), closeOpenShiftId: old.Id), count: 2);

        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        var created = await winner.ReadShiftAsync();
        var loser = Assert.Single(responses, r => r != winner);
        Assert.Equal(HttpStatusCode.Conflict, loser.StatusCode);
        var problem = await loser.ReadProblemAsync();
        Assert.Equal("confirmation_required", problem.GetProperty("code").GetString());
        Assert.Equal(created.Id, problem.GetProperty("openShiftId").GetGuid()); // the shift that is open now

        var shifts = await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id);
        Assert.Equal(2, shifts.Count);
        Assert.Equal(ShiftStatus.Incomplete, shifts.Single(s => s.Id == old.Id).Status);
        Assert.Equal(ShiftStatus.Open, shifts.Single(s => s.Id == created.Id).Status);
    }

    private async Task<(TestTenant Tenant, ApiClient Client)> EmployeeAsync()
    {
        var tenant = await _app.CreateTenantAsync();
        var client = _app.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);
        return (tenant, client);
    }

    /// <summary>Starts the requests together; the provider holds each answer briefly so they overlap.</summary>
    private async Task<HttpResponseMessage[]> RaceAsync(Func<int, Task<HttpResponseMessage>> request, int count = Parallel)
    {
        _app.Time.BeforeAnswer = () => Task.Delay(TimeSpan.FromMilliseconds(300));
        try
        {
            using var start = new ManualResetEventSlim();
            var tasks = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
            {
                start.Wait(TestContext.Current.CancellationToken);
                return await request(i);
            })).ToArray();
            start.Set();
            return await Task.WhenAll(tasks);
        }
        finally
        {
            _app.Time.BeforeAnswer = null;
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
