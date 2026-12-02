using System.Globalization;
using System.Net;
using Attendance.Infrastructure.Time;
using static Attendance.UnitTests.Time.TimeTestSupport;

namespace Attendance.UnitTests.Time;

public sealed class ProviderAdapterTests
{
    // Zone, UTC instant, UTC offset in minutes (including DST) at that instant.
    public static TheoryData<string, string, int> Readings => new()
    {
        { "Europe/Zurich", "2026-12-02T09:15:30.123Z", 60 },        // winter
        { "Europe/Zurich", "2026-07-01T08:00:00.500Z", 120 },       // summer
        { "America/New_York", "2026-11-01T05:59:59.000Z", -240 },   // last second of EDT
        { "America/New_York", "2026-11-01T06:00:00.000Z", -300 },   // first second of EST
        { "Asia/Kolkata", "2026-12-02T09:15:30.000Z", 330 },        // half-hour offset
        { "Asia/Kathmandu", "2026-12-02T09:15:30.000Z", 345 },      // quarter-hour offset
    };

    [Theory]
    [MemberData(nameof(Readings))]
    public async Task IpGeolocation_returns_the_utc_instant_with_milliseconds(string zone, string utcText, int offsetMinutes)
    {
        var utc = ParseUtc(utcText);
        var unix = new DateTimeOffset(utc).ToUnixTimeMilliseconds() / 1000m;
        var handler = new StubHandler(Json(
            $$"""{"time_zone":{"name":"{{zone}}","offset_with_dst":{{Hours(offsetMinutes)}},"current_time_unix":{{unix.ToString(CultureInfo.InvariantCulture)}} } }"""));

        var reading = await IpGeolocation(handler).GetCurrentTimeAsync(zone, TestContext.Current.CancellationToken);

        Assert.Equal(utc, reading.UtcInstant);
        Assert.Equal(DateTimeKind.Utc, reading.UtcInstant.Kind);
        Assert.Equal(IpGeolocationAdapter.Source, reading.Source);
        Assert.Equal(
            $"https://ipgeolocation.test/v3/timezone?apiKey={IpGeolocationKey}&tz={Uri.EscapeDataString(zone)}",
            Assert.Single(handler.Requests).AbsoluteUri);
    }

    [Theory]
    [MemberData(nameof(Readings))]
    public async Task TimeZoneDb_converts_its_local_timestamp_to_utc(string zone, string utcText, int offsetMinutes)
    {
        var utc = ParseUtc(utcText);
        utc = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerSecond)); // TimeZoneDB has one-second precision
        var offsetSeconds = offsetMinutes * 60;
        var localTimestamp = new DateTimeOffset(utc).ToUnixTimeSeconds() + offsetSeconds;
        var handler = new StubHandler(Json(
            $$"""{"status":"OK","message":"","zoneName":"{{zone}}","gmtOffset":{{offsetSeconds}},"timestamp":{{localTimestamp}}}"""));

        var reading = await TimeZoneDb(handler).GetCurrentTimeAsync(zone, TestContext.Current.CancellationToken);

        Assert.Equal(utc, reading.UtcInstant);
        Assert.Equal(DateTimeKind.Utc, reading.UtcInstant.Kind);
        Assert.Equal(TimeZoneDbAdapter.Source, reading.Source);
        Assert.Equal(
            $"https://timezonedb.test/v2.1/get-time-zone?key={TimeZoneDbKey}&format=json&by=zone&zone={Uri.EscapeDataString(zone)}",
            Assert.Single(handler.Requests).AbsoluteUri);
    }

    // Unix 1796202930 = 2026-12-02T09:15:30Z, when Zurich is UTC+1.
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"message":"Provided API key is not valid."}""")]
    [InlineData(HttpStatusCode.TooManyRequests, """{"message":"limit reached"}""")]
    [InlineData(HttpStatusCode.OK, "<html>not json</html>")]
    [InlineData(HttpStatusCode.OK, "{}")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Berlin","offset_with_dst":1,"current_time_unix":1796202930.0}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":2,"current_time_unix":1796202930.0}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1,"current_time_unix":0}}""")]
    // Extreme numbers: rejected before conversion, so they never throw anything but TimeProviderException (review finding 1)
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1,"current_time_unix":1e300}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1,"current_time_unix":-1e300}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1e20,"current_time_unix":1796202930.0}}""")]
    [InlineData(HttpStatusCode.OK, """{"time_zone":{"name":"Europe/Zurich","offset_with_dst":1e27,"current_time_unix":1796202930.0}}""")]
    public async Task IpGeolocation_rejects_unusable_responses(HttpStatusCode status, string body)
    {
        var adapter = IpGeolocation(new StubHandler(Json(body, status)));

        var ex = await Assert.ThrowsAsync<TimeProviderException>(() =>
            adapter.GetCurrentTimeAsync("Europe/Zurich", TestContext.Current.CancellationToken));

        Assert.DoesNotContain(IpGeolocationKey, ex.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"status":"FAILED","message":"Invalid API key."}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"FAILED","message":"Record not found."}""")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK"}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Berlin","gmtOffset":3600,"timestamp":1796206530}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Zurich","gmtOffset":7200,"timestamp":1796210130}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Zurich","gmtOffset":3600,"timestamp":3600}""")]
    // Extreme numbers (review finding 1)
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Zurich","gmtOffset":3600,"timestamp":9223372036854775807}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Zurich","gmtOffset":-9223372036854775808,"timestamp":1796206530}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"OK","zoneName":"Europe/Zurich","gmtOffset":9223372036854775807,"timestamp":1796206530}""")]
    public async Task TimeZoneDb_rejects_unusable_responses(HttpStatusCode status, string body)
    {
        var adapter = TimeZoneDb(new StubHandler(Json(body, status)));

        var ex = await Assert.ThrowsAsync<TimeProviderException>(() =>
            adapter.GetCurrentTimeAsync("Europe/Zurich", TestContext.Current.CancellationToken));

        Assert.DoesNotContain(TimeZoneDbKey, ex.ToString());
    }

    private static DateTime ParseUtc(string text) =>
        DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    private static string Hours(int minutes) => (minutes / 60m).ToString(CultureInfo.InvariantCulture);
}
