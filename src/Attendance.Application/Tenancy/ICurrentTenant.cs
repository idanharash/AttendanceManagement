namespace Attendance.Application.Tenancy;

/// <summary>
/// The tenant of the authenticated user, taken from the identity's claims.
/// Both values are null when there is no authenticated tenant; data access then fails closed.
/// </summary>
public interface ICurrentTenant
{
    Guid? TenantId { get; }

    /// <summary>The tenant's IANA time zone, e.g. "Europe/Zurich".</summary>
    string? TimeZoneId { get; }
}
