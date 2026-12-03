using System.Net;
using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Attendance.IntegrationTests.Persistence;
using Microsoft.Extensions.DependencyInjection;
using static Attendance.IntegrationTests.Api.AttendanceTestSupport;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// A request ID used for one operation is refused for the other one even when the two requests race: the second
/// request's lookup ran before the first request committed. The repository below makes that lookup miss once, which
/// reproduces the interleaving deterministically; the database (ShiftRequests primary key) must then refuse the write.
/// </summary>
public sealed class CrossOperationRequestIdTests(SqlServerFixture db)
{
    private readonly MissOnce _missOnce = new();

    [Fact]
    public async Task A_clock_in_racing_a_clock_out_with_the_same_request_id_is_refused_and_writes_nothing()
    {
        await using var app = CreateApp();
        var tenant = await app.CreateTenantAsync();
        using var client = await SignedInAsync(app, tenant.Employee);
        var first = await (await client.ClockInAsync(Guid.NewGuid())).ReadShiftAsync();
        var key = Guid.NewGuid();
        (await client.ClockOutAsync(key, first.Id)).Dispose();

        _missOnce.RequestId = key; // the clock-in looked K up just before the clock-out committed
        using var clockIn = await client.ClockInAsync(key);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, clockIn.StatusCode);
        Assert.Equal("request_id_reused", await clockIn.ProblemCodeAsync());
        var shift = Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)); // no second shift
        Assert.Equal(ShiftStatus.Closed, shift.Status);
        var stored = Assert.Single(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id), r => r.RequestId == key);
        Assert.Equal((ShiftOperation.ClockOut, first.Id), (stored.Operation, stored.ShiftId));
    }

    [Fact]
    public async Task A_clock_out_racing_a_clock_in_with_the_same_request_id_is_refused_and_writes_nothing()
    {
        await using var app = CreateApp();
        var tenant = await app.CreateTenantAsync();
        using var client = await SignedInAsync(app, tenant.Employee);
        var key = Guid.NewGuid();
        var open = await (await client.ClockInAsync(key)).ReadShiftAsync();

        _missOnce.RequestId = key; // the clock-out looked K up just before the clock-in committed
        using var clockOut = await client.ClockOutAsync(key, open.Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, clockOut.StatusCode);
        Assert.Equal("request_id_reused", await clockOut.ProblemCodeAsync());
        Assert.Equal(ShiftStatus.Open, Assert.Single(await db.ShiftsInDatabaseAsync(tenant.Id, tenant.Employee.Id)).Status);
        var stored = Assert.Single(await db.RequestsInDatabaseAsync(tenant.Id, tenant.Employee.Id));
        Assert.Equal((key, ShiftOperation.ClockIn), (stored.RequestId, stored.Operation));
    }

    private AppFactory CreateApp() => new(db, services =>
    {
        var real = services.Single(d => d.ServiceType == typeof(IShiftRepository));
        services.Remove(real);
        services.AddScoped<IShiftRepository>(sp => new MissingFirstLookupRepository(
            (IShiftRepository)ActivatorUtilities.CreateInstance(sp, real.ImplementationType!), _missOnce));
    });

    private static async Task<ApiClient> SignedInAsync(AppFactory app, TestUser user)
    {
        var client = app.CreateApiClient();
        await client.SignInAsync(user.Email);
        return client;
    }

    /// <summary>The request ID whose next lookup misses, once.</summary>
    private sealed class MissOnce
    {
        private readonly Lock _lock = new();
        private Guid? _requestId;

        public Guid RequestId { set { lock (_lock) _requestId = value; } }

        public bool Take(Guid requestId)
        {
            lock (_lock)
            {
                if (_requestId != requestId)
                    return false;
                _requestId = null;
                return true;
            }
        }
    }

    private sealed class MissingFirstLookupRepository(IShiftRepository inner, MissOnce missOnce) : IShiftRepository
    {
        public Task<ShiftRequestMatch?> FindByRequestIdAsync(Guid employeeId, Guid requestId, CancellationToken cancellationToken) =>
            missOnce.Take(requestId) ? Task.FromResult<ShiftRequestMatch?>(null) : inner.FindByRequestIdAsync(employeeId, requestId, cancellationToken);

        public Task<Shift?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken) => inner.GetOpenShiftAsync(employeeId, cancellationToken);
        public Task<Shift?> GetShiftAsync(Guid shiftId, CancellationToken cancellationToken) => inner.GetShiftAsync(shiftId, cancellationToken);
        public byte[] RowVersionOf(Shift shift) => inner.RowVersionOf(shift);
        public Task<bool> HasOverlappingShiftAsync(Guid employeeId, Guid excludedShiftId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
            inner.HasOverlappingShiftAsync(employeeId, excludedShiftId, fromUtc, toUtc, cancellationToken);
        public Task<IReadOnlyList<ShiftCorrectionRow>> GetCorrectionsAsync(Guid shiftId, CancellationToken cancellationToken) =>
            inner.GetCorrectionsAsync(shiftId, cancellationToken);
        public void Add(Shift shift) => inner.Add(shift);
        public Task<SaveOutcome> SaveAsync(CancellationToken cancellationToken) => inner.SaveAsync(cancellationToken);
        public Task<IReadOnlyList<Shift>> GetEmployeeShiftsAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
            inner.GetEmployeeShiftsAsync(employeeId, fromUtc, toUtc, cancellationToken);
        public Task<IReadOnlyList<TenantShift>> GetTenantShiftsAsync(DateTime fromUtc, DateTime toUtc, Guid? employeeId, CancellationToken cancellationToken) =>
            inner.GetTenantShiftsAsync(fromUtc, toUtc, employeeId, cancellationToken);
    }
}
