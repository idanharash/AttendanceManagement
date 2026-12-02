using Attendance.Domain.Shifts;

namespace Attendance.Application.Attendance;

/// <summary>
/// A shift as the API returns it: UTC and local times (with offset) in the tenant's zone, the time source of each,
/// and the duration of a closed shift (computed in UTC, so DST changes during the shift are counted correctly).
/// Open and incomplete shifts have no clock-out and no duration.
/// </summary>
public sealed record ShiftView(
    Guid Id,
    string Status,
    DateTime ClockInUtc,
    DateTimeOffset ClockInLocal,
    string ClockInSource,
    DateTime? ClockOutUtc,
    DateTimeOffset? ClockOutLocal,
    string? ClockOutSource,
    TimeSpan? Duration)
{
    public static ShiftView From(Shift shift, TimeZoneInfo zone) => new(
        shift.Id,
        shift.Status.ToString(),
        shift.ClockInUtc,
        LocalTime.ToLocal(shift.ClockInUtc, zone),
        shift.ClockInSource,
        shift.ClockOutUtc,
        shift.ClockOutUtc is { } clockOut ? LocalTime.ToLocal(clockOut, zone) : null,
        shift.ClockOutSource,
        shift.Status == ShiftStatus.Closed && shift.ClockOutUtc is { } end ? end - shift.ClockInUtc : null);
}
