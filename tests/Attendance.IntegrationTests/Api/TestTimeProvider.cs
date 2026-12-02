using System.Collections.Concurrent;
using Attendance.Application.Common;
using Attendance.Application.Time;
using Attendance.Domain.Shifts;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// Replaces the external time providers in API tests, so the production code contains no fake.
/// Returns queued times first, otherwise a time that advances by one second per call; can be switched to unavailable.
/// </summary>
public sealed class TestTimeProvider : IExternalTimeProvider
{
    public const string Source = "test-provider";

    private readonly ConcurrentQueue<DateTime> _queued = new();
    private readonly object _lock = new();
    private DateTime _next = new(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc);
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);
    public bool Unavailable { get; set; }
    public ConcurrentQueue<string> RequestedZones { get; } = new();

    /// <summary>Optional wait before answering, to let concurrent requests overlap.</summary>
    public Func<Task>? BeforeAnswer { get; set; }

    /// <summary>The next answers, in order (UTC).</summary>
    public void Enqueue(params DateTime[] utc)
    {
        foreach (var t in utc)
            _queued.Enqueue(DateTime.SpecifyKind(t, DateTimeKind.Utc));
    }

    public async Task<Result<TimeReading>> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        RequestedZones.Enqueue(timeZoneId);
        if (BeforeAnswer is not null)
            await BeforeAnswer();
        if (Unavailable)
            return IExternalTimeProvider.TimeUnavailable;

        if (_queued.TryDequeue(out var queued))
            return new TimeReading(queued, Source);
        lock (_lock)
        {
            var now = _next;
            _next = _next.AddSeconds(1);
            return new TimeReading(now, Source);
        }
    }
}
