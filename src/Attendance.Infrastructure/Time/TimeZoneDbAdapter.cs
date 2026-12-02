using System.Text.Json.Serialization;
using Attendance.Domain.Shifts;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// TimeZoneDB v2.1: GET /v2.1/get-time-zone?key=...&amp;format=json&amp;by=zone&amp;zone={IANA zone}.
/// Its "timestamp" is the LOCAL time written as unix seconds, so UTC = timestamp - gmtOffset. Precision: one second.
/// </summary>
internal sealed class TimeZoneDbAdapter(HttpClient http, IOptions<TimeProvidersOptions> options) : ITimeProviderAdapter
{
    public const string Source = "timezonedb.com";

    public string Name => TimeProviderNames.TimeZoneDb;

    public async Task<TimeReading> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken)
    {
        var key = Uri.EscapeDataString(options.Value.TimeZoneDb.ApiKey);
        var uri = new Uri($"v2.1/get-time-zone?key={key}&format=json&by=zone&zone={Uri.EscapeDataString(timeZoneId)}", UriKind.Relative);

        var body = await ProviderHttp.GetJsonAsync<Response>(http, uri, cancellationToken);
        if (body.Status != "OK")
            throw new TimeProviderException("The response status is not OK.");
        if (body is not { ZoneName: { } zone, LocalTimestamp: { } local, GmtOffset: { } offsetSeconds })
            throw new TimeProviderException("The response is missing required fields.");

        ProviderTimeCheck.RequireConvertible((double)local - offsetSeconds, offsetSeconds);
        var utc = DateTime.UnixEpoch.AddSeconds(local - offsetSeconds);
        return ProviderTimeCheck.ToReading(Source, timeZoneId, zone, utc, TimeSpan.FromSeconds(offsetSeconds));
    }

    private sealed record Response(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("zoneName")] string? ZoneName,
        [property: JsonPropertyName("timestamp")] long? LocalTimestamp,
        [property: JsonPropertyName("gmtOffset")] long? GmtOffset);
}
