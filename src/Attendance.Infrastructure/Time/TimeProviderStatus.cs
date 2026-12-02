using System.Collections.Concurrent;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// The latest outcome of each time provider, taken from real clock-in/clock-out calls. The readiness check reads it
/// instead of calling the providers, so health probes never spend provider quota.
/// </summary>
public sealed class TimeProviderStatus(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, ProviderAttempt> _latest = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Records an attempt. A cancellation by the caller says nothing about the provider and is ignored.</summary>
    public void Record(string provider, string outcome)
    {
        if (outcome == TimeProviderMetrics.Cancelled)
            return;
        _latest[provider] = new ProviderAttempt(outcome, clock.GetUtcNow());
    }

    public ProviderAttempt? Latest(string provider) => _latest.TryGetValue(provider, out var attempt) ? attempt : null;
}

/// <param name="Outcome">A <see cref="TimeProviderMetrics"/> outcome: success, timeout, error or invalid.</param>
public sealed record ProviderAttempt(string Outcome, DateTimeOffset At)
{
    public bool Succeeded => Outcome == TimeProviderMetrics.Success;
}
