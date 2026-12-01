namespace Attendance.Domain.Tenants;

/// <summary>A customer company. Each tenant has its own IANA time zone.</summary>
public sealed class Tenant
{
    public const int NameMaxLength = 200;
    public const int TimeZoneIdMaxLength = 64;

    public Guid Id { get; private set; }
    public string Name { get; private set; } = string.Empty;
    public string TimeZoneId { get; private set; } = string.Empty;

    private Tenant() { } // EF Core

    public Tenant(Guid id, string name, string timeZoneId)
    {
        if (id == Guid.Empty) throw new DomainException("Tenant ID is required.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > NameMaxLength)
            throw new DomainException($"Tenant name is required and must be at most {NameMaxLength} characters.");
        if (!IsIanaTimeZone(timeZoneId))
            throw new DomainException("Tenant time zone must be a valid IANA time zone ID.");

        Id = id;
        Name = name;
        TimeZoneId = timeZoneId;
    }

    private static bool IsIanaTimeZone(string? timeZoneId) =>
        !string.IsNullOrWhiteSpace(timeZoneId)
        && timeZoneId.Length <= TimeZoneIdMaxLength
        && TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone)
        && zone.HasIanaId;
}
