using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Shift persistence. Every query goes through <see cref="AttendanceDbContext.Shifts"/>, whose global query filter
/// limits it to the current tenant; employee and request ID narrow it further.
/// </summary>
internal sealed class ShiftRepository(AttendanceDbContext db) : IShiftRepository
{
    // Names from ShiftConfiguration.
    private const string OneOpenShiftIndex = "UX_Shifts_OneOpenShiftPerEmployee";
    private const string ClockOutNotBeforeClockIn = "CK_Shifts_ClockOutNotBeforeClockIn";

    public async Task<ShiftRequestMatch?> FindByRequestIdAsync(Guid employeeId, Guid requestId, CancellationToken cancellationToken) =>
        // At most one row: the primary key is (TenantId, EmployeeId, RequestId), whatever the operation.
        await db.ShiftRequests.AsNoTracking()
            .Where(r => r.EmployeeId == employeeId && r.RequestId == requestId)
            .Join(db.Shifts.AsNoTracking(), r => r.ShiftId, s => s.Id, (r, s) => new ShiftRequestMatch(s, r.Operation))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Shift?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken) =>
        await db.Shifts.SingleOrDefaultAsync(s => s.EmployeeId == employeeId && s.Status == ShiftStatus.Open, cancellationToken);

    public async Task<Shift?> GetShiftAsync(Guid shiftId, CancellationToken cancellationToken) =>
        await db.Shifts.SingleOrDefaultAsync(s => s.Id == shiftId, cancellationToken);

    public Task<bool> HasOverlappingShiftAsync(
        Guid employeeId, Guid excludedShiftId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        db.Shifts.AnyAsync(s =>
            s.EmployeeId == employeeId && s.Id != excludedShiftId && s.ClockInUtc < toUtc
            && (s.Status == ShiftStatus.Open
                || (s.Status == ShiftStatus.Closed && s.ClockOutUtc > fromUtc)
                || (s.Status == ShiftStatus.Incomplete && s.ClockInUtc > fromUtc)),
            cancellationToken);

    // The current value: as read when the shift was loaded, and the new value after a save. EF uses the value read
    // as the original value in the UPDATE's WHERE clause.
    public byte[] RowVersionOf(Shift shift) =>
        db.Entry(shift).Property<byte[]>(AttendanceDbContext.RowVersionProperty).CurrentValue
        ?? throw new InvalidOperationException("The shift has no row version; it was not loaded or saved.");

    public async Task<IReadOnlyList<ShiftCorrectionRow>> GetCorrectionsAsync(Guid shiftId, CancellationToken cancellationToken) =>
        // Users have no global filter; the join on (TenantId, Id) keeps it inside the correction's (filtered) tenant.
        await db.ShiftCorrections.AsNoTracking()
            .Where(c => c.ShiftId == shiftId)
            .OrderByDescending(c => c.CorrectedAtUtc)
            .Join(db.Users, c => new { c.TenantId, Id = c.CorrectedByUserId }, u => new { u.TenantId, u.Id },
                (c, u) => new ShiftCorrectionRow(c, u.FullName))
            .ToListAsync(cancellationToken);

    public void Add(Shift shift) => db.Shifts.Add(shift);

    public async Task<SaveOutcome> SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return SaveOutcome.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return SaveOutcome.ConcurrencyConflict;
        }
        catch (DbUpdateException ex) when (ToOutcome(ex) is { } outcome)
        {
            db.ChangeTracker.Clear();
            return outcome;
        }
    }

    public async Task<IReadOnlyList<Shift>> GetEmployeeShiftsAsync(
        Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken) =>
        await db.Shifts.AsNoTracking()
            .Where(s => s.EmployeeId == employeeId && s.ClockInUtc >= fromUtc && s.ClockInUtc < toUtc)
            .OrderBy(s => s.ClockInUtc)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TenantShift>> GetTenantShiftsAsync(
        DateTime fromUtc, DateTime toUtc, Guid? employeeId, CancellationToken cancellationToken)
    {
        var shifts = db.Shifts.AsNoTracking().Where(s => s.ClockInUtc >= fromUtc && s.ClockInUtc < toUtc);
        if (employeeId is { } id)
            shifts = shifts.Where(s => s.EmployeeId == id);

        // Users have no global filter; the join on (TenantId, Id) keeps it inside the shift's (filtered) tenant.
        return await shifts
            .Join(db.Users, s => new { s.TenantId, Id = s.EmployeeId }, u => new { u.TenantId, u.Id },
                (s, u) => new { Shift = s, u.FullName, Email = u.Email!, RowVersion = EF.Property<byte[]>(s, AttendanceDbContext.RowVersionProperty) })
            .OrderBy(x => x.FullName).ThenBy(x => x.Email).ThenBy(x => x.Shift.ClockInUtc)
            .Select(x => new TenantShift(x.Shift, x.FullName, x.Email, x.RowVersion))
            .ToListAsync(cancellationToken);
    }

    private static SaveOutcome? ToOutcome(DbUpdateException ex)
    {
        if (SqlServerErrors.IsUniqueViolation(ex, ShiftRequestConfiguration.PrimaryKeyName))
            return SaveOutcome.DuplicateRequestId;
        if (SqlServerErrors.IsUniqueViolation(ex, ShiftRequestConfiguration.ShiftOperationIndexName))
            return SaveOutcome.ConcurrencyConflict;
        if (SqlServerErrors.IsUniqueViolation(ex, OneOpenShiftIndex))
            return SaveOutcome.OpenShiftExists;
        if (SqlServerErrors.IsCheckViolation(ex, ClockOutNotBeforeClockIn))
            return SaveOutcome.ClockOutBeforeClockIn;
        return null;
    }
}
