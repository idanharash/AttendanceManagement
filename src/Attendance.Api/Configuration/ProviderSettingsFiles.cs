using Microsoft.Extensions.Configuration.Json;

namespace Attendance.Api.Configuration;

internal static class ProviderSettingsFiles
{
    public static readonly string[] Files = ["timeproviders.ipgeolocation.json", "timeproviders.timezonedb.json"];

    /// <summary>
    /// Adds each provider's settings file right after appsettings.{Environment}.json, so user-secrets, environment
    /// variables and the command line still override it (that is where the API keys come from).
    /// </summary>
    public static void AddProviderSettingsFiles(this ConfigurationManager configuration, IHostEnvironment environment)
    {
        var sources = configuration.Sources;
        var insertAt = sources
            .Select((source, index) => (source, index))
            .LastOrDefault(s => s.source is JsonConfigurationSource { Path: { } path }
                && path.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)).index + 1;

        foreach (var file in Files)
        {
            sources.Insert(insertAt++, new JsonConfigurationSource
            {
                Path = file,
                Optional = false,
                ReloadOnChange = false,
                FileProvider = environment.ContentRootFileProvider,
            });
        }
    }
}
