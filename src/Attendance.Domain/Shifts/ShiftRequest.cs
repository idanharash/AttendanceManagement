namespace Attendance.Domain.Shifts;

public enum ShiftOperation
{
    ClockIn,
    ClockOut,
}

/// <summary>
/// The client request ID of one clock operation on a shift: the only place request IDs are stored. Unique per tenant
/// and employee across both operations, so a request ID can never identify two operations. Created only by
/// <see cref="Shift"/> and saved with the shift change in the same transaction.
/// </summary>
public sealed class ShiftRequest : ITenantOwned
{
    public Guid TenantId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public Guid RequestId { get; private set; }
    public ShiftOperation Operation { get; private set; }
    public Guid ShiftId { get; private set; }

    private ShiftRequest() { } // EF Core

    internal ShiftRequest(Shift shift, ShiftOperation operation, Guid requestId)
    {
        TenantId = shift.TenantId;
        EmployeeId = shift.EmployeeId;
        ShiftId = shift.Id;
        Operation = operation;
        RequestId = requestId;
    }
}
