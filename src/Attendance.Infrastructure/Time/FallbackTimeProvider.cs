using System.Diagnostics;
using System.Diagnostics.Metrics;
using Attendance.Application.Common;
using Attendance.Application.Time;
using Attendance.Domain.Shifts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// Asks the configured providers in order (primary, then fallback) and returns the first valid reading.
/// Each attempt has its own timeout covering the whole operation, including reading the response body.
/// A provider timeout moves on to the next provider; cancellation by the caller stops everything and throws.
/// No retries, caching, circuit breaker or parallel calls (see DECISIONS.md, production improvements).
/// </summary>
internal sealed partial class FallbackTimeProvider : IExternalTimeProvider
{
    private readonly ITimeProviderAdapter[] _chain;
    private readonly TimeSpan _attemptTimeout;
    private readonly TimeProviderMetrics _metrics;
    private readonly TimeProviderStatus _status;
    private readonly ILogger<FallbackTimeProvider> _logger;

    public FallbackTimeProvider(
        IEnumerable<ITimeProviderAdapter> adapters,
        IOptions<TimeProvidersOptions> options,
        TimeProviderMetrics metrics,
        TimeProviderStatus status,
        ILogger<FallbackTimeProvider> logger)
    {
        var byName = adapters.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        _chain = options.Value.EnabledProviders.Select(name => byName[name]).ToArray();
        _attemptTimeout = options.Value.AttemptTimeout;
        _metrics = metrics;
        _status = status;
        _logger = logger;
    }

    public async Task<Result<TimeReading>> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken)
    {
        foreach (var provider in _chain)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attempt.CancelAfter(_attemptTimeout);
            var started = Stopwatch.GetTimestamp();
            string outcome;
            try
            {
                var reading = await provider.GetCurrentTimeAsync(timeZoneId, attempt.Token);
                Record(provider.Name, TimeProviderMetrics.Success, started);
                return reading;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller gave up (request aborted, shutdown): not a provider failure, do not fall back.
                Record(provider.Name, TimeProviderMetrics.Cancelled, started);
                throw;
            }
            catch (OperationCanceledException)
            {
                outcome = TimeProviderMetrics.Timeout;
                LogTimeout(provider.Name, _attemptTimeout);
            }
            catch (HttpRequestException ex)
            {
                // Logged by category only: the exception is not logged, so no URL can reach the log.
                outcome = TimeProviderMetrics.Error;
                LogTransportFailure(provider.Name, ex.HttpRequestError, (int?)ex.StatusCode);
            }
            catch (TimeProviderException ex)
            {
                outcome = TimeProviderMetrics.Invalid;
                LogInvalidResponse(provider.Name, ex.Message);
            }

            Record(provider.Name, outcome, started);
        }

        LogAllFailed(timeZoneId, _chain.Length);
        return IExternalTimeProvider.TimeUnavailable;
    }

    private void Record(string provider, string outcome, long started)
    {
        _metrics.Record(provider, outcome, Stopwatch.GetElapsedTime(started));
        _status.Record(provider, outcome);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Time provider {Provider} did not answer within {Timeout}.")]
    private partial void LogTimeout(string provider, TimeSpan timeout);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Time provider {Provider} request failed: {HttpRequestError} (HTTP status {StatusCode}).")]
    private partial void LogTransportFailure(string provider, HttpRequestError httpRequestError, int? statusCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Time provider {Provider} returned an unusable response: {Reason}")]
    private partial void LogInvalidResponse(string provider, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "No time provider returned a valid time for {TimeZoneId} ({ProviderCount} tried).")]
    private partial void LogAllFailed(string timeZoneId, int providerCount);
}

/// <summary>Meter "Attendance.TimeProviders": attempts per provider and outcome, and attempt duration.</summary>
public sealed class TimeProviderMetrics
{
    public const string MeterName = "Attendance.TimeProviders";
    public const string Success = "success", Timeout = "timeout", Error = "error", Invalid = "invalid", Cancelled = "cancelled";

    private readonly Counter<long> _requests;
    private readonly Histogram<double> _duration;

    public TimeProviderMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);
        _requests = meter.CreateCounter<long>("time_provider.requests", description: "Time provider attempts by outcome.");
        _duration = meter.CreateHistogram<double>("time_provider.duration", unit: "s", description: "Duration of one time provider attempt.");
    }

    public void Record(string provider, string outcome, TimeSpan elapsed)
    {
        var tags = new TagList { { "provider", provider }, { "outcome", outcome } };
        _requests.Add(1, tags);
        _duration.Record(elapsed.TotalSeconds, tags);
    }
}
