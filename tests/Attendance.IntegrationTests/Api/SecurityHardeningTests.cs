using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Attendance.IntegrationTests.Persistence;
using Attendance.IntegrationTests.Startup;
using Microsoft.Extensions.Options;

namespace Attendance.IntegrationTests.Api;

/// <summary>Login rate limit per client IP, HSTS outside Development, HTTPS-only providers in Production.</summary>
public sealed class SecurityHardeningTests(SqlServerFixture db) : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly AppFactory _app = new(db) { LoginPermitLimit = 10 };

    [Fact]
    public async Task The_eleventh_login_attempt_in_a_minute_is_rejected_with_429()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();
        await client.RefreshCsrfAsync();

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            using var response = await client.Http.PostAsJsonAsync("/api/auth/login", new { email = "nobody@example.test", password = "Wrong-Password-1" }, Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // Even the right password is refused now: the limit applies before the credentials are checked.
        using var limited = await client.Http.PostAsJsonAsync("/api/auth/login", new { email = tenant.Employee.Email, password = AppFactory.Password }, Ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        var problem = JsonDocument.Parse(await limited.Content.ReadAsStringAsync(Ct)).RootElement;
        Assert.Equal(429, problem.GetProperty("status").GetInt32());

        // Only sign-in is limited.
        using var csrf = await client.GetAsync("/api/auth/csrf");
        Assert.Equal(HttpStatusCode.NoContent, csrf.StatusCode);
    }

    [Fact]
    public async Task Hsts_is_sent_outside_development()
    {
        using var client = _app.CreateClient(new() { BaseAddress = new Uri("https://attendance.example.com") });

        using var response = await client.GetAsync("/health/live", Ct);

        Assert.Contains("max-age=", string.Join(' ', response.Headers.GetValues("Strict-Transport-Security")));
    }

    [Theory]
    [InlineData("http://localhost:8089/")]
    [InlineData("http://127.0.0.1:8089/")]
    public async Task Production_rejects_http_provider_urls_even_on_loopback(string url)
    {
        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:IpGeolocation:BaseUrl"] = url }, environment: "Production");

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("TimeProviders:IpGeolocation:BaseUrl must be an absolute HTTPS URL.", exception.Message);
    }

    [Theory]
    [InlineData("Production", "https://api.ipgeolocation.io/")]
    [InlineData("Testing", "http://localhost:8089/")]
    public async Task Https_everywhere_and_loopback_http_outside_production_are_accepted(string environment, string url)
    {
        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:IpGeolocation:BaseUrl"] = url }, environment: environment);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync("/health/live", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Non_loopback_http_is_rejected_in_every_environment()
    {
        await using var factory = new ApiFactory(ApiFactory.PlaceholderConnectionString,
            new Dictionary<string, string?> { ["TimeProviders:TimeZoneDb:BaseUrl"] = "http://api.timezonedb.com/" });

        var exception = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());

        Assert.Contains("TimeProviders:TimeZoneDb:BaseUrl must be an absolute HTTPS URL", exception.Message);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
