using Attendance.Infrastructure.Health;
using Attendance.Infrastructure.Time;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Attendance.UnitTests.Time;

public sealed class TimeProviderHealthTests
{
    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
    private readonly TimeProviderStatus _status;
    private readonly TimeProviderHealthCheck _check;

    public TimeProviderHealthTests()
    {
        _status = new TimeProviderStatus(_clock);
        _check = new TimeProviderHealthCheck(_status, Microsoft.Extensions.Options.Options.Create(TimeTestSupport.Options()), _clock);
    }

    private async Task<HealthCheckResult> CheckAsync() =>
        await _check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Providers_never_called_are_unknown_and_healthy()
    {
        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal("unknown", result.Data[TimeProviderNames.IpGeolocation]);
        Assert.Equal("unknown", result.Data[TimeProviderNames.TimeZoneDb]);
    }

    [Fact]
    public async Task A_recent_failure_is_degraded_and_a_later_success_heals_it()
    {
        _status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Invalid);
        _status.Record(TimeProviderNames.TimeZoneDb, TimeProviderMetrics.Success);

        var degraded = await CheckAsync();
        Assert.Equal(HealthStatus.Degraded, degraded.Status);
        Assert.Equal("failed (invalid)", degraded.Data[TimeProviderNames.IpGeolocation]);
        Assert.Equal("healthy", degraded.Data[TimeProviderNames.TimeZoneDb]);

        _status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Success);
        Assert.Equal(HealthStatus.Healthy, (await CheckAsync()).Status);
    }

    [Fact]
    public async Task A_stale_result_is_unknown()
    {
        _status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Timeout);
        _clock.Advance(TimeProviderHealthCheck.StaleAfter + TimeSpan.FromSeconds(1));

        var result = await CheckAsync();

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal("unknown", result.Data[TimeProviderNames.IpGeolocation]);
    }

    [Fact]
    public void A_cancellation_by_the_caller_does_not_change_the_status()
    {
        _status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Success);
        _status.Record(TimeProviderNames.IpGeolocation, TimeProviderMetrics.Cancelled);

        Assert.True(_status.Latest(TimeProviderNames.IpGeolocation)!.Succeeded);
    }

    [Fact]
    public async Task The_fallback_chain_records_every_attempt()
    {
        var status = new TimeProviderStatus(_clock);
        var chain = TimeTestSupport.Fallback(TimeTestSupport.Options(attemptTimeout: TimeSpan.FromMilliseconds(50)),
            new CaptureLogger<FallbackTimeProvider>(), status,
            FakeAdapter.Hanging(TimeProviderNames.IpGeolocation),
            FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc)));

        await chain.GetCurrentTimeAsync("Europe/Zurich", TestContext.Current.CancellationToken);

        Assert.Equal(TimeProviderMetrics.Timeout, status.Latest(TimeProviderNames.IpGeolocation)!.Outcome);
        Assert.Equal(TimeProviderMetrics.Success, status.Latest(TimeProviderNames.TimeZoneDb)!.Outcome);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
