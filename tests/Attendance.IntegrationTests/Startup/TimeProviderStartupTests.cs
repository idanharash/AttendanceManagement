using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using Attendance.Application.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Attendance.IntegrationTests.Startup;

public sealed class TimeProviderStartupTests
{
    [Theory]
    [InlineData("TimeProviders:IpGeolocation:ApiKey", "TimeProviders:IpGeolocation:ApiKey is required")]
    [InlineData("TimeProviders:TimeZoneDb:ApiKey", "TimeProviders:TimeZoneDb:ApiKey is required")]
    public async Task Missing_key_of_an_enabled_provider_stops_startup(string setting, string expected)
    {
        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString, new Dictionary<string, string?> { [setting] = "" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains(expected, exception.Message);
        Assert.DoesNotContain(ApiFactory.IpGeolocationKey, exception.Message);
    }

    [Fact]
    public async Task Fallback_without_a_provider_stops_startup_unless_explicitly_disabled()
    {
        await using var implicitSingle = new ApiFactory(ApiFactory.PlaceholderConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:Fallback"] = "", ["TimeProviders:TimeZoneDb:ApiKey"] = "" });
        var exception = Assert.Throws<OptionsValidationException>(() => implicitSingle.CreateClient());
        Assert.Contains("TimeProviders:Fallback is required", exception.Message);

        await using var explicitSingle = new ApiFactory(ApiFactory.PlaceholderConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:FallbackEnabled"] = "false", ["TimeProviders:TimeZoneDb:ApiKey"] = "" });
        using var client = explicitSingle.CreateClient();
        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task Api_keys_never_reach_logs_exceptions_traces_or_http_events()
    {
        // The real registrations (HttpClientFactory, SocketsHttpHandler, logging) against a closed local port:
        // both providers fail at transport level after the request URL with the key has been built.
        var logs = new CapturingLoggerProvider();
        var activities = new ConcurrentBag<string>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => activities.Add($"{a.DisplayName} {string.Join(' ', a.TagObjects.Select(t => $"{t.Key}={t.Value}"))}"),
        };
        ActivitySource.AddActivityListener(activityListener);
        using var httpEvents = new HttpEventCapture();

        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString, new Dictionary<string, string?>
        {
            ["TimeProviders:IpGeolocation:BaseUrl"] = "https://127.0.0.1:1/",
            ["TimeProviders:TimeZoneDb:BaseUrl"] = "https://127.0.0.1:1/",
        }, logs);
        using var _ = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<IExternalTimeProvider>()
            .GetCurrentTimeAsync("Europe/Zurich", TestContext.Current.CancellationToken);

        Assert.Same(IExternalTimeProvider.TimeUnavailable, result.Error);
        Assert.Contains(logs.Entries, e => e.Contains("Time provider IpGeolocation") && e.Contains("FallbackTimeProvider"));
        Assert.Contains(activities, a => a.Contains("127.0.0.1")); // the HTTP client activity was captured
        Assert.NotEmpty(httpEvents.Payloads);                      // the HTTP event source was captured
        var everything = string.Join('\n', logs.Entries.Concat(activities).Concat(httpEvents.Payloads));
        Assert.DoesNotContain(ApiFactory.IpGeolocationKey, everything);
        Assert.DoesNotContain(ApiFactory.TimeZoneDbKey, everything);
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Entries);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{category} {formatter(state, exception)} {state} {exception}");
        }
    }

    /// <summary>The public System.Net.Http event source (request start/stop events, used by tracing tools).</summary>
    private sealed class HttpEventCapture : EventListener
    {
        public ConcurrentQueue<string> Payloads { get; } = new();

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Http")
                EnableEvents(source, EventLevel.Verbose, EventKeywords.All);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e) =>
            Payloads.Enqueue($"{e.EventName} {string.Join(' ', e.Payload ?? [])}");
    }
}
