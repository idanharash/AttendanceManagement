using Attendance.Infrastructure.Time;
using static Attendance.UnitTests.Time.TimeTestSupport;

namespace Attendance.UnitTests.Time;

public sealed class TimeProvidersOptionsTests
{
    private static readonly TimeProvidersOptionsValidator Validator = new(allowLoopbackHttp: false, isDemoEnvironment: false);

    [Fact]
    public void Both_providers_configured_is_valid() =>
        Assert.True(Validator.Validate(null, Options()).Succeeded);

    [Fact]
    public void Single_provider_is_valid_only_when_the_fallback_is_explicitly_disabled()
    {
        var options = Options(fallback: null, fallbackEnabled: false);
        options.TimeZoneDb = new(); // disabled provider: no URL, no key needed

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    public static TheoryData<string, string> Invalid => new()
    {
        { "missing primary key", "TimeProviders:IpGeolocation:ApiKey is required" },
        { "missing fallback key", "TimeProviders:TimeZoneDb:ApiKey is required" },
        { "no fallback configured", "TimeProviders:Fallback is required. To run with the primary provider only, set TimeProviders:FallbackEnabled to false." },
        { "unknown primary", "TimeProviders:Primary must be one of" },
        { "same provider twice", "TimeProviders:Fallback must be a different provider" },
        { "http url", "TimeProviders:TimeZoneDb:BaseUrl must be an absolute HTTPS URL." },
        { "zero timeout", "TimeProviders:AttemptTimeout must be greater than zero" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_settings_are_named_without_printing_values(string scenario, string expected)
    {
        var options = Options();
        switch (scenario)
        {
            case "missing primary key": options.IpGeolocation.ApiKey = " "; break;
            case "missing fallback key": options.TimeZoneDb.ApiKey = ""; break;
            case "no fallback configured": options.Fallback = null; break;
            case "unknown primary": options.Primary = "TimeApiIo"; break;
            case "same provider twice": options.Fallback = TimeProviderNames.IpGeolocation; break;
            case "http url": options.TimeZoneDb.BaseUrl = new Uri("http://api.timezonedb.com/"); break;
            case "zero timeout": options.AttemptTimeout = TimeSpan.Zero; break;
        }

        var result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(expected, result.FailureMessage);
        Assert.DoesNotContain(IpGeolocationKey, result.FailureMessage);
        Assert.DoesNotContain(TimeZoneDbKey, result.FailureMessage);
    }

    [Theory]
    [InlineData("http://localhost:8089/", false, true)]
    [InlineData("http://127.0.0.1:8089/", false, true)]
    [InlineData("http://[::1]:8089/", false, true)]
    [InlineData("http://wiremock.internal:8089/", false, false)]
    [InlineData("http://localhost:8089/", true, false)]
    [InlineData("https://localhost:8443/", true, true)]
    public void Http_is_accepted_only_for_a_loopback_host_outside_production(string url, bool production, bool valid)
    {
        var options = Options();
        options.IpGeolocation.BaseUrl = new Uri(url);

        var result = new TimeProvidersOptionsValidator(allowLoopbackHttp: !production, isDemoEnvironment: false).Validate(null, options);

        Assert.Equal(valid, result.Succeeded);
    }

    // Simulated time (reviewer demo): only in the Demo environment, and then no provider needs a key.
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Demo_mode_is_accepted_only_in_the_demo_environment(bool demoEnvironment, bool valid)
    {
        var options = Options();
        options.Mode = TimeProviderModes.Demo;
        options.IpGeolocation.ApiKey = options.TimeZoneDb.ApiKey = "";

        var result = new TimeProvidersOptionsValidator(allowLoopbackHttp: false, isDemoEnvironment: demoEnvironment).Validate(null, options);

        Assert.Equal(valid, result.Succeeded);
        if (!valid)
            Assert.Contains("TimeProviders:Mode Demo (simulated time) is allowed only in the Demo environment.", result.FailureMessage);
    }

    [Fact]
    public void An_unknown_mode_is_rejected()
    {
        var options = Options();
        options.Mode = "Simulated";

        Assert.Contains("TimeProviders:Mode must be External or Demo.", Validator.Validate(null, options).FailureMessage);
    }
}
