using Attendance.Domain.Shifts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using static Attendance.IntegrationTests.Persistence.SqlServerFixture;

namespace Attendance.IntegrationTests.Persistence;

/// <summary>The database itself enforces the attendance rules, even if application code has a bug.</summary>
public sealed class ShiftConstraintTests(SqlServerFixture db)
{
    private const int UniqueIndexViolation = 2601;
    private const int UniqueConstraintViolation = 2627;
    private const int ConstraintViolation = 547;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- One open shift per employee ----------

    [Fact]
    public async Task A_second_open_shift_for_the_same_employee_is_rejected()
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        await db.AddOpenShiftAsync(tenant, employee);

        var error = await SaveAsync(tenant, ctx => ctx.Shifts.Add(OpenShift(tenant, employee)));

        AssertSqlError(error, UniqueIndexViolation, "UX_Shifts_OneOpenShiftPerEmployee");
    }

    [Fact]
    public async Task Marking_the_open_shift_incomplete_and_opening_a_new_one_succeeds_in_one_save()
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        var previous = await db.AddOpenShiftAsync(tenant, employee);

        await using (var ctx = db.CreateContext(tenant))
        {
            var open = await ctx.Shifts.SingleAsync(s => s.Id == previous.Id, Ct);
            open.MarkIncomplete();
            ctx.Shifts.Add(OpenShift(tenant, employee, DefaultClockIn.AddDays(1)));
            await ctx.SaveChangesAsync(Ct);
        }

        await using var check = db.CreateContext(tenant);
        var statuses = await check.Shifts.Where(s => s.EmployeeId == employee)
            .OrderBy(s => s.ClockInUtc).Select(s => s.Status).ToListAsync(Ct);
        Assert.Equal([ShiftStatus.Incomplete, ShiftStatus.Open], statuses);
    }

    [Fact]
    public async Task Different_employees_can_each_have_an_open_shift()
    {
        var tenant = Guid.NewGuid();
        var employees = await db.AddTenantAndEmployeesAsync(tenant, 2);

        await db.AddOpenShiftAsync(tenant, employees[0]);
        await db.AddOpenShiftAsync(tenant, employees[1]);
    }

    // ---------- Request IDs (ShiftRequests): unique per tenant and employee across both operations ----------

    public static TheoryData<ShiftOperation, ShiftOperation> RepeatedRequestIds => new()
    {
        { ShiftOperation.ClockIn, ShiftOperation.ClockIn },
        { ShiftOperation.ClockOut, ShiftOperation.ClockOut },
        { ShiftOperation.ClockOut, ShiftOperation.ClockIn },   // the cross-operation race, scenario A (two shifts)
        { ShiftOperation.ClockIn, ShiftOperation.ClockOut },
    };

    [Theory]
    [MemberData(nameof(RepeatedRequestIds))]
    public async Task A_request_id_cannot_repeat_for_the_same_employee_whatever_the_operation(ShiftOperation first, ShiftOperation second)
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        var key = Guid.NewGuid();
        await SaveClosedShiftAsync(tenant, employee,
            clockInKey: first == ShiftOperation.ClockIn ? key : Guid.NewGuid(), clockOutKey: first == ShiftOperation.ClockOut ? key : Guid.NewGuid());

        var error = await SaveAsync(tenant, ctx =>
        {
            var next = DefaultClockIn.AddDays(1);
            var shift = OpenShift(tenant, employee, next, requestId: second == ShiftOperation.ClockIn ? key : Guid.NewGuid());
            shift.ClockOut(second == ShiftOperation.ClockOut ? key : Guid.NewGuid(), Reading(next.AddHours(8)));
            ctx.Shifts.Add(shift);
        });

        AssertSqlError(error, UniqueConstraintViolation, "PK_ShiftRequests");
    }

    [Fact]
    public async Task One_shift_cannot_use_the_same_request_id_for_its_clock_in_and_clock_out() // scenario B
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        var key = Guid.NewGuid();
        await using (var ctx = db.CreateContext(tenant))
        {
            ctx.Shifts.Add(OpenShift(tenant, employee, requestId: key));
            await ctx.SaveChangesAsync(Ct);
        }

        await using var later = db.CreateContext(tenant);
        var shift = await later.Shifts.SingleAsync(s => s.EmployeeId == employee, Ct);
        shift.ClockOut(key, Reading(DefaultClockIn.AddHours(8)));
        var error = await Record.ExceptionAsync(() => later.SaveChangesAsync(Ct));

        AssertSqlError(error, UniqueConstraintViolation, "PK_ShiftRequests");
    }

    [Fact]
    public async Task The_same_request_id_is_allowed_for_another_employee_and_another_tenant()
    {
        var key = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var employees = await db.AddTenantAndEmployeesAsync(tenant, 2);
        var (otherTenant, otherTenantEmployee) = await db.CreateTenantWithEmployeeAsync();

        await SaveClosedShiftAsync(tenant, employees[0], clockInKey: key, clockOutKey: Guid.NewGuid());
        await SaveClosedShiftAsync(tenant, employees[1], clockInKey: key, clockOutKey: Guid.NewGuid());          // other employee
        await SaveClosedShiftAsync(otherTenant, otherTenantEmployee, clockInKey: key, clockOutKey: Guid.NewGuid()); // other tenant
    }

    public static TheoryData<string, string, int, string> InvalidRequestRows => new()
    {
        // operation, employee of the request row (the shift belongs to the first employee), expected error and object
        { "ClockOut", "other employee", ConstraintViolation, "FK_ShiftRequests_Shifts_TenantId_EmployeeId_ShiftId" },
        { "ClockIn", "same employee", UniqueIndexViolation, "UX_ShiftRequests_ShiftOperation" }, // a second clock-in of the shift
        { "clockin", "same employee", ConstraintViolation, "CK_ShiftRequests_Operation" },        // wrong case
    };

    [Theory]
    [MemberData(nameof(InvalidRequestRows))]
    public async Task Request_rows_must_match_their_shift_and_be_unique_per_operation(string operation, string employeeOf, int number, string objectName)
    {
        var tenant = Guid.NewGuid();
        var employees = await db.AddTenantAndEmployeesAsync(tenant, 2);
        var shift = await db.AddOpenShiftAsync(tenant, employees[0]); // stores its clock-in request

        await using var ctx = db.CreateContext(tenantId: null);
        var employee = employeeOf == "other employee" ? employees[1] : employees[0];
        var error = await Record.ExceptionAsync(() => ctx.Database.ExecuteSqlAsync($"""
            INSERT INTO ShiftRequests (TenantId, EmployeeId, RequestId, Operation, ShiftId)
            VALUES ({tenant}, {employee}, {Guid.NewGuid()}, {operation}, {shift.Id})
            """, Ct));

        var sql = Assert.IsType<SqlException>(error);
        Assert.Equal(number, sql.Number);
        Assert.Contains(objectName, sql.Message);
    }

    public static TheoryData<string, int, string> InvalidCorrectionRows => new()
    {
        // what is wrong with the correction row, expected error and object
        { "other employee", ConstraintViolation, "FK_ShiftCorrections_Shifts_TenantId_EmployeeId_ShiftId" },
        { "admin of another tenant", ConstraintViolation, "FK_ShiftCorrections_AspNetUsers_TenantId_CorrectedByUserId" },
        { "previous status Open", ConstraintViolation, "CK_ShiftCorrections_PreviousStatus" },
        { "clock-out before clock-in", ConstraintViolation, "CK_ShiftCorrections_ClockOutNotBeforeClockIn" },
    };

    [Theory]
    [MemberData(nameof(InvalidCorrectionRows))]
    public async Task Correction_rows_must_match_their_shift_and_tenant(string invalid, int number, string objectName)
    {
        var tenant = Guid.NewGuid();
        var employees = await db.AddTenantAndEmployeesAsync(tenant, 2);
        var shift = await db.AddOpenShiftAsync(tenant, employees[0]);
        var (_, otherTenantUser) = await db.CreateTenantWithEmployeeAsync();
        var employee = invalid == "other employee" ? employees[1] : employees[0];
        var admin = invalid == "admin of another tenant" ? otherTenantUser : employees[1];
        var previousStatus = invalid == "previous status Open" ? "Open" : "Incomplete";
        var clockOut = DefaultClockIn.AddHours(invalid == "clock-out before clock-in" ? -1 : 8);

        await using var ctx = db.CreateContext(tenantId: null);
        var error = await Record.ExceptionAsync(() => ctx.Database.ExecuteSqlAsync($"""
            INSERT INTO ShiftCorrections (Id, TenantId, EmployeeId, ShiftId, CorrectedByUserId, CorrectedAtUtc, Reason,
                PreviousStatus, PreviousClockInUtc, PreviousClockInSource, ClockInUtc, ClockOutUtc)
            VALUES ({Guid.NewGuid()}, {tenant}, {employee}, {shift.Id}, {admin}, {DefaultClockIn.AddDays(1)}, {"Reason"},
                {previousStatus}, {DefaultClockIn}, {"TestSource"}, {DefaultClockIn}, {clockOut})
            """, Ct));

        var sql = Assert.IsType<SqlException>(error);
        Assert.Equal(number, sql.Number);
        Assert.Contains(objectName, sql.Message);
    }

    // ---------- Check constraints (rows written with raw SQL, bypassing the domain) ----------

    public static TheoryData<string, int?, string?> InvalidRows => new()
    {
        // status,      clock-out minutes after clock-in (null = no clock-out), expected constraint
        { "Bogus",      null, null },                                  // invalid status value
        { "open",       null, null },                                  // wrong case is also invalid
        { "Closed",     -1,   "CK_Shifts_ClockOutNotBeforeClockIn" },  // clock skew
        { "Closed",     null, "CK_Shifts_StatusMatchesClockOut" },     // closed without clock-out
        { "Open",       60,   "CK_Shifts_StatusMatchesClockOut" },     // open with clock-out
        { "Incomplete", 60,   "CK_Shifts_StatusMatchesClockOut" },     // invented clock-out time
    };

    [Theory]
    [MemberData(nameof(InvalidRows))]
    public async Task Check_constraints_reject_invalid_shift_rows(string status, int? clockOutMinutes, string? constraint)
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();

        var error = await Record.ExceptionAsync(() => InsertRawShiftAsync(tenant, employee, status, clockOutMinutes));

        var sql = Assert.IsType<SqlException>(error);
        Assert.Equal(ConstraintViolation, sql.Number);
        Assert.Contains("CHECK constraint", sql.Message);
        if (constraint is not null)
            Assert.Contains($"\"{constraint}\"", sql.Message);
    }

    [Fact]
    public async Task A_valid_raw_row_is_accepted() // proves the raw insert used above is otherwise correct
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();

        await InsertRawShiftAsync(tenant, employee, "Closed", clockOutMinutes: 60);
    }

    // ---------- Referential integrity ----------

    [Fact]
    public async Task A_shift_cannot_reference_an_employee_of_another_tenant()
    {
        var (tenant, _) = await db.CreateTenantWithEmployeeAsync();
        var (_, otherTenantEmployee) = await db.CreateTenantWithEmployeeAsync();

        var error = await SaveAsync(tenant, ctx => ctx.Shifts.Add(OpenShift(tenant, otherTenantEmployee)));

        AssertSqlError(error, ConstraintViolation, "FK_Shifts_AspNetUsers_TenantId_EmployeeId");
    }

    // ---------- Concurrency and UTC ----------

    [Fact]
    public async Task Concurrent_updates_of_the_same_shift_are_detected_by_rowversion()
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        var shift = await db.AddOpenShiftAsync(tenant, employee);

        await using var first = db.CreateContext(tenant);
        await using var second = db.CreateContext(tenant);
        var copy1 = await first.Shifts.SingleAsync(s => s.Id == shift.Id, Ct);
        var copy2 = await second.Shifts.SingleAsync(s => s.Id == shift.Id, Ct);

        copy1.ClockOut(Guid.NewGuid(), Reading(DefaultClockIn.AddHours(8)));
        await first.SaveChangesAsync(Ct);

        copy2.MarkIncomplete();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Timestamps_are_read_back_as_utc()
    {
        var (tenant, employee) = await db.CreateTenantWithEmployeeAsync();
        await SaveClosedShiftAsync(tenant, employee, Guid.NewGuid(), Guid.NewGuid());

        await using var ctx = db.CreateContext(tenant);
        var stored = await ctx.Shifts.SingleAsync(s => s.EmployeeId == employee, Ct);

        Assert.Equal(DateTimeKind.Utc, stored.ClockInUtc.Kind);
        Assert.Equal(DateTimeKind.Utc, stored.ClockOutUtc!.Value.Kind);
        Assert.Equal(DefaultClockIn, stored.ClockInUtc);
    }

    // ---------- Helpers ----------

    private static Shift OpenShift(Guid tenant, Guid employee, DateTime? clockIn = null, Guid? requestId = null) =>
        Shift.Open(tenant, employee, requestId ?? Guid.NewGuid(), Reading(clockIn ?? DefaultClockIn));

    private async Task SaveClosedShiftAsync(Guid tenant, Guid employee, Guid clockInKey, Guid clockOutKey, DateTime? clockInUtc = null)
    {
        var clockIn = clockInUtc ?? DefaultClockIn;
        var shift = OpenShift(tenant, employee, clockIn, clockInKey);
        shift.ClockOut(clockOutKey, Reading(clockIn.AddHours(8)));

        await using var ctx = db.CreateContext(tenant);
        ctx.Shifts.Add(shift);
        await ctx.SaveChangesAsync(Ct);
    }

    private async Task<Exception?> SaveAsync(Guid tenant, Action<Infrastructure.Persistence.AttendanceDbContext> change)
    {
        await using var ctx = db.CreateContext(tenant);
        change(ctx);
        return await Record.ExceptionAsync(() => ctx.SaveChangesAsync(Ct));
    }

    private async Task InsertRawShiftAsync(Guid tenant, Guid employee, string status, int? clockOutMinutes)
    {
        DateTime? clockOut = clockOutMinutes is null ? null : DefaultClockIn.AddMinutes(clockOutMinutes.Value);
        string? clockOutSource = clockOut is null ? null : "TestSource";

        await using var ctx = db.CreateContext(tenantId: null);
        await ctx.Database.ExecuteSqlAsync($"""
            INSERT INTO Shifts (Id, TenantId, EmployeeId, Status, ClockInUtc, ClockInSource, ClockOutUtc, ClockOutSource)
            VALUES ({Guid.NewGuid()}, {tenant}, {employee}, {status}, {DefaultClockIn}, {"TestSource"}, {clockOut}, {clockOutSource})
            """, Ct);
    }

    private static void AssertSqlError(Exception? error, int number, string objectName)
    {
        var update = Assert.IsType<DbUpdateException>(error);
        var sql = Assert.IsType<SqlException>(update.InnerException);
        Assert.Equal(number, sql.Number);
        Assert.Contains(objectName, sql.Message);
    }
}
