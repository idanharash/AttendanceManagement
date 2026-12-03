namespace Attendance.Domain.Shifts;

/// <summary>
/// One administrator correction of a shift: who made it, when, why, the shift's values before it and the times it set.
/// Append-only: created only by <see cref="Shift.Correct"/> and saved with the shift in the same transaction; never
/// changed or deleted. The first correction of a shift keeps its original (external) readings.
/// </summary>
public sealed class ShiftCorrection : ITenantOwned
{
    public const int ReasonMaxLength = 500;

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid ShiftId { get; private set; }

    public Guid CorrectedByUserId { get; private set; }

    /// <summary>Server clock: an audit timestamp, never an attendance time.</summary>
    public DateTime CorrectedAtUtc { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    public ShiftStatus PreviousStatus { get; private set; }
    public DateTime PreviousClockInUtc { get; private set; }
    public string PreviousClockInSource { get; private set; } = string.Empty;
    public DateTime? PreviousClockOutUtc { get; private set; }
    public string? PreviousClockOutSource { get; private set; }

    public DateTime ClockInUtc { get; private set; }
    public DateTime ClockOutUtc { get; private set; }

    private ShiftCorrection() { } // EF Core

    internal ShiftCorrection(Shift shift, Guid correctedByUserId, DateTime correctedAtUtc, string reason, DateTime clockInUtc, DateTime clockOutUtc)
    {
        Id = Guid.CreateVersion7();
        TenantId = shift.TenantId;
        EmployeeId = shift.EmployeeId;
        ShiftId = shift.Id;
        CorrectedByUserId = correctedByUserId;
        CorrectedAtUtc = correctedAtUtc;
        Reason = reason;
        PreviousStatus = shift.Status;
        PreviousClockInUtc = shift.ClockInUtc;
        PreviousClockInSource = shift.ClockInSource;
        PreviousClockOutUtc = shift.ClockOutUtc;
        PreviousClockOutSource = shift.ClockOutSource;
        ClockInUtc = clockInUtc;
        ClockOutUtc = clockOutUtc;
    }
}
