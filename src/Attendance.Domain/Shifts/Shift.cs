namespace Attendance.Domain.Shifts;

/// <summary>
/// One work shift of one employee. Clock-in and clock-out timestamps come from <see cref="TimeReading"/>, unless an
/// administrator corrected them (<see cref="Correct"/>, source <see cref="CorrectionSource"/>). The client request ID
/// of each clock operation is recorded as a <see cref="ShiftRequest"/>, saved with the shift in the same transaction.
/// </summary>
public sealed class Shift : ITenantOwned
{
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public ShiftStatus Status { get; private set; }

    public DateTime ClockInUtc { get; private set; }
    public string ClockInSource { get; private set; } = string.Empty;

    public DateTime? ClockOutUtc { get; private set; }
    public string? ClockOutSource { get; private set; }

    // Write-only: holds the requests recorded in this unit of work and is never loaded, so nothing reads it.
    private readonly List<ShiftRequest> _requests = [];

    // Write-only as well: corrections recorded in this unit of work.
    private readonly List<ShiftCorrection> _corrections = [];

    /// <summary>The source of a timestamp set by an administrator correction rather than read from a time provider.</summary>
    public const string CorrectionSource = "admin-correction";

    private Shift() { } // EF Core

    public static Shift Open(Guid tenantId, Guid employeeId, Guid requestId, TimeReading clockIn)
    {
        if (tenantId == Guid.Empty) throw new DomainException("Tenant ID is required.");
        if (employeeId == Guid.Empty) throw new DomainException("Employee ID is required.");
        if (requestId == Guid.Empty) throw new DomainException("Clock-in request ID is required.");
        ArgumentNullException.ThrowIfNull(clockIn);

        var shift = new Shift
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            EmployeeId = employeeId,
            Status = ShiftStatus.Open,
            ClockInUtc = clockIn.UtcInstant,
            ClockInSource = clockIn.Source,
        };
        shift._requests.Add(new ShiftRequest(shift, ShiftOperation.ClockIn, requestId));
        return shift;
    }

    public void ClockOut(Guid requestId, TimeReading clockOut)
    {
        if (requestId == Guid.Empty) throw new DomainException("Clock-out request ID is required.");
        ArgumentNullException.ThrowIfNull(clockOut);
        EnsureOpen("clock out of");
        if (clockOut.UtcInstant < ClockInUtc)
            throw new DomainException("Clock-out time cannot be earlier than clock-in time.");

        Status = ShiftStatus.Closed;
        ClockOutUtc = clockOut.UtcInstant;
        ClockOutSource = clockOut.Source;
        _requests.Add(new ShiftRequest(this, ShiftOperation.ClockOut, requestId));
    }

    /// <summary>
    /// An administrator sets both times of a closed or incomplete shift; the shift becomes closed. A changed timestamp
    /// gets the source <see cref="CorrectionSource"/>, an unchanged one keeps its external source. The values before
    /// the correction are kept in a <see cref="ShiftCorrection"/>, saved with the shift.
    /// </summary>
    public void Correct(Guid correctedByUserId, DateTime correctedAtUtc, string reason, DateTime clockInUtc, DateTime clockOutUtc)
    {
        if (Status == ShiftStatus.Open) throw new DomainException("An open shift cannot be corrected.");
        if (correctedByUserId == Guid.Empty) throw new DomainException("The administrator ID is required.");
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > ShiftCorrection.ReasonMaxLength)
            throw new DomainException($"A reason of at most {ShiftCorrection.ReasonMaxLength} characters is required.");
        if (correctedAtUtc.Kind != DateTimeKind.Utc || clockInUtc.Kind != DateTimeKind.Utc || clockOutUtc.Kind != DateTimeKind.Utc)
            throw new DomainException("Correction times must be UTC.");
        if (clockOutUtc < clockInUtc) throw new DomainException("Clock-out time cannot be earlier than clock-in time.");
        if (clockOutUtc > correctedAtUtc) throw new DomainException("A corrected time cannot be in the future.");
        if (IsUnchangedBy(clockInUtc, clockOutUtc)) throw new DomainException("The correction changes nothing.");

        _corrections.Add(new ShiftCorrection(this, correctedByUserId, correctedAtUtc, reason, clockInUtc, clockOutUtc));
        if (clockInUtc != ClockInUtc)
            (ClockInUtc, ClockInSource) = (clockInUtc, CorrectionSource);
        if (clockOutUtc != ClockOutUtc)
            (ClockOutUtc, ClockOutSource) = (clockOutUtc, CorrectionSource);
        Status = ShiftStatus.Closed;
    }

    /// <summary>True when correcting to these times would leave the shift as it is.</summary>
    public bool IsUnchangedBy(DateTime clockInUtc, DateTime clockOutUtc) =>
        Status == ShiftStatus.Closed && ClockInUtc == clockInUtc && ClockOutUtc == clockOutUtc;

    /// <summary>Marks a forgotten open shift as incomplete. No clock-out time is invented.</summary>
    public void MarkIncomplete()
    {
        EnsureOpen("mark incomplete");
        Status = ShiftStatus.Incomplete;
    }

    private void EnsureOpen(string action)
    {
        if (Status != ShiftStatus.Open)
            throw new DomainException($"Only an open shift can {action}; this shift is {Status}.");
    }
}
