using Attendance.Domain.Shifts;

namespace Attendance.Application.Attendance;

/// <summary>
/// Shifts of the current tenant. The tenant comes from the global query filter, never from a parameter;
/// with no current tenant every query returns nothing and every save is rejected.
/// </summary>
public interface IShiftRepository
{
    /// <summary>The employee's shift whose clock-in or clock-out used <paramref name="requestId"/>, and which operation it was.</summary>
    Task<ShiftRequestMatch?> FindByRequestIdAsync(Guid employeeId, Guid requestId, CancellationToken cancellationToken);

    /// <summary>The employee's open shift, tracked for update.</summary>
    Task<Shift?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken);

    /// <summary>A shift of the current tenant by ID, tracked for update.</summary>
    Task<Shift?> GetShiftAsync(Guid shiftId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether another shift of the employee (not <paramref name="excludedShiftId"/>) overlaps [fromUtc, toUtc]; touching
    /// boundaries do not overlap. A closed shift covers its clock-in to its clock-out, an open shift its clock-in onwards,
    /// an incomplete shift (no known end) only the instant of its clock-in.
    /// </summary>
    Task<bool> HasOverlappingShiftAsync(Guid employeeId, Guid excludedShiftId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);

    /// <summary>
    /// The row version of a loaded or saved shift (opaque bytes). A save fails with
    /// <see cref="SaveOutcome.ConcurrencyConflict"/> if the row has changed since this version was read.
    /// </summary>
    byte[] RowVersionOf(Shift shift);

    /// <summary>The corrections of a shift with the administrator's name, newest first.</summary>
    Task<IReadOnlyList<ShiftCorrectionRow>> GetCorrectionsAsync(Guid shiftId, CancellationToken cancellationToken);

    void Add(Shift shift);

    /// <summary>
    /// Saves all pending changes in one <c>SaveChanges</c> (one transaction). A rejection by a database
    /// constraint or a row-version conflict is returned as an outcome, never thrown; nothing is saved then
    /// and pending changes are discarded, so the caller can re-read the current state.
    /// </summary>
    Task<SaveOutcome> SaveAsync(CancellationToken cancellationToken);

    /// <summary>The employee's shifts that started in [fromUtc, toUtc), oldest first.</summary>
    Task<IReadOnlyList<Shift>> GetEmployeeShiftsAsync(Guid employeeId, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);

    /// <summary>
    /// All shifts of the tenant (or of one employee) that started in [fromUtc, toUtc), with the employee's name and
    /// the shift's row version (for an administrator correction).
    /// </summary>
    Task<IReadOnlyList<TenantShift>> GetTenantShiftsAsync(DateTime fromUtc, DateTime toUtc, Guid? employeeId, CancellationToken cancellationToken);
}

public enum SaveOutcome
{
    Saved,

    /// <summary>The request ID is already stored for this employee, for either operation (primary key of ShiftRequests).</summary>
    DuplicateRequestId,

    /// <summary>The employee already has an open shift (filtered unique index).</summary>
    OpenShiftExists,

    /// <summary>The shift was changed by another request since it was read (row version, or a second clock-out request for it).</summary>
    ConcurrencyConflict,

    /// <summary>The clock-out time is earlier than the clock-in time (check constraint).</summary>
    ClockOutBeforeClockIn,
}

public sealed record ShiftRequestMatch(Shift Shift, ShiftOperation Operation);

public sealed record TenantShift(Shift Shift, string EmployeeName, string EmployeeEmail, byte[] RowVersion);

public sealed record ShiftCorrectionRow(ShiftCorrection Correction, string CorrectedByName);
