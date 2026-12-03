namespace Attendance.Domain.Shifts;

/// <summary>
/// One work shift of one employee. All timestamps come from <see cref="TimeReading"/>. The client request ID of each
/// clock operation is recorded as a <see cref="ShiftRequest"/>, saved with the shift in the same transaction.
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
