using Attendance.Application.Common;
using Attendance.Domain.Shifts;

namespace Attendance.Application.Time;

/// <summary>
/// The only source of attendance timestamps. Implementations ask external time services; they never read the
/// server clock. The reading is checked for consistency (zone and UTC offset), which cannot prove it is accurate.
/// </summary>
public interface IExternalTimeProvider
{
    public static readonly Error TimeUnavailable =
        Error.Unavailable("time_unavailable", "The current time could not be obtained from any time service. Try again shortly.");

    /// <summary>
    /// The current instant for the given IANA time zone, or <see cref="TimeUnavailable"/> when no provider
    /// returned a valid reading. Cancellation by the caller is not a provider failure: it throws.
    /// </summary>
    Task<Result<TimeReading>> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken);
}
