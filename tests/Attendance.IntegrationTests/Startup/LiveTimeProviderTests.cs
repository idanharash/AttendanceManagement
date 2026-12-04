using Attendance.Application.Time;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure;
using Attendance.Infrastructure.Time;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;

namespace Attendance.IntegrationTests.Startup;

/// <summary>
/// Opt-in smoke test against the REAL providers, with the developer's keys from user-secrets.
/// Run: $env:ATTENDANCE_LIVE_TIME_PROVIDERS = "1"; dotnet test --project tests/Attendance.IntegrationTests -- --filter-class "*LiveTimeProviderTests"
/// Uses about 5 requests per provider (TimeZoneDB free tier: 1 request per second, so calls are spaced).
/// </summary>
public sealed class LiveTimeProviderTests
{
    private static readonly string[] Zones = ["Europe/Zurich", "America/New_York", "Asia/Kolkata", "Asia/Kathmandu"];

    [Fact]
    public async Task Both_real_providers_return_consistent_times()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ATTENDANCE_LIVE_TIME_PROVIDERS") == "1",
            "Live provider test is opt-in: set ATTENDANCE_LIVE_TIME_PROVIDERS=1.");
        var ct = TestContext.Current.CancellationToken;
        var output = TestContext.Current.TestOutputHelper!;

        foreach (var zone in Zones)
        {
            var ipGeolocation = await ReadAsync(TimeProviderNames.IpGeolocation, zone, ct);
            var timeZoneDb = await ReadAsync(TimeProviderNames.TimeZoneDb, zone, ct);

            output.WriteLine($"{zone}: {ipGeolocation.Source} {ipGeolocation.UtcInstant:O} | {timeZoneDb.Source} {timeZoneDb.UtcInstant:O}");
            // Two sequential calls, a second apart at most plus latency; TimeZoneDB truncates to whole seconds.
            Assert.InRange((ipGeolocation.UtcInstant - timeZoneDb.UtcInstant).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(5));
            await Task.Delay(TimeSpan.FromSeconds(1.1), ct);
        }
    }

    [Fact]
    public async Task Rejected_primary_key_falls_back_to_the_real_fallback()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("ATTENDANCE_LIVE_TIME_PROVIDERS") == "1",
            "Live provider test is opt-in: set ATTENDANCE_LIVE_TIME_PROVIDERS=1.");
        var logs = new ListLoggerProvider();

        var reading = await ReadAsync(TimeProviderNames.IpGeolocation, "Europe/Zurich", TestContext.Current.CancellationToken, new()
        {
            ["TimeProviders:FallbackEnabled"] = "true",
            ["TimeProviders:Fallback"] = TimeProviderNames.TimeZoneDb,
            ["TimeProviders:IpGeolocation:ApiKey"] = "invalid-key-for-live-test",
        }, logs);

        await Task.Delay(TimeSpan.FromSeconds(1.1), TestContext.Current.CancellationToken); // TimeZoneDB: 1 request/second
        foreach (var entry in logs.Entries)
            TestContext.Current.TestOutputHelper!.WriteLine(entry);
        Assert.Equal("timezonedb.com", reading.Source);
        Assert.Contains(logs.Entries, e => e.Contains("IpGeolocation") && e.Contains("401"));
        Assert.DoesNotContain(logs.Entries, e => e.Contains("invalid-key-for-live-test"));
    }

    private static async Task<TimeReading> ReadAsync(string provider, string zone, CancellationToken ct,
        Dictionary<string, string?>? overrides = null, ILoggerProvider? logs = null)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(ApiProjectDirectory())
            .AddJsonFile("appsettings.json")
            .AddJsonFile("timeproviders.ipgeolocation.json")
            .AddJsonFile("timeproviders.timezonedb.json")
            .AddUserSecrets("attendance-management-api")
            .AddEnvironmentVariables()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TimeProviders:Primary"] = provider,
                ["TimeProviders:FallbackEnabled"] = "false",
                ["TimeProviders:AttemptTimeout"] = "00:00:05",
            })
            .AddInMemoryCollection(overrides ?? [])
            .Build();

        var services = new ServiceCollection()
            .AddLogging(l => { if (logs is not null) l.AddProvider(logs); })
            // No host here: register the environment that AddInfrastructure's options validation reads.
            .AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = Environments.Development })
            .AddInfrastructure(configuration);
        await using var root = services.BuildServiceProvider();
        await using var scope = root.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<IExternalTimeProvider>().GetCurrentTimeAsync(zone, ct);
        Assert.True(result.IsSuccess, $"{provider} failed for {zone} (check the key in user-secrets and the test log).");
        return result.Value;
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Entries { get; } = new();
        public ILogger CreateLogger(string categoryName) => new Logger(Entries);
        public void Dispose() { }

        private sealed class Logger(System.Collections.Concurrent.ConcurrentQueue<string> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue($"{logLevel}: {formatter(state, exception)}");
        }
    }

    private static string ApiProjectDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AttendanceManagement.slnx")))
            directory = directory.Parent;
        return Path.Combine(directory?.FullName ?? throw new InvalidOperationException("Repository root not found."), "src", "Attendance.Api");
    }
}
