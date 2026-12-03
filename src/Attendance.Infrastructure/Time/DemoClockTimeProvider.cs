using Attendance.Application.Common;
using Attendance.Application.Time;
using Attendance.Domain.Shifts;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// Simulated time for the reviewer demo, so the application can be evaluated without provider API keys. Returns the
/// server clock with the source <see cref="Source"/>, so every timestamp it produces is visibly marked. The only
/// exception to "no server clock for attendance": registered only when TimeProviders:Mode is Demo, which startup
/// validation accepts only in the Demo environment (never in Production or Development).
/// </summary>
internal sealed class DemoClockTimeProvider(TimeProvider clock) : IExternalTimeProvider
{
    public const string Source = "demo-clock";

    public Task<Result<TimeReading>> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken) =>
        Task.FromResult<Result<TimeReading>>(new TimeReading(clock.GetUtcNow().UtcDateTime, Source));
}
