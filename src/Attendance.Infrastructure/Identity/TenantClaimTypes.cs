namespace Attendance.Infrastructure.Identity;

/// <summary>Claims added at login that carry the user's tenant context.</summary>
public static class TenantClaimTypes
{
    public const string TenantId = "tenant_id";
    public const string TimeZoneId = "tenant_tz";
    public const string TenantName = "tenant_name";
    public const string FullName = "full_name";
}
