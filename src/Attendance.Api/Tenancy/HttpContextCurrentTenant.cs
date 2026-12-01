using Attendance.Application.Tenancy;
using Attendance.Infrastructure.Identity;

namespace Attendance.Api.Tenancy;

/// <summary>
/// Reads the tenant from the authenticated user's claims. Without an authenticated user,
/// or without a valid tenant claim, both values are null (fail closed).
/// </summary>
internal sealed class HttpContextCurrentTenant(IHttpContextAccessor httpContextAccessor) : ICurrentTenant
{
    public Guid? TenantId =>
        Guid.TryParse(FindClaim(TenantClaimTypes.TenantId), out var id) && id != Guid.Empty ? id : null;

    public string? TimeZoneId => TenantId is null ? null : FindClaim(TenantClaimTypes.TimeZoneId);

    private string? FindClaim(string type)
    {
        var user = httpContextAccessor.HttpContext?.User;
        return user?.Identity?.IsAuthenticated == true ? user.FindFirst(type)?.Value : null;
    }
}
