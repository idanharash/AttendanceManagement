using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Stores DateTime as UTC and marks values read from the database as UTC.
/// Refuses non-UTC values instead of converting them, so a local time can never be stored by mistake.
/// </summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => EnsureUtc(v),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
{
    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc
            ? value
            : throw new InvalidOperationException("Only UTC DateTime values can be stored.");
}
