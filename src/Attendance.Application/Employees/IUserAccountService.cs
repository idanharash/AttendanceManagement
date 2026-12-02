using Attendance.Application.Common;

namespace Attendance.Application.Employees;

/// <summary>Account writes that go through ASP.NET Core Identity (password hashing, security stamps, roles).</summary>
public interface IUserAccountService
{
    /// <summary>
    /// Creates the user and assigns the Employee role atomically. Returns a Conflict error when the email is
    /// already used in any tenant, including when a concurrent request wins the race; a Validation error when
    /// Identity rejects the input (for example, a weak password).
    /// </summary>
    Task<Result<Guid>> CreateEmployeeAsync(Guid tenantId, string email, string fullName, string password, CancellationToken cancellationToken);

    /// <summary>Deactivates the user and changes their security stamp, which ends their existing sessions.</summary>
    Task<Result> DeactivateAsync(Guid userId, CancellationToken cancellationToken);
}
