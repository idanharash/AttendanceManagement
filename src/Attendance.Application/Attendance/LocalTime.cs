namespace Attendance.Application.Attendance;

/// <summary>
/// Converts stored UTC timestamps to a tenant's local time, and local dates and times to UTC.
/// Pure conversions with the time zone rules: no clock is read here.
/// </summary>
public static class LocalTime
{
    public static TimeZoneInfo FindZone(string timeZoneId) => TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);

    /// <summary>The local time with its UTC offset, so a time in a DST change is never ambiguous.</summary>
    public static DateTimeOffset ToLocal(DateTime utc, TimeZoneInfo zone)
    {
        if (utc.Kind != DateTimeKind.Utc)
            throw new ArgumentException("The timestamp must be UTC.", nameof(utc));
        return TimeZoneInfo.ConvertTime(new DateTimeOffset(utc), zone);
    }

    /// <summary>
    /// The UTC instant at which the local date starts. If midnight does not exist (a DST gap at midnight),
    /// the day starts at the first valid local time; if it occurs twice, at the first occurrence.
    /// </summary>
    public static DateTime StartOfDayUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(15);

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max() // the larger offset is the earlier instant
            : zone.GetUtcOffset(local);
        return DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
    }

    /// <summary>
    /// The UTC instant of a local wall time, or null when the time does not exist (skipped by a DST change) or occurs
    /// twice (repeated by a DST change), because it cannot then be converted without a guess.
    /// </summary>
    public static DateTime? ToUtcIfUnambiguous(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local))
            return null;
        return DateTime.SpecifyKind(local - zone.GetUtcOffset(local), DateTimeKind.Utc);
    }

    /// <summary>The UTC range [from, to) covering the local dates <paramref name="from"/> to <paramref name="to"/> inclusive.</summary>
    public static (DateTime FromUtc, DateTime ToUtc) DateRangeUtc(DateOnly from, DateOnly to, TimeZoneInfo zone) =>
        (StartOfDayUtc(from, zone), StartOfDayUtc(to.AddDays(1), zone));
}
