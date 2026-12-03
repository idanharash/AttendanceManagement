using Attendance.Application.Tenancy;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static Attendance.IntegrationTests.Persistence.SqlServerFixture;

namespace Attendance.IntegrationTests.Persistence;

public sealed class TenantIsolationTests(SqlServerFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---------- Reads ----------

    [Fact]
    public async Task A_tenant_sees_only_its_own_shifts()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();
        var shiftA = await db.AddOpenShiftAsync(tenantA, employeeA);

        await using var asA = db.CreateContext(tenantA);
        await using var asB = db.CreateContext(tenantB);

        Assert.NotNull(await asA.Shifts.FindAsync([shiftA.Id], Ct));
        Assert.Null(await asB.Shifts.FindAsync([shiftA.Id], Ct));
        Assert.False(await asB.Shifts.AnyAsync(s => s.EmployeeId == employeeA, Ct));
    }

    [Fact]
    public async Task Without_a_tenant_no_shifts_are_visible()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        await db.AddOpenShiftAsync(tenantA, employeeA);

        await using var noTenant = db.CreateContext(tenantId: null);

        Assert.False(await noTenant.Shifts.AnyAsync(Ct));
    }

    [Fact]
    public async Task Bulk_update_and_delete_cannot_reach_another_tenants_rows()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();
        var shiftA = await db.AddOpenShiftAsync(tenantA, employeeA);

        await using (var asB = db.CreateContext(tenantB))
        {
            var updated = await asB.Shifts.Where(s => s.Id == shiftA.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ClockInSource, "Tampered"), Ct);
            var deleted = await asB.Shifts.Where(s => s.Id == shiftA.Id).ExecuteDeleteAsync(Ct);

            Assert.Equal(0, updated);
            Assert.Equal(0, deleted);
        }

        await using var asA = db.CreateContext(tenantA);
        var stored = await asA.Shifts.SingleAsync(s => s.Id == shiftA.Id, Ct);
        Assert.Equal("TestSource", stored.ClockInSource);
    }

    // ---------- Writes of new entities ----------

    [Fact]
    public async Task Adding_a_shift_without_a_current_tenant_is_rejected()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();

        await using var noTenant = db.CreateContext(tenantId: null);
        noTenant.Shifts.Add(Shift.Open(tenantA, employeeA, Guid.NewGuid(), Reading(DefaultClockIn)));

        await Assert.ThrowsAsync<TenantIsolationException>(() => noTenant.SaveChangesAsync(Ct));
        Assert.Equal(0, await CountShiftsAsync(tenantA, employeeA));
    }

    [Fact]
    public async Task Adding_a_shift_for_another_tenant_is_rejected()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();

        await using var asB = db.CreateContext(tenantB);
        asB.Shifts.Add(Shift.Open(tenantA, employeeA, Guid.NewGuid(), Reading(DefaultClockIn)));

        await Assert.ThrowsAsync<TenantIsolationException>(() => asB.SaveChangesAsync(Ct));
        Assert.Equal(0, await CountShiftsAsync(tenantA, employeeA));
    }

    // ---------- Writes of existing entities ----------

    [Fact]
    public async Task Changing_the_tenant_of_a_shift_is_rejected()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();
        var shiftA = await db.AddOpenShiftAsync(tenantA, employeeA);

        await using var asA = db.CreateContext(tenantA);
        var shift = await asA.Shifts.SingleAsync(s => s.Id == shiftA.Id, Ct);

        // TenantId is part of the key that ShiftRequests references (Phase 8.2), so EF refuses the change itself,
        // before the tenant interceptor would.
        var error = Record.Exception(() => asA.Entry(shift).Property(s => s.TenantId).CurrentValue = tenantB);

        Assert.Contains("part of a key", Assert.IsType<InvalidOperationException>(error).Message);
        await AssertUnchangedAsync(tenantA, shiftA.Id);
    }

    public enum DetachedWrite { Update, AttachThenModify, AttachThenRemove, Remove }

    [Theory]
    [InlineData(DetachedWrite.Update)]
    [InlineData(DetachedWrite.AttachThenModify)]
    [InlineData(DetachedWrite.AttachThenRemove)]
    [InlineData(DetachedWrite.Remove)]
    public async Task A_detached_shift_of_another_tenant_cannot_be_written(DetachedWrite write)
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();
        var detached = await db.AddOpenShiftAsync(tenantA, employeeA); // its context is disposed: detached

        await using var asB = db.CreateContext(tenantB);
        Apply(asB, detached, write);

        await Assert.ThrowsAsync<TenantIsolationException>(() => asB.SaveChangesAsync(Ct));
        await AssertUnchangedAsync(tenantA, detached.Id);
    }

    [Theory]
    [InlineData(DetachedWrite.Update)]
    [InlineData(DetachedWrite.AttachThenModify)]
    [InlineData(DetachedWrite.AttachThenRemove)]
    public async Task A_forged_shift_claiming_the_current_tenant_cannot_change_another_tenants_row(DetachedWrite write)
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, _) = await db.CreateTenantWithEmployeeAsync();
        var shiftA = await db.AddOpenShiftAsync(tenantA, employeeA);

        // The attacker knows the row's ID and even its current RowVersion, and claims to own it.
        byte[] rowVersion;
        Shift forged;
        await using (var asA = db.CreateContext(tenantA))
        {
            forged = await asA.Shifts.SingleAsync(s => s.Id == shiftA.Id, Ct);
            rowVersion = asA.Entry(forged).Property<byte[]>(AttendanceDbContext.RowVersionProperty).CurrentValue;
        }
        typeof(Shift).GetProperty(nameof(Shift.TenantId))!.SetValue(forged, tenantB);

        await using var asB = db.CreateContext(tenantB);
        Apply(asB, forged, write);
        asB.Entry(forged).Property<byte[]>(AttendanceDbContext.RowVersionProperty).OriginalValue = rowVersion;

        // Passes the interceptor (it claims tenant B), but TenantId is in the UPDATE/DELETE WHERE clause.
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => asB.SaveChangesAsync(Ct));
        await AssertUnchangedAsync(tenantA, shiftA.Id);
    }

    [Fact]
    public async Task Another_tenant_can_neither_correct_a_shift_nor_see_its_corrections()
    {
        var (tenantA, employeeA) = await db.CreateTenantWithEmployeeAsync();
        var (tenantB, userB) = await db.CreateTenantWithEmployeeAsync();
        var shift = await db.AddOpenShiftAsync(tenantA, employeeA);
        await using (var asA = db.CreateContext(tenantA))
        {
            var stored = await asA.Shifts.SingleAsync(s => s.Id == shift.Id, Ct);
            stored.MarkIncomplete();
            stored.Correct(employeeA, DefaultClockIn.AddDays(1), "Own tenant", DefaultClockIn, DefaultClockIn.AddHours(8));
            await asA.SaveChangesAsync(Ct);
        }
        await using (var detachedSource = db.CreateContext(tenantA))
            shift = await detachedSource.Shifts.AsNoTracking().SingleAsync(s => s.Id == shift.Id, Ct);

        await using var asB = db.CreateContext(tenantB);
        Assert.False(await asB.ShiftCorrections.AnyAsync(c => c.ShiftId == shift.Id, Ct));
        asB.Attach(shift);
        shift.Correct(userB, DefaultClockIn.AddDays(1), "Other tenant", DefaultClockIn, DefaultClockIn.AddHours(9));
        await Assert.ThrowsAsync<TenantIsolationException>(() => asB.SaveChangesAsync(Ct));

        await using var owner = db.CreateContext(tenantA);
        Assert.Equal(DefaultClockIn.AddHours(8), (await owner.Shifts.SingleAsync(s => s.Id == shift.Id, Ct)).ClockOutUtc);
        Assert.Equal(1, await owner.ShiftCorrections.CountAsync(c => c.ShiftId == shift.Id, Ct));
    }

    private static void Apply(DbContext context, Shift shift, DetachedWrite write)
    {
        switch (write)
        {
            case DetachedWrite.Update:
                shift.MarkIncomplete();
                context.Update(shift);
                break;
            case DetachedWrite.AttachThenModify:
                context.Attach(shift);
                shift.MarkIncomplete();
                break;
            case DetachedWrite.AttachThenRemove:
                context.Attach(shift);
                context.Remove(shift);
                break;
            case DetachedWrite.Remove:
                context.Remove(shift);
                break;
        }
    }

    private async Task AssertUnchangedAsync(Guid tenantId, Guid shiftId)
    {
        await using var owner = db.CreateContext(tenantId);
        var stored = await owner.Shifts.SingleAsync(s => s.Id == shiftId, Ct);
        Assert.Equal(ShiftStatus.Open, stored.Status);
    }

    private async Task<int> CountShiftsAsync(Guid tenantId, Guid employeeId)
    {
        await using var owner = db.CreateContext(tenantId);
        return await owner.Shifts.CountAsync(s => s.EmployeeId == employeeId, Ct);
    }
}
