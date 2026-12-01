namespace Attendance.Domain;

/// <summary>An entity that belongs to exactly one tenant. Persistence filters reads and checks writes by <see cref="TenantId"/>.</summary>
public interface ITenantOwned
{
    Guid TenantId { get; }
}
