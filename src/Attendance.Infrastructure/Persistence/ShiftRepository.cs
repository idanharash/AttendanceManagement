using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Shift persistence. Every query goes through <see cref="AttendanceDbContext.Shifts"/>, whose global query filter
/// limits it to the current tenant; employee and request ID narrow it further.
/// </summary>
internal sealed class ShiftRepository(AttendanceDbContext db) : IShiftRepository
{
    // Names from ShiftConfiguration.
    private const string ClockInRequestIdIndex = "UX_Shifts_ClockInRequestId";
    private const string ClockOutRequestIdIndex = "UX_Shifts_ClockOutRequestId";
    private const string OneOpenShiftIndex = "UX_Shifts_OneOpenShiftPerEmployee";
    private const string ClockOutNotBeforeClockIn = "CK_Shifts_ClockOutNotBeforeClockIn";

    public async Task<Shift?> FindByRequestIdAsync(Guid employeeId, Guid requestId, CancellationToken cancellationToken) =>
        // A request ID could in theory be stored as both a clock-in and a clock-out ID of two shifts (the code
        // refuses that, but no index spans both columns): the clock-in match is returned first, deterministically.
        await db.Shifts.AsNoTracking()
            .Where(s => s.EmployeeId == employeeId && (s.ClockInRequestId == requestId || s.ClockOutRequestId == requestId))
            .OrderBy(s => s.ClockInRequestId == requestId ? 0 : 1)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<Shift?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken) =>
        await db.Shifts.SingleOrDefaultAsync(s => s.EmployeeId == employeeId && s.Status == ShiftStatus.Open, cancellationToken);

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
                (s, u) => new { Shift = s, u.FullName, Email = u.Email! })
            .OrderBy(x => x.FullName).ThenBy(x => x.Email).ThenBy(x => x.Shift.ClockInUtc)
            .Select(x => new TenantShift(x.Shift, x.FullName, x.Email))
            .ToListAsync(cancellationToken);
    }

    private static SaveOutcome? ToOutcome(DbUpdateException ex)
    {
        if (SqlServerErrors.IsUniqueViolation(ex, ClockInRequestIdIndex) || SqlServerErrors.IsUniqueViolation(ex, ClockOutRequestIdIndex))
            return SaveOutcome.DuplicateRequestId;
        if (SqlServerErrors.IsUniqueViolation(ex, OneOpenShiftIndex))
            return SaveOutcome.OpenShiftExists;
        if (SqlServerErrors.IsCheckViolation(ex, ClockOutNotBeforeClockIn))
            return SaveOutcome.ClockOutBeforeClockIn;
        return null;
    }
}
