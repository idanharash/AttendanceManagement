using Attendance.Application.Common;
using Attendance.Application.Tenancy;
using Attendance.Domain.Shifts;

namespace Attendance.Application.Attendance;

/// <summary>
/// Administrator corrections of closed and incomplete shifts. The administrator enters both times as local wall times
/// in the company's time zone; the shift becomes closed and every correction is kept with the previous values.
/// The injected <see cref="TimeProvider"/> (the server clock) is used only for the audit timestamp and the future-date
/// check, never for a clock-in or clock-out: corrections stay available when the time providers are down.
/// Concurrency: the client sends the row version it showed; any change to the shift since then is refused.
/// </summary>
public sealed class ShiftCorrectionService(IShiftRepository shifts, ICurrentTenant currentTenant, TimeProvider clock)
{
    public static readonly Error ShiftNotFound = Error.NotFound("shift_not_found", "Shift not found.");

    public static readonly Error ShiftNotCorrectable = Error.Conflict("shift_not_correctable",
        "An open shift cannot be corrected. The employee must clock out first.");

    public static readonly Error ShiftChanged = Error.Conflict("shift_changed",
        "The shift was changed since it was shown. Reload the report and try again.");

    public static readonly Error ShiftOverlap = Error.Conflict("shift_overlap",
        "The corrected times overlap another shift of this employee.");

    public async Task<Result<CorrectedShift>> CorrectAsync(
        Guid administratorId, Guid shiftId, DateTime clockInLocal, DateTime clockOutLocal, string? reason, byte[] expectedRowVersion,
        CancellationToken cancellationToken)
    {
        var zone = LocalTime.FindZone(TimeZoneId());
        var now = clock.GetUtcNow().UtcDateTime;

        var shift = await shifts.GetShiftAsync(shiftId, cancellationToken);
        if (shift is null)
            return ShiftNotFound;
        if (shift.Status == ShiftStatus.Open)
            return ShiftNotCorrectable;
        if (expectedRowVersion.Length == 0)
            return Invalid(new() { ["expectedRowVersion"] = ["The row version of the shift shown is required."] });
        if (!shifts.RowVersionOf(shift).AsSpan().SequenceEqual(expectedRowVersion))
            return ShiftChanged;

        var errors = new Dictionary<string, string[]>();
        var clockInUtc = ToUtc(clockInLocal, shift.ClockInUtc, "clockInLocal", zone, errors);
        var clockOutUtc = ToUtc(clockOutLocal, shift.ClockOutUtc, "clockOutLocal", zone, errors);
        if (clockInUtc is { } start && clockOutUtc is { } end)
        {
            if (end < start)
                errors["clockOutLocal"] = ["The clock-out time cannot be earlier than the clock-in time."];
            else if (end > now)
                errors["clockOutLocal"] = ["A corrected time cannot be in the future."];
            else if (shift.IsUnchangedBy(start, end))
                errors["clockInLocal"] = ["The corrected times are the same as the current ones."];
        }
        reason = reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > ShiftCorrection.ReasonMaxLength)
            errors["reason"] = [$"A reason of at most {ShiftCorrection.ReasonMaxLength} characters is required."];
        if (errors.Count > 0)
            return Invalid(errors);
        // Checked, not locked: a concurrent clock-in or correction of the same employee is not serialized (DECISIONS 8).
        if (await shifts.HasOverlappingShiftAsync(shift.EmployeeId, shift.Id, clockInUtc!.Value, clockOutUtc!.Value, cancellationToken))
            return ShiftOverlap;

        shift.Correct(administratorId, now, reason!, clockInUtc!.Value, clockOutUtc!.Value);

        return await shifts.SaveAsync(cancellationToken) switch
        {
            SaveOutcome.Saved => new CorrectedShift(ShiftView.From(shift, zone), shifts.RowVersionOf(shift)),
            // The row version in the UPDATE no longer matches: another change was saved after the shift was read.
            SaveOutcome.ConcurrencyConflict => ShiftChanged,
            var outcome => throw new InvalidOperationException($"Unexpected save outcome {outcome} for a shift correction."),
        };
    }

    /// <summary>The corrections of a shift of the current tenant, newest first; 404 for another tenant's shift.</summary>
    public async Task<Result<IReadOnlyList<ShiftCorrectionView>>> GetCorrectionsAsync(Guid shiftId, CancellationToken cancellationToken)
    {
        var zone = LocalTime.FindZone(TimeZoneId());
        if (await shifts.GetShiftAsync(shiftId, cancellationToken) is null)
            return ShiftNotFound;
        var rows = await shifts.GetCorrectionsAsync(shiftId, cancellationToken);
        return rows.Select(r => ShiftCorrectionView.From(r, zone)).ToList();
    }

    /// <summary>
    /// A local wall time in the tenant's zone as UTC. The shift's current time, sent back unchanged (the UI sends it with
    /// its full precision), keeps its stored instant: it is not a change, and is accepted even in a repeated DST hour.
    /// </summary>
    private static DateTime? ToUtc(DateTime local, DateTime? currentUtc, string field, TimeZoneInfo zone, Dictionary<string, string[]> errors)
    {
        if (local.Kind != DateTimeKind.Unspecified)
        {
            errors[field] = ["Send the local time in the company's time zone, without a UTC offset."];
            return null;
        }
        if (currentUtc is { } current && LocalTime.ToLocal(current, zone).DateTime == local)
            return current;
        var utc = LocalTime.ToUtcIfUnambiguous(local, zone);
        if (utc is null)
            errors[field] = ["This local time is skipped or repeated by a daylight saving change. Choose another time."];
        return utc;
    }

    private static Error Invalid(Dictionary<string, string[]> errors) =>
        Error.Validation("invalid_correction", "The correction is not valid.", errors);

    private string TimeZoneId() =>
        currentTenant.TimeZoneId is { Length: > 0 } zone
            ? zone
            : throw new TenantIsolationException("Shift corrections require a current tenant with a time zone.");
}

/// <summary>The corrected shift and its new row version (base64 in JSON), for a further correction without reloading.</summary>
public sealed record CorrectedShift(ShiftView Shift, byte[] RowVersion);

/// <summary>One correction as the API returns it; times are local in the tenant's zone with their UTC offset.</summary>
public sealed record ShiftCorrectionView(
    Guid Id,
    DateTime CorrectedAtUtc,
    DateTimeOffset CorrectedAtLocal,
    Guid CorrectedByUserId,
    string CorrectedByName,
    string Reason,
    string PreviousStatus,
    DateTimeOffset PreviousClockInLocal,
    string PreviousClockInSource,
    DateTimeOffset? PreviousClockOutLocal,
    string? PreviousClockOutSource,
    DateTimeOffset ClockInLocal,
    DateTimeOffset ClockOutLocal)
{
    public static ShiftCorrectionView From(ShiftCorrectionRow row, TimeZoneInfo zone)
    {
        var c = row.Correction;
        return new(
            c.Id,
            c.CorrectedAtUtc,
            LocalTime.ToLocal(c.CorrectedAtUtc, zone),
            c.CorrectedByUserId,
            row.CorrectedByName,
            c.Reason,
            c.PreviousStatus.ToString(),
            LocalTime.ToLocal(c.PreviousClockInUtc, zone),
            c.PreviousClockInSource,
            c.PreviousClockOutUtc is { } previousOut ? LocalTime.ToLocal(previousOut, zone) : null,
            c.PreviousClockOutSource,
            LocalTime.ToLocal(c.ClockInUtc, zone),
            LocalTime.ToLocal(c.ClockOutUtc, zone));
    }
}
