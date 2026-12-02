namespace Attendance.Application.Employees;

/// <summary>
/// Queries over the users of the current tenant. Users are not globally filtered (login runs before a tenant
/// is known), so the implementation is the one place that filters users by tenant explicitly.
/// With no current tenant it returns nothing.
/// </summary>
public interface IEmployeeRepository
{
    Task<EmployeeSummary?> GetByIdAsync(Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<EmployeeSummary>> ListAsync(CancellationToken cancellationToken);
}
