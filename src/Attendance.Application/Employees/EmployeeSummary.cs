namespace Attendance.Application.Employees;

public sealed record EmployeeSummary(Guid Id, string Email, string FullName, string Role, bool IsActive);
