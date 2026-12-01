namespace Attendance.Domain.Shifts;

public enum ShiftStatus
{
    /// <summary>Clocked in, not yet clocked out. At most one per employee.</summary>
    Open,

    /// <summary>Clocked in and clocked out.</summary>
    Closed,

    /// <summary>Replaced by a new clock-in after the employee confirmed. Has no clock-out time.</summary>
    Incomplete,
}
