namespace Attendance.Domain.Shifts;

/// <summary>
/// A timestamp obtained from an external time provider: a UTC instant and the provider that supplied it.
/// This is the only way an attendance timestamp enters the domain.
/// </summary>
public sealed record TimeReading
{
    public const int SourceMaxLength = 32;

    public DateTime UtcInstant { get; }
    public string Source { get; }

    public TimeReading(DateTime utcInstant, string source)
    {
        if (utcInstant.Kind != DateTimeKind.Utc)
            throw new DomainException("Time reading must be in UTC.");
        if (string.IsNullOrWhiteSpace(source) || source.Length > SourceMaxLength)
            throw new DomainException($"Time source is required and must be at most {SourceMaxLength} characters.");

        UtcInstant = utcInstant;
        Source = source;
    }
}
