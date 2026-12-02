using Attendance.Application.Common;
using Attendance.Application.Tenancy;

namespace Attendance.Application.Employees;

/// <summary>Company-admin use cases for the employees of the current tenant.</summary>
public sealed class EmployeeService(
    IEmployeeRepository employees,
    IUserAccountService accounts,
    ICurrentTenant currentTenant)
{
    public static readonly Error EmployeeNotFound = Error.NotFound("employee_not_found", "Employee not found.");
    public static readonly Error CannotDeactivateSelf = Error.Conflict("cannot_deactivate_self", "You cannot deactivate your own account.");

    public Task<IReadOnlyList<EmployeeSummary>> ListAsync(CancellationToken cancellationToken) =>
        employees.ListAsync(cancellationToken);

    public async Task<Result<EmployeeSummary>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await employees.GetByIdAsync(id, cancellationToken) is { } employee ? employee : EmployeeNotFound;

    public async Task<Result<EmployeeSummary>> CreateAsync(string email, string fullName, string password, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.TenantId
            ?? throw new TenantIsolationException("Cannot create an employee without a current tenant.");

        var created = await accounts.CreateEmployeeAsync(tenantId, email.Trim(), fullName.Trim(), password, cancellationToken);
        if (!created.IsSuccess)
            return created.Error!;

        return await employees.GetByIdAsync(created.Value, cancellationToken)
            ?? throw new InvalidOperationException("A newly created employee was not found in the current tenant.");
    }

    public async Task<Result> DeactivateAsync(Guid id, Guid actingUserId, CancellationToken cancellationToken)
    {
        // Tenant-scoped lookup first: another tenant's employee is indistinguishable from a missing one.
        if (await employees.GetByIdAsync(id, cancellationToken) is null)
            return EmployeeNotFound;
        if (id == actingUserId)
            return CannotDeactivateSelf;

        return await accounts.DeactivateAsync(id, cancellationToken);
    }
}
