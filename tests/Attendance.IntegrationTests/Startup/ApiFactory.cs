using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Attendance.IntegrationTests.Startup;

/// <summary>
/// Hosts the real API in memory. Runs in the "Testing" environment so developer user-secrets
/// are not loaded, and sets every required setting explicitly.
/// </summary>
public sealed class ApiFactory(string? connectionString) : WebApplicationFactory<Program>
{
    public const string PlaceholderConnectionString = "Server=unused;Database=unused;";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Attendance", connectionString);
    }
}
