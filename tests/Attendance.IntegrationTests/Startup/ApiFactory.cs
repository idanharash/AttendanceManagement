using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Attendance.IntegrationTests.Startup;

/// <summary>
/// Hosts the real API in memory. Runs in the "Testing" environment so developer user-secrets
/// are not loaded, and sets every required setting explicitly. <paramref name="settings"/> override the defaults;
/// <paramref name="logs"/> receives every log entry at every level.
/// </summary>
public sealed class ApiFactory(
    string? connectionString,
    IReadOnlyDictionary<string, string?>? settings = null,
    ILoggerProvider? logs = null,
    string environment = "Testing") : WebApplicationFactory<Program>
{
    public const string PlaceholderConnectionString = "Server=unused;Database=unused;";
    public const string IpGeolocationKey = "test-ipgeolocation-key";
    public const string TimeZoneDbKey = "test-timezonedb-key";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("ConnectionStrings:Attendance", connectionString);
        builder.UseSetting("TimeProviders:IpGeolocation:ApiKey", IpGeolocationKey);
        builder.UseSetting("TimeProviders:TimeZoneDb:ApiKey", TimeZoneDbKey);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
            builder.UseSetting(key, value);

        if (logs is not null)
            builder.ConfigureLogging(l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace).AddFilter(_ => true));
    }
}
