using System.Net;
using Microsoft.Extensions.Options;

namespace Attendance.IntegrationTests.Startup;

public sealed class StartupTests
{
    [Fact]
    public async Task Api_starts_and_liveness_returns_200()
    {
        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Missing_connection_string_stops_startup_and_names_the_setting(string? connectionString)
    {
        await using var factory = new ApiFactory(connectionString);

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("ConnectionStrings:Attendance is required.", exception.Message);
    }
}
