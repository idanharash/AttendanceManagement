using Attendance.Domain.Shifts;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// One external time service. An adapter knows its provider's request and response format and checks the
/// response; it does not retry, time out or fall back (<see cref="FallbackTimeProvider"/> does that).
/// </summary>
internal interface ITimeProviderAdapter
{
    /// <summary>The configuration name (see <see cref="TimeProviderNames"/>).</summary>
    string Name { get; }

    /// <summary>
    /// Throws <see cref="TimeProviderException"/> for an unusable response, <see cref="HttpRequestException"/> for a
    /// transport failure and <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> fires.
    /// </summary>
    Task<TimeReading> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken);
}

/// <summary>
/// The provider answered, but not with a usable time. The message is safe to log: it never contains the
/// request URL (which carries the API key) or the response body.
/// </summary>
internal sealed class TimeProviderException(string message) : Exception(message);
