using Microsoft.AspNetCore.Identity;

namespace Attendance.Infrastructure.Identity;

/// <summary>
/// A login account (employee or company admin). Lives in Infrastructure so Domain does not depend on ASP.NET Identity.
/// Not globally filtered by tenant: login runs before a tenant is known. Tenant scoping for users is explicit, in one place.
/// </summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public const int FullNameMaxLength = 200;

    public Guid TenantId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
}
