using System.Diagnostics;
using System.Net;
using Attendance.Application.Time;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Time;
using Microsoft.Extensions.Logging;
using static Attendance.UnitTests.Time.TimeTestSupport;

namespace Attendance.UnitTests.Time;

public sealed class FallbackTimeProviderTests
{
    private const string Zone = "Europe/Zurich";
    private static readonly DateTime PrimaryTime = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime FallbackTime = new(2026, 12, 2, 9, 0, 1, DateTimeKind.Utc);

    private readonly CaptureLogger<FallbackTimeProvider> _logger = new();

    [Fact]
    public async Task Primary_success_does_not_ask_the_fallback()
    {
        var primary = FakeAdapter.Returning(TimeProviderNames.IpGeolocation, PrimaryTime);
        var fallback = FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, FallbackTime);

        var result = await Fallback(Options(), _logger, fallback, primary).GetCurrentTimeAsync(Zone, Ct);

        Assert.Equal(PrimaryTime, result.Value.UtcInstant);
        Assert.Equal(0, fallback.Calls);
    }

    public static TheoryData<string> PrimaryFailures => ["transport", "invalid", "timeout"];

    [Theory]
    [MemberData(nameof(PrimaryFailures))]
    public async Task Primary_failure_or_timeout_falls_back(string failure)
    {
        var primary = failure switch
        {
            "transport" => new FakeAdapter(TimeProviderNames.IpGeolocation, _ => throw new HttpRequestException(HttpRequestError.ConnectionError)),
            "invalid" => new FakeAdapter(TimeProviderNames.IpGeolocation, _ => throw new TimeProviderException("bad")),
            _ => FakeAdapter.Hanging(TimeProviderNames.IpGeolocation),
        };
        var fallback = FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, FallbackTime);

        var result = await Fallback(Options(), _logger, primary, fallback).GetCurrentTimeAsync(Zone, Ct);

        Assert.Equal(FallbackTime, result.Value.UtcInstant);
        Assert.Equal(1, primary.Calls);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains(TimeProviderNames.IpGeolocation));
    }

    [Fact]
    public async Task Both_failing_returns_unavailable()
    {
        var primary = FakeAdapter.Hanging(TimeProviderNames.IpGeolocation);
        var fallback = new FakeAdapter(TimeProviderNames.TimeZoneDb, _ => throw new HttpRequestException(HttpRequestError.NameResolutionError));

        var result = await Fallback(Options(), _logger, primary, fallback).GetCurrentTimeAsync(Zone, Ct);

        Assert.Same(IExternalTimeProvider.TimeUnavailable, result.Error);
        Assert.Equal((1, 1), (primary.Calls, fallback.Calls));
        Assert.Contains(_logger.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Caller_cancellation_throws_and_does_not_fall_back()
    {
        var primary = FakeAdapter.Hanging(TimeProviderNames.IpGeolocation);
        var fallback = FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, FallbackTime);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        caller.CancelAfter(TimeSpan.FromMilliseconds(50)); // before the 2 s attempt timeout
        var provider = Fallback(Options(attemptTimeout: TimeSpan.FromSeconds(2)), _logger, primary, fallback);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetCurrentTimeAsync(Zone, caller.Token));

        Assert.Equal(0, fallback.Calls);
        Assert.DoesNotContain(_logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Configured_order_is_used()
    {
        var ipGeolocation = FakeAdapter.Returning(TimeProviderNames.IpGeolocation, PrimaryTime);
        var timeZoneDb = FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, FallbackTime);
        var options = Options(primary: TimeProviderNames.TimeZoneDb, fallback: TimeProviderNames.IpGeolocation);

        var result = await Fallback(options, _logger, ipGeolocation, timeZoneDb).GetCurrentTimeAsync(Zone, Ct);

        Assert.Equal(FallbackTime, result.Value.UtcInstant);
        Assert.Equal(0, ipGeolocation.Calls);
    }

    [Fact]
    public async Task Disabled_fallback_is_never_asked()
    {
        var primary = new FakeAdapter(TimeProviderNames.IpGeolocation, _ => throw new TimeProviderException("bad"));
        var fallback = FakeAdapter.Returning(TimeProviderNames.TimeZoneDb, FallbackTime);

        var result = await Fallback(Options(fallbackEnabled: false), _logger, primary, fallback).GetCurrentTimeAsync(Zone, Ct);

        Assert.Same(IExternalTimeProvider.TimeUnavailable, result.Error);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task Timeout_covers_reading_the_response_body()
    {
        // Headers arrive at once; the body never finishes.
        var slowBody = TimeZoneDb(new StubHandler((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangingStream()) })));
        var fallback = FakeAdapter.Returning(TimeProviderNames.IpGeolocation, FallbackTime);
        var options = Options(primary: TimeProviderNames.TimeZoneDb, fallback: TimeProviderNames.IpGeolocation);
        var stopwatch = Stopwatch.StartNew();

        var result = await Fallback(options, _logger, slowBody, fallback).GetCurrentTimeAsync(Zone, Ct);

        Assert.Equal(FallbackTime, result.Value.UtcInstant);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"Took {stopwatch.Elapsed}.");
        Assert.Contains(_logger.Entries, e => e.Message.Contains("did not answer within"));
    }

    [Fact]
    public async Task Api_keys_never_reach_the_logs()
    {
        // Real adapters: one answers 401 with the key echoed in the body, the other fails at transport level.
        var primary = IpGeolocation(new StubHandler(Json($$"""{"message":"bad key {{IpGeolocationKey}}"}""", HttpStatusCode.Unauthorized)));
        var fallback = TimeZoneDb(new StubHandler((request, _) =>
            throw new HttpRequestException($"Failed: {request.RequestUri}", null, HttpStatusCode.BadGateway)));

        var result = await Fallback(Options(), _logger, primary, fallback).GetCurrentTimeAsync(Zone, Ct);

        Assert.False(result.IsSuccess);
        Assert.NotEmpty(_logger.Entries);
        Assert.DoesNotContain(IpGeolocationKey, _logger.AllText);
        Assert.DoesNotContain(TimeZoneDbKey, _logger.AllText);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
