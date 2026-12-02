using Attendance.Domain.Shifts;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// Checks a provider's answer before it becomes an attendance timestamp: the zone is the one requested, the instant
/// is in a plausible range, and the provider's UTC offset matches this server's time zone data for that instant.
/// These checks catch a wrong zone, a wrong offset and garbage. They keep the data consistent; they cannot prove
/// that the time itself is accurate.
/// </summary>
internal static class ProviderTimeCheck
{
    // Fixed bounds, not "close to now": the server clock is never used for attendance time.
    private static readonly DateTime Earliest = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Latest = new(2100, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly double EarliestUnixSeconds = (Earliest - DateTime.UnixEpoch).TotalSeconds;
    private static readonly double LatestUnixSeconds = (Latest - DateTime.UnixEpoch).TotalSeconds;
    private static readonly double MaxOffsetSeconds = TimeSpan.FromHours(24).TotalSeconds;

    /// <summary>
    /// Checks a provider's raw numbers before an adapter converts them. Converting an extreme value would throw
    /// (<see cref="ArgumentOutOfRangeException"/>, <see cref="OverflowException"/>) and end the request with a 500;
    /// rejected here, it is a provider failure like any other and the fallback provider is asked.
    /// </summary>
    public static void RequireConvertible(double utcUnixSeconds, double offsetSeconds)
    {
        if (!(utcUnixSeconds >= EarliestUnixSeconds && utcUnixSeconds < LatestUnixSeconds))
            throw new TimeProviderException("The response contains an implausible instant.");
        if (!(Math.Abs(offsetSeconds) < MaxOffsetSeconds))
            throw new TimeProviderException("The response contains an implausible UTC offset.");
    }

    public static TimeReading ToReading(
        string source, string requestedZone, string? returnedZone, DateTime utcInstant, TimeSpan providerOffset)
    {
        if (!string.Equals(returnedZone, requestedZone, StringComparison.Ordinal))
            throw new TimeProviderException("The response is for a different time zone than requested.");

        if (utcInstant.Kind != DateTimeKind.Utc || utcInstant < Earliest || utcInstant >= Latest)
            throw new TimeProviderException("The response contains an implausible instant.");

        var expectedOffset = TimeZoneInfo.FindSystemTimeZoneById(requestedZone).GetUtcOffset(utcInstant);
        if (providerOffset != expectedOffset)
            throw new TimeProviderException(
                $"The response's UTC offset {providerOffset:c} does not match the time zone data ({expectedOffset:c}).");

        return new TimeReading(utcInstant, source);
    }
}
