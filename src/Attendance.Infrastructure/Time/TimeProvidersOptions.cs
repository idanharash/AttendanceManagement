using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Time;

/// <summary>
/// External time providers ("TimeProviders" section). General settings are in appsettings.json, each provider's
/// endpoint in its own timeproviders.{provider}.json file, and API keys in user-secrets or environment variables.
/// </summary>
public sealed class TimeProvidersOptions
{
    public const string Section = "TimeProviders";

    /// <summary>
    /// <see cref="TimeProviderModes.External"/> (default): the external providers. <see cref="TimeProviderModes.Demo"/>:
    /// a simulated clock (<see cref="DemoClockTimeProvider"/>), accepted only in the Demo environment.
    /// </summary>
    public string Mode { get; set; } = TimeProviderModes.External;

    public bool IsDemo => string.Equals(Mode, TimeProviderModes.Demo, StringComparison.OrdinalIgnoreCase);

    /// <summary>The provider asked first.</summary>
    public string Primary { get; set; } = string.Empty;

    /// <summary>The provider asked when the primary fails. Required unless <see cref="FallbackEnabled"/> is false.</summary>
    public string? Fallback { get; set; }

    /// <summary>Running with one provider is allowed only when this is explicitly set to false.</summary>
    public bool FallbackEnabled { get; set; } = true;

    /// <summary>Limit for one provider attempt: connect, send, receive and read the whole response body.</summary>
    public TimeSpan AttemptTimeout { get; set; }

    public TimeProviderApiOptions IpGeolocation { get; set; } = new();
    public TimeProviderApiOptions TimeZoneDb { get; set; } = new();

    /// <summary>The providers in the order they are asked.</summary>
    public IReadOnlyList<string> EnabledProviders =>
        FallbackEnabled && !string.IsNullOrWhiteSpace(Fallback) ? [Primary, Fallback] : [Primary];

    internal TimeProviderApiOptions? Api(string? provider) =>
        string.Equals(provider, TimeProviderNames.IpGeolocation, StringComparison.OrdinalIgnoreCase) ? IpGeolocation
        : string.Equals(provider, TimeProviderNames.TimeZoneDb, StringComparison.OrdinalIgnoreCase) ? TimeZoneDb
        : null;
}

public sealed class TimeProviderApiOptions
{
    public Uri? BaseUrl { get; set; }

    /// <summary>A secret: never logged, never part of an error message.</summary>
    public string ApiKey { get; set; } = string.Empty;
}

public static class TimeProviderModes
{
    public const string External = "External";
    public const string Demo = "Demo";
}

public static class TimeProviderNames
{
    public const string IpGeolocation = "IpGeolocation";
    public const string TimeZoneDb = "TimeZoneDb";
}

/// <summary>
/// Startup validation. Every enabled provider needs an HTTPS base URL and an API key; a disabled provider needs
/// nothing. Messages name the setting, never its value.
/// <paramref name="allowLoopbackHttp"/> (every environment except Production) also accepts <c>http://</c> for a
/// loopback host, so a local stub (WireMock in the load test) can stand in for a provider. Production always
/// requires HTTPS. The demo mode is refused outside the Demo environment (<paramref name="isDemoEnvironment"/>);
/// in demo mode no provider is called, so none needs a key.
/// </summary>
internal sealed class TimeProvidersOptionsValidator(bool allowLoopbackHttp, bool isDemoEnvironment) : IValidateOptions<TimeProvidersOptions>
{
    private const string Prefix = TimeProvidersOptions.Section + ":";
    private static readonly TimeSpan MaxAttemptTimeout = TimeSpan.FromSeconds(30);
    private static readonly string KnownProviders = $"{TimeProviderNames.IpGeolocation}, {TimeProviderNames.TimeZoneDb}";

    public ValidateOptionsResult Validate(string? name, TimeProvidersOptions options)
    {
        var failures = new List<string>();

        if (options.IsDemo)
            return isDemoEnvironment
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail($"{Prefix}Mode {TimeProviderModes.Demo} (simulated time) is allowed only in the {AppEnvironments.Demo} environment.");
        if (!string.Equals(options.Mode, TimeProviderModes.External, StringComparison.OrdinalIgnoreCase))
            failures.Add($"{Prefix}Mode must be {TimeProviderModes.External} or {TimeProviderModes.Demo}.");

        if (options.AttemptTimeout <= TimeSpan.Zero || options.AttemptTimeout > MaxAttemptTimeout)
            failures.Add($"{Prefix}AttemptTimeout must be greater than zero and at most {MaxAttemptTimeout:c}.");

        if (options.Api(options.Primary) is null)
            failures.Add($"{Prefix}Primary must be one of: {KnownProviders}.");

        if (options.FallbackEnabled)
        {
            if (string.IsNullOrWhiteSpace(options.Fallback))
                failures.Add($"{Prefix}Fallback is required. To run with the primary provider only, set {Prefix}FallbackEnabled to false.");
            else if (options.Api(options.Fallback) is null)
                failures.Add($"{Prefix}Fallback must be one of: {KnownProviders}.");
            else if (string.Equals(options.Fallback, options.Primary, StringComparison.OrdinalIgnoreCase))
                failures.Add($"{Prefix}Fallback must be a different provider than {Prefix}Primary.");
        }

        foreach (var provider in options.EnabledProviders)
        {
            if (options.Api(provider) is not { } api)
                continue; // already reported as an unknown provider

            var setting = Prefix + (ReferenceEquals(api, options.IpGeolocation) ? TimeProviderNames.IpGeolocation : TimeProviderNames.TimeZoneDb);
            if (api.BaseUrl is not { IsAbsoluteUri: true } url || !(url.Scheme == Uri.UriSchemeHttps || IsAllowedLoopbackHttp(url)))
                failures.Add(allowLoopbackHttp
                    ? $"{setting}:BaseUrl must be an absolute HTTPS URL (HTTP is allowed only for a loopback host outside Production)."
                    : $"{setting}:BaseUrl must be an absolute HTTPS URL.");
            if (string.IsNullOrWhiteSpace(api.ApiKey))
                failures.Add($"{setting}:ApiKey is required because this time provider is enabled.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private bool IsAllowedLoopbackHttp(Uri url) => allowLoopbackHttp && url.Scheme == Uri.UriSchemeHttp && url.IsLoopback;
}
