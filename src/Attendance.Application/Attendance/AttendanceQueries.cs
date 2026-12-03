using Attendance.Application.Common;
using Attendance.Application.Employees;
using Attendance.Application.Tenancy;
using Attendance.Domain.Shifts;

namespace Attendance.Application.Attendance;

/// <summary>
/// "My shifts" and the company report. Dates are local dates in the tenant's time zone, both inclusive;
/// a shift belongs to the local date on which it started.
/// </summary>
public sealed class AttendanceQueries(IShiftRepository shifts, IEmployeeRepository employees, ICurrentTenant currentTenant)
{
    /// <summary>A technical bound on the response size, not a business rule.</summary>
    public const int MaxRangeDays = 366;

    public static Error InvalidRange(string message) => Error.Validation("invalid_date_range", "The date range is not valid.",
        new Dictionary<string, string[]> { ["to"] = [message] });

    public async Task<Result<IReadOnlyList<ShiftView>>> GetEmployeeShiftsAsync(
        Guid employeeId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        if (ValidateRange(from, to) is { } invalid)
            return invalid;
        var zone = Zone();
        var (fromUtc, toUtc) = LocalTime.DateRangeUtc(from, to, zone);

        var list = await shifts.GetEmployeeShiftsAsync(employeeId, fromUtc, toUtc, cancellationToken);
        return list.Select(s => ShiftView.From(s, zone)).ToList();
    }

    public async Task<Result<AttendanceReport>> GetReportAsync(DateOnly from, DateOnly to, Guid? employeeId, CancellationToken cancellationToken)
    {
        if (ValidateRange(from, to) is { } invalid)
            return invalid;
        // Tenant-scoped lookup: another tenant's employee is indistinguishable from a missing one.
        if (employeeId is { } id && await employees.GetByIdAsync(id, cancellationToken) is null)
            return EmployeeService.EmployeeNotFound;

        var timeZoneId = TimeZoneId();
        var zone = LocalTime.FindZone(timeZoneId);
        var (fromUtc, toUtc) = LocalTime.DateRangeUtc(from, to, zone);
        var rows = await shifts.GetTenantShiftsAsync(fromUtc, toUtc, employeeId, cancellationToken);

        var reportShifts = rows
            .Select(r => new ReportShift(r.Shift.EmployeeId, r.EmployeeName, r.EmployeeEmail, ShiftView.From(r.Shift, zone), r.RowVersion))
            .ToList();

        // Only closed shifts count towards worked time; open and incomplete shifts are listed but have no duration.
        var totals = rows
            .GroupBy(r => (r.Shift.EmployeeId, r.EmployeeName, r.EmployeeEmail))
            .Select(g => new EmployeeTotal(
                g.Key.EmployeeId,
                g.Key.EmployeeName,
                g.Key.EmployeeEmail,
                ClosedShifts: g.Count(r => r.Shift.Status == ShiftStatus.Closed),
                OpenShifts: g.Count(r => r.Shift.Status == ShiftStatus.Open),
                IncompleteShifts: g.Count(r => r.Shift.Status == ShiftStatus.Incomplete),
                WorkedTime: g.Where(r => r.Shift.Status == ShiftStatus.Closed)
                    .Aggregate(TimeSpan.Zero, (sum, r) => sum + (r.Shift.ClockOutUtc!.Value - r.Shift.ClockInUtc))))
            .OrderBy(t => t.EmployeeName).ThenBy(t => t.EmployeeEmail)
            .ToList();

        return new AttendanceReport(from, to, timeZoneId, totals, reportShifts);
    }

    // A local date is converted to UTC with the day after it and the zone's offset (at most 14 hours), so the first
    // and the last representable dates cannot be converted. A technical bound, not a business rule.
    private static readonly DateOnly EarliestDate = DateOnly.MinValue.AddDays(1), LatestDate = DateOnly.MaxValue.AddDays(-1);

    private static Error? ValidateRange(DateOnly from, DateOnly to)
    {
        if (from < EarliestDate || to > LatestDate)
            return InvalidRange($"Dates must be between {EarliestDate:yyyy-MM-dd} and {LatestDate:yyyy-MM-dd}.");
        if (to < from)
            return InvalidRange("'to' must not be earlier than 'from'.");
        if (to.DayNumber - from.DayNumber + 1 > MaxRangeDays)
            return InvalidRange($"The range can cover at most {MaxRangeDays} days.");
        return null;
    }

    private TimeZoneInfo Zone() => LocalTime.FindZone(TimeZoneId());

    private string TimeZoneId() =>
        currentTenant.TimeZoneId is { Length: > 0 } zone
            ? zone
            : throw new TenantIsolationException("Attendance queries require a current tenant with a time zone.");
}

public sealed record AttendanceReport(
    DateOnly From,
    DateOnly To,
    string TimeZoneId,
    IReadOnlyList<EmployeeTotal> Employees,
    IReadOnlyList<ReportShift> Shifts);

public sealed record EmployeeTotal(
    Guid EmployeeId,
    string EmployeeName,
    string EmployeeEmail,
    int ClosedShifts,
    int OpenShifts,
    int IncompleteShifts,
    TimeSpan WorkedTime);

/// <summary>A shift in the company report. <see cref="RowVersion"/> (base64 in JSON) is sent back with a correction.</summary>
public sealed record ReportShift(Guid EmployeeId, string EmployeeName, string EmployeeEmail, ShiftView Shift, byte[] RowVersion);
