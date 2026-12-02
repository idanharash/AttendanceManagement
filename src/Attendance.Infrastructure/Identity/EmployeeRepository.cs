using Attendance.Application.Employees;
using Attendance.Application.Tenancy;
using Attendance.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Infrastructure.Identity;

/// <summary>
/// The one explicit tenant filter in the system (users cannot have a global filter: login runs before a tenant
/// is known). Every query starts from <see cref="UsersOfCurrentTenant"/>; with no tenant it matches nothing.
/// </summary>
internal sealed class EmployeeRepository(AttendanceDbContext db, ICurrentTenant currentTenant) : IEmployeeRepository
{
    public async Task<EmployeeSummary?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        await ToSummaries(UsersOfCurrentTenant().Where(u => u.Id == id)).SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<EmployeeSummary>> ListAsync(CancellationToken cancellationToken) =>
        await ToSummaries(UsersOfCurrentTenant().OrderBy(u => u.FullName).ThenBy(u => u.Email)).ToListAsync(cancellationToken);

    private IQueryable<AppUser> UsersOfCurrentTenant()
    {
        var tenantId = currentTenant.TenantId;
        return tenantId is null
            ? db.Users.Where(_ => false)
            : db.Users.AsNoTracking().Where(u => u.TenantId == tenantId.Value);
    }

    private IQueryable<EmployeeSummary> ToSummaries(IQueryable<AppUser> users) =>
        users.Select(u => new EmployeeSummary(
            u.Id,
            u.Email!,
            u.FullName,
            db.UserRoles.Where(ur => ur.UserId == u.Id)
                .Join(db.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name!)
                .FirstOrDefault() ?? string.Empty,
            u.IsActive));
}
