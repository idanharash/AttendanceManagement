using System.Text.Json.Serialization;
using Attendance.Domain.Shifts;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// ipgeolocation.io Timezone API v3: GET /v3/timezone?apiKey=...&amp;tz={IANA zone}.
/// Uses the UTC unix time with milliseconds and the current offset including DST (in hours).
/// </summary>
internal sealed class IpGeolocationAdapter(HttpClient http, IOptions<TimeProvidersOptions> options) : ITimeProviderAdapter
{
    public const string Source = "ipgeolocation.io";

    public string Name => TimeProviderNames.IpGeolocation;

    public async Task<TimeReading> GetCurrentTimeAsync(string timeZoneId, CancellationToken cancellationToken)
    {
        var key = Uri.EscapeDataString(options.Value.IpGeolocation.ApiKey);
        var uri = new Uri($"v3/timezone?apiKey={key}&tz={Uri.EscapeDataString(timeZoneId)}", UriKind.Relative);

        var body = await ProviderHttp.GetJsonAsync<Response>(http, uri, cancellationToken);
        if (body.TimeZone is not { Name: { } zone, UnixTime: { } unix, OffsetWithDst: { } offsetHours })
            throw new TimeProviderException("The response is missing required fields.");

        ProviderTimeCheck.RequireConvertible(unix, (double)offsetHours * 3600);
        var utc = DateTime.UnixEpoch.AddMilliseconds(Math.Round(unix * 1000));
        var offset = TimeSpan.FromMinutes((double)Math.Round(offsetHours * 60));
        return ProviderTimeCheck.ToReading(Source, timeZoneId, zone, utc, offset);
    }

    private sealed record Response([property: JsonPropertyName("time_zone")] ZoneTime? TimeZone);

    private sealed record ZoneTime(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("current_time_unix")] double? UnixTime,
        [property: JsonPropertyName("offset_with_dst")] decimal? OffsetWithDst);
}
