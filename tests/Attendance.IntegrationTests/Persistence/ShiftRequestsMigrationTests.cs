using Attendance.Domain.Shifts;
using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Attendance.IntegrationTests.Persistence;

/// <summary>
/// The AddShiftRequests migration on a database of its own: request IDs move from the two Shifts columns into
/// ShiftRequests without losing or changing anything; conflicting data stops it; the rollback restores the columns
/// unless a closed shift has no clock-out request (a later administrator correction). Also the rollback guard of
/// AddShiftCorrections, which must not delete the audit history.
/// </summary>
public sealed class ShiftRequestsMigrationTests(SqlServerFixture db)
{
    private const string Before = "20261202064436_SeedRoles";
    private const string AddShiftRequests = "20261203172725_AddShiftRequests";
    private static readonly DateTime ClockIn = new(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _database = $"migration_{Guid.NewGuid():N}";
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _employee = Guid.NewGuid();
    private readonly Guid _otherEmployee = Guid.NewGuid();

    [Fact]
    public async Task Up_moves_every_request_id_with_its_operation_and_shift_and_changes_no_shift()
    {
        await MigrateAsync(Before);
        await AddTenantAndEmployeesAsync();
        Guid k1 = Guid.NewGuid(), k2 = Guid.NewGuid(), k3 = Guid.NewGuid(), k4 = Guid.NewGuid();
        var incomplete = await InsertOldShiftAsync(_employee, "Incomplete", k1, null, day: 0);
        var closed = await InsertOldShiftAsync(_employee, "Closed", k2, k3, day: 1);
        var current = await InsertOldShiftAsync(_employee, "Open", k4, null, day: 2);
        var other = await InsertOldShiftAsync(_otherEmployee, "Closed", k1, k2, day: 0); // same keys, other employee
        var shiftsBefore = await ShiftsAsync();

        await MigrateAsync(null);

        Assert.Equal(
            new[]
            {
                (_employee, k1, ShiftOperation.ClockIn, incomplete), (_employee, k2, ShiftOperation.ClockIn, closed),
                (_employee, k3, ShiftOperation.ClockOut, closed), (_employee, k4, ShiftOperation.ClockIn, current),
                (_otherEmployee, k1, ShiftOperation.ClockIn, other), (_otherEmployee, k2, ShiftOperation.ClockOut, other),
            }.OrderBy(r => r.Item1).ThenBy(r => r.Item2),
            (await RequestsAsync()).OrderBy(r => r.Item1).ThenBy(r => r.Item2));
        Assert.Equal(shiftsBefore, await ShiftsAsync());
        Assert.False(await ColumnExistsAsync("ClockInRequestId"));
        Assert.False(await ColumnExistsAsync("ClockOutRequestId"));
    }

    [Fact]
    public async Task Up_stops_and_changes_nothing_when_a_request_id_is_stored_for_both_operations()
    {
        await MigrateAsync(Before);
        await AddTenantAndEmployeesAsync();
        var key = Guid.NewGuid();
        await InsertOldShiftAsync(_employee, "Closed", Guid.NewGuid(), key, day: 0); // the cross-operation race, scenario A
        await InsertOldShiftAsync(_employee, "Open", key, null, day: 1);
        var shiftsBefore = await ShiftsAsync();

        var error = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(null));

        Assert.Equal(50001, error.Number);
        Assert.Contains("1 request ID(s) are stored as both", error.Message);
        Assert.Equal(Before, await LastMigrationAsync());
        Assert.True(await ColumnExistsAsync("ClockOutRequestId"));
        Assert.False(await TableExistsAsync("ShiftRequests"));
        Assert.Equal(shiftsBefore, await ShiftsAsync());
    }

    [Fact]
    public async Task Down_restores_the_columns_from_ShiftRequests()
    {
        await MigrateAsync(Before);
        await AddTenantAndEmployeesAsync();
        Guid k1 = Guid.NewGuid(), k2 = Guid.NewGuid();
        var shift = await InsertOldShiftAsync(_employee, "Closed", k1, k2, day: 0);
        await MigrateAsync(null);

        await MigrateAsync(Before);

        await using var ctx = Context();
        var restored = Assert.Single(await ctx.Database
            .SqlQuery<RequestColumns>($"SELECT ClockInRequestId, ClockOutRequestId FROM Shifts WHERE Id = {shift}")
            .ToListAsync(Ct));
        Assert.Equal(new RequestColumns(k1, k2), restored);
        Assert.False(await TableExistsAsync("ShiftRequests"));
    }

    [Fact]
    public async Task Down_stops_and_changes_nothing_when_a_closed_shift_has_no_clock_out_request()
    {
        await MigrateAsync(Before);
        await AddTenantAndEmployeesAsync();
        var shift = await InsertOldShiftAsync(_employee, "Closed", Guid.NewGuid(), Guid.NewGuid(), day: 0);
        await MigrateAsync(null);
        // A shift closed without a client clock-out, as a later administrator correction would leave it.
        await using (var ctx = Context())
            await ctx.Database.ExecuteSqlAsync($"DELETE FROM ShiftRequests WHERE ShiftId = {shift} AND Operation = N'ClockOut'", Ct);

        var error = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(Before));

        Assert.Equal(50003, error.Number);
        Assert.NotEqual(Before, await LastMigrationAsync());
        Assert.True(await TableExistsAsync("ShiftRequests"));
        Assert.False(await ColumnExistsAsync("ClockInRequestId"));
    }

    [Fact]
    public async Task Rolling_back_AddShiftCorrections_stops_while_corrections_exist()
    {
        await MigrateAsync(null);
        await AddTenantAndEmployeesAsync();
        var shift = Guid.NewGuid();
        await using (var ctx = Context())
            await ctx.Database.ExecuteSqlAsync($"""
                INSERT INTO Shifts (Id, TenantId, EmployeeId, Status, ClockInUtc, ClockInSource) VALUES ({shift}, {_tenant}, {_employee}, N'Incomplete', {ClockIn}, N'TestSource');
                INSERT INTO ShiftCorrections (Id, TenantId, EmployeeId, ShiftId, CorrectedByUserId, CorrectedAtUtc, Reason, PreviousStatus, PreviousClockInUtc, PreviousClockInSource, ClockInUtc, ClockOutUtc)
                VALUES ({Guid.NewGuid()}, {_tenant}, {_employee}, {shift}, {_otherEmployee}, {ClockIn.AddDays(1)}, N'Reason', N'Incomplete', {ClockIn}, N'TestSource', {ClockIn}, {ClockIn.AddHours(8)});
                """, Ct);

        var error = await Assert.ThrowsAsync<SqlException>(() => MigrateAsync(AddShiftRequests));

        Assert.Equal(50004, error.Number);
        Assert.True(await TableExistsAsync("ShiftCorrections"));
    }

    private sealed record RequestColumns(Guid ClockInRequestId, Guid? ClockOutRequestId);

    private AttendanceDbContext Context() => db.CreateContext(tenantId: null, _database);

    private async Task MigrateAsync(string? target)
    {
        await using var ctx = Context();
        var migrator = ctx.GetService<IMigrator>();
        await migrator.MigrateAsync(target ?? ctx.Database.GetMigrations().Last(), cancellationToken: Ct);
    }

    private async Task AddTenantAndEmployeesAsync()
    {
        await using var ctx = Context();
        ctx.Tenants.Add(new Tenant(_tenant, $"Tenant {_tenant:N}", "Europe/Zurich"));
        foreach (var id in new[] { _employee, _otherEmployee })
            ctx.Users.Add(new AppUser { Id = id, TenantId = _tenant, FullName = "Employee", UserName = $"{id:N}", SecurityStamp = $"{id:N}" });
        await ctx.SaveChangesAsync(Ct);
    }

    /// <summary>A shift in the schema before AddShiftRequests, with its request IDs in the two columns.</summary>
    private async Task<Guid> InsertOldShiftAsync(Guid employee, string status, Guid clockInKey, Guid? clockOutKey, int day)
    {
        var id = Guid.NewGuid();
        var clockIn = ClockIn.AddDays(day);
        DateTime? clockOut = status == "Closed" ? clockIn.AddHours(8) : null;
        string? clockOutSource = clockOut is null ? null : "TestSource";
        await using var ctx = Context();
        await ctx.Database.ExecuteSqlAsync($"""
            INSERT INTO Shifts (Id, TenantId, EmployeeId, Status, ClockInUtc, ClockInSource, ClockInRequestId, ClockOutUtc, ClockOutSource, ClockOutRequestId)
            VALUES ({id}, {_tenant}, {employee}, {status}, {clockIn}, {"TestSource"}, {clockInKey}, {clockOut}, {clockOutSource}, {clockOutKey})
            """, Ct);
        return id;
    }

    private async Task<List<string>> ShiftsAsync()
    {
        await using var ctx = Context();
        return await ctx.Database.SqlQuery<string>($"""
            SELECT CONCAT(Id, '|', TenantId, '|', EmployeeId, '|', Status COLLATE DATABASE_DEFAULT, '|', CONVERT(nvarchar(40), ClockInUtc, 126), '|', ClockInSource, '|',
                          CONVERT(nvarchar(40), ClockOutUtc, 126), '|', ClockOutSource) AS Value
            FROM Shifts
            """).OrderBy(v => v).ToListAsync(Ct);
    }

    private async Task<List<(Guid, Guid, ShiftOperation, Guid)>> RequestsAsync()
    {
        await using var ctx = db.CreateContext(_tenant, _database);
        return (await ctx.ShiftRequests.AsNoTracking().ToListAsync(Ct))
            .Select(r => (r.EmployeeId, r.RequestId, r.Operation, r.ShiftId)).ToList();
    }

    private async Task<bool> ColumnExistsAsync(string column)
    {
        await using var ctx = Context();
        return await ctx.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = 'Shifts' AND COLUMN_NAME = {column}").SingleAsync(Ct) == 1;
    }

    private async Task<bool> TableExistsAsync(string table)
    {
        await using var ctx = Context();
        return await ctx.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = {table}").SingleAsync(Ct) == 1;
    }

    private async Task<string> LastMigrationAsync()
    {
        await using var ctx = Context();
        return (await ctx.Database.GetAppliedMigrationsAsync(Ct)).Last();
    }
}
