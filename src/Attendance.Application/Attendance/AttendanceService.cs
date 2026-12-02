using Attendance.Application.Common;
using Attendance.Application.Tenancy;
using Attendance.Application.Time;
using Attendance.Domain.Shifts;

namespace Attendance.Application.Attendance;

/// <summary>
/// Clock in and clock out for the signed-in employee. Order of every operation:
/// 1. request ID lookup (a replay returns the stored shift without calling the time provider);
/// 2. state checks that need no time (open shift, confirmation, the shift a clock-out expects);
/// 3. the external time provider (no database locks are held during the HTTP call);
/// 4. one SaveChanges; database constraints and the row version are the final guard against races.
/// Before any refusal the request ID is looked up again, so a concurrent request with the same ID that has just
/// been saved is returned as a replay instead of an error.
/// </summary>
public sealed class AttendanceService(IShiftRepository shifts, IExternalTimeProvider time, ICurrentTenant currentTenant, AttendanceMetrics metrics)
{
    public static readonly Error RequestIdRequired = Error.Validation("request_id_required", "A request ID is required.",
        new Dictionary<string, string[]> { ["requestId"] = ["A non-empty request ID is required."] });

    public static readonly Error ExpectedShiftIdRequired = Error.Validation("expected_shift_id_required", "The shift to clock out of is required.",
        new Dictionary<string, string[]> { ["expectedShiftId"] = ["The ID of the open shift shown to the user is required."] });

    public static readonly Error RequestIdUsedForOtherOperation = Error.Unprocessable("request_id_reused",
        "This request ID was already used for a different operation. Use a new request ID.");

    public static readonly Error NoOpenShift = Error.Conflict("no_open_shift", "You have no open shift to clock out of.");

    public static readonly Error ShiftChanged = Error.Conflict("shift_changed",
        "Your shift was changed by another request. Refresh and try again.");

    public static readonly Error TimeInconsistent = Error.Unavailable("time_inconsistent",
        "The time service returned a time earlier than your clock-in. Try again shortly.");

    public static Error ConfirmationRequired(Shift open, TimeZoneInfo zone) =>
        Error.Conflict("confirmation_required", "You already have an open shift. Confirm to mark it incomplete and start a new one.") with
        {
            Data = new Dictionary<string, object?>
            {
                ["openShiftId"] = open.Id,
                ["openShiftClockInUtc"] = open.ClockInUtc,
                ["openShiftClockInLocal"] = LocalTime.ToLocal(open.ClockInUtc, zone),
            },
        };

    public async Task<ShiftView?> GetOpenShiftAsync(Guid employeeId, CancellationToken cancellationToken) =>
        await shifts.GetOpenShiftAsync(employeeId, cancellationToken) is { } open ? ShiftView.From(open, Zone()) : null;

    public async Task<Result<ShiftView>> ClockInAsync(Guid employeeId, Guid requestId, Guid? closeOpenShiftId, CancellationToken cancellationToken)
    {
        var outcome = await ClockInCoreAsync(employeeId, requestId, closeOpenShiftId, cancellationToken);
        metrics.Record(AttendanceMetrics.ClockIn, outcome.Result, outcome.Replayed);
        return outcome.Result;
    }

    public async Task<Result<ShiftView>> ClockOutAsync(Guid employeeId, Guid requestId, Guid expectedShiftId, CancellationToken cancellationToken)
    {
        var outcome = await ClockOutCoreAsync(employeeId, requestId, expectedShiftId, cancellationToken);
        metrics.Record(AttendanceMetrics.ClockOut, outcome.Result, outcome.Replayed);
        return outcome.Result;
    }

    private async Task<Outcome> ClockInCoreAsync(Guid employeeId, Guid requestId, Guid? closeOpenShiftId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
            return RequestIdRequired;
        var (tenantId, timeZoneId) = Tenant();
        var zone = LocalTime.FindZone(timeZoneId);

        if (await shifts.FindByRequestIdAsync(employeeId, requestId, cancellationToken) is { } existing)
            return Replay(existing, requestId, isClockIn: true, zone);

        var open = await shifts.GetOpenShiftAsync(employeeId, cancellationToken);
        if (open is not null && open.Id != closeOpenShiftId)
            return await ReplayOrAsync(employeeId, requestId, isClockIn: true, zone, ConfirmationRequired(open, zone), cancellationToken);

        var reading = await time.GetCurrentTimeAsync(timeZoneId, cancellationToken);
        if (!reading.IsSuccess)
            return reading.Error!;

        // One SaveChanges: the confirmed open shift becomes Incomplete (UPDATE) and the new shift opens (INSERT).
        // If the INSERT fails, the transaction rolls back and the old shift stays Open.
        open?.MarkIncomplete();
        var shift = Shift.Open(tenantId, employeeId, requestId, reading.Value);
        shifts.Add(shift);

        return await shifts.SaveAsync(cancellationToken) switch
        {
            SaveOutcome.Saved => ShiftView.From(shift, zone),
            SaveOutcome.DuplicateRequestId or SaveOutcome.OpenShiftExists or SaveOutcome.ConcurrencyConflict =>
                await ReplayOrAsync(employeeId, requestId, isClockIn: true, zone, await CurrentConflictAsync(employeeId, zone, cancellationToken), cancellationToken),
            var outcome => throw new InvalidOperationException($"Unexpected save outcome {outcome} for a clock-in."),
        };
    }

    private async Task<Outcome> ClockOutCoreAsync(Guid employeeId, Guid requestId, Guid expectedShiftId, CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty)
            return RequestIdRequired;
        if (expectedShiftId == Guid.Empty)
            return ExpectedShiftIdRequired;
        var (_, timeZoneId) = Tenant();
        var zone = LocalTime.FindZone(timeZoneId);

        if (await shifts.FindByRequestIdAsync(employeeId, requestId, cancellationToken) is { } existing)
            return Replay(existing, requestId, isClockIn: false, zone);

        var open = await shifts.GetOpenShiftAsync(employeeId, cancellationToken);
        if (open is null)
            return await ReplayOrAsync(employeeId, requestId, isClockIn: false, zone, NoOpenShift, cancellationToken);

        // The client names the shift it showed. A different open shift means the state changed elsewhere (for example,
        // a late retry after the shift was closed and a new one opened on another device): close nothing.
        if (open.Id != expectedShiftId)
            return await ReplayOrAsync(employeeId, requestId, isClockIn: false, zone, ShiftChanged, cancellationToken);

        var reading = await time.GetCurrentTimeAsync(timeZoneId, cancellationToken);
        if (!reading.IsSuccess)
            return reading.Error!;

        // Clock skew between providers: nothing is written, the same request ID can be retried.
        if (reading.Value.UtcInstant < open.ClockInUtc)
            return TimeInconsistent;

        open.ClockOut(requestId, reading.Value);

        return await shifts.SaveAsync(cancellationToken) switch
        {
            SaveOutcome.Saved => ShiftView.From(open, zone),
            SaveOutcome.ClockOutBeforeClockIn => TimeInconsistent,
            SaveOutcome.DuplicateRequestId or SaveOutcome.ConcurrencyConflict =>
                await ReplayOrAsync(employeeId, requestId, isClockIn: false, zone, ShiftChanged, cancellationToken),
            var outcome => throw new InvalidOperationException($"Unexpected save outcome {outcome} for a clock-out."),
        };
    }

    /// <summary>A stored request ID: the same operation returns the shift as it is now; the other operation is refused.</summary>
    private static Outcome Replay(Shift existing, Guid requestId, bool isClockIn, TimeZoneInfo zone)
    {
        var sameOperation = isClockIn ? existing.ClockInRequestId == requestId : existing.ClockOutRequestId == requestId;
        return sameOperation ? new Outcome(ShiftView.From(existing, zone), Replayed: true) : RequestIdUsedForOtherOperation;
    }

    private async Task<Outcome> ReplayOrAsync(
        Guid employeeId, Guid requestId, bool isClockIn, TimeZoneInfo zone, Error error, CancellationToken cancellationToken) =>
        await shifts.FindByRequestIdAsync(employeeId, requestId, cancellationToken) is { } existing
            ? Replay(existing, requestId, isClockIn, zone)
            : error;

    /// <summary>After a lost clock-in race: ask to confirm the shift that is open now, or report that the state changed.</summary>
    private async Task<Error> CurrentConflictAsync(Guid employeeId, TimeZoneInfo zone, CancellationToken cancellationToken) =>
        await shifts.GetOpenShiftAsync(employeeId, cancellationToken) is { } open ? ConfirmationRequired(open, zone) : ShiftChanged;

    /// <summary>The result of an operation, and whether it was answered from a stored request ID (for metrics).</summary>
    private readonly record struct Outcome(Result<ShiftView> Result, bool Replayed)
    {
        public static implicit operator Outcome(ShiftView shift) => new(shift, Replayed: false);
        public static implicit operator Outcome(Error error) => new(error, Replayed: false);
    }

    private TimeZoneInfo Zone() => LocalTime.FindZone(Tenant().TimeZoneId);

    private (Guid TenantId, string TimeZoneId) Tenant() =>
        currentTenant is { TenantId: { } tenantId, TimeZoneId: { Length: > 0 } timeZoneId }
            ? (tenantId, timeZoneId)
            : throw new TenantIsolationException("Attendance requires a current tenant with a time zone.");
}
