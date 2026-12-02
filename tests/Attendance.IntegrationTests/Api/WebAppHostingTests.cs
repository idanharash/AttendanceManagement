using System.Net;
using Attendance.IntegrationTests.Persistence;

namespace Attendance.IntegrationTests.Api;

/// <summary>The API serves the built React app from wwwroot on the same origin, without hiding API responses.</summary>
public sealed class WebAppHostingTests : IAsyncDisposable
{
    private const string IndexHtml = "<!doctype html><title>Attendance test page</title>";

    private readonly string _webRoot = Directory.CreateTempSubdirectory("attendance-webroot-").FullName;
    private readonly AppFactory _app;

    public WebAppHostingTests(SqlServerFixture db)
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), IndexHtml);
        Directory.CreateDirectory(Path.Combine(_webRoot, "assets"));
        File.WriteAllText(Path.Combine(_webRoot, "assets", "app.js"), "console.log('app');");
        _app = new AppFactory(db) { WebRoot = _webRoot };
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/report")] // a page address of the app, not a file
    public async Task The_app_is_served_without_a_session(string path)
    {
        using var client = _app.CreateApiClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(IndexHtml, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Static_assets_are_served_and_a_missing_file_is_not_answered_with_the_app()
    {
        using var client = _app.CreateApiClient();

        using (var asset = await client.GetAsync("/assets/app.js"))
            Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        // A path with a file extension never falls back to index.html; like every unmatched request it is
        // denied by default without a session.
        using (var missing = await client.GetAsync("/assets/missing.js"))
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
    }

    [Fact]
    public async Task Unknown_api_paths_are_not_answered_with_the_app()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();

        using (var anonymous = await client.GetAsync("/api/does-not-exist"))
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await client.SignInAsync(tenant.Employee.Email);
        using var signedIn = await client.GetAsync("/api/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, signedIn.StatusCode);
        Assert.Equal("application/problem+json", signedIn.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Api_endpoints_still_require_a_session()
    {
        using var client = _app.CreateApiClient();

        using var response = await client.GetAsync("/api/attendance/current");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_webRoot, recursive: true);
    }
}
