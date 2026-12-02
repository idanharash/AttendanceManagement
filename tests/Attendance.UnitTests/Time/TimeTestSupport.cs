using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Attendance.UnitTests.Time;

internal static class TimeTestSupport
{
    public const string IpGeolocationKey = "ipgeo-secret-key-123";
    public const string TimeZoneDbKey = "tzdb-secret-key-456";

    public static TimeProvidersOptions Options(
        string primary = TimeProviderNames.IpGeolocation,
        string? fallback = TimeProviderNames.TimeZoneDb,
        bool fallbackEnabled = true,
        TimeSpan? attemptTimeout = null) => new()
    {
        Primary = primary,
        Fallback = fallback,
        FallbackEnabled = fallbackEnabled,
        AttemptTimeout = attemptTimeout ?? TimeSpan.FromMilliseconds(300),
        IpGeolocation = new() { BaseUrl = new Uri("https://ipgeolocation.test/"), ApiKey = IpGeolocationKey },
        TimeZoneDb = new() { BaseUrl = new Uri("https://timezonedb.test/"), ApiKey = TimeZoneDbKey },
    };

    public static IpGeolocationAdapter IpGeolocation(StubHandler handler, TimeProvidersOptions? options = null)
    {
        options ??= Options();
        return new(new HttpClient(handler) { BaseAddress = options.IpGeolocation.BaseUrl }, Microsoft.Extensions.Options.Options.Create(options));
    }

    public static TimeZoneDbAdapter TimeZoneDb(StubHandler handler, TimeProvidersOptions? options = null)
    {
        options ??= Options();
        return new(new HttpClient(handler) { BaseAddress = options.TimeZoneDb.BaseUrl }, Microsoft.Extensions.Options.Options.Create(options));
    }

    public static FallbackTimeProvider Fallback(TimeProvidersOptions options, CaptureLogger<FallbackTimeProvider> logger, params ITimeProviderAdapter[] adapters) =>
        Fallback(options, logger, new TimeProviderStatus(TimeProvider.System), adapters);

    public static FallbackTimeProvider Fallback(TimeProvidersOptions options, CaptureLogger<FallbackTimeProvider> logger, TimeProviderStatus status, params ITimeProviderAdapter[] adapters)
    {
        var meters = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        return new(adapters, Microsoft.Extensions.Options.Options.Create(options), new TimeProviderMetrics(meters), status, logger);
    }

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>An HTTP handler that answers with a function and records the requests.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    public StubHandler(HttpResponseMessage response) : this((_, _) => Task.FromResult(response)) { }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        return respond(request, cancellationToken);
    }
}

/// <summary>A provider whose behavior the test chooses; counts calls.</summary>
internal sealed class FakeAdapter(string name, Func<CancellationToken, Task<TimeReading>> behave) : ITimeProviderAdapter
{
    public int Calls { get; private set; }
    public string Name => name;

    public Task<TimeReading> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken)
    {
        Calls++;
        return behave(cancellationToken);
    }

    public static FakeAdapter Returning(string name, DateTime utc) => new(name, _ => Task.FromResult(new TimeReading(utc, name)));

    public static FakeAdapter Hanging(string name) => new(name, async ct =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new System.Diagnostics.UnreachableException();
    });
}

internal sealed class CaptureLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception), exception));

    public string AllText => string.Join("\n", Entries.Select(e => $"{e.Message} {e.Exception}"));
}

/// <summary>A response body that never finishes: headers arrive, the body hangs until cancelled.</summary>
internal sealed class HangingStream : Stream
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
