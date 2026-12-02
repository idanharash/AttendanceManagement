using System.Security.Claims;
using Attendance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Identity;

/// <summary>
/// Adds the tenant context to the user's identity at login, and again whenever the security stamp is
/// revalidated, so a changed tenant time zone reaches existing sessions without a new login.
/// </summary>
public sealed class TenantClaimsPrincipalFactory(
    UserManager<AppUser> userManager,
    RoleManager<IdentityRole<Guid>> roleManager,
    IOptions<IdentityOptions> options,
    AttendanceDbContext db)
    : UserClaimsPrincipalFactory<AppUser, IdentityRole<Guid>>(userManager, roleManager, options)
{
    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(AppUser user)
    {
        var identity = await base.GenerateClaimsAsync(user);

        var tenant = await db.Tenants
            .Where(t => t.Id == user.TenantId)
            .Select(t => new { t.Name, t.TimeZoneId })
            .SingleAsync();

        identity.AddClaims(
        [
            new Claim(TenantClaimTypes.TenantId, user.TenantId.ToString()),
            new Claim(TenantClaimTypes.TimeZoneId, tenant.TimeZoneId),
            new Claim(TenantClaimTypes.TenantName, tenant.Name),
            new Claim(TenantClaimTypes.FullName, user.FullName),
        ]);
        return identity;
    }
}
