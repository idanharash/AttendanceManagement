using System.Net.Http.Json;

namespace Attendance.IntegrationTests.Api;

/// <summary>Behaves like the SPA: keeps the session cookie and echoes the CSRF token on state-changing requests.</summary>
public sealed class ApiClient(HttpClient http) : IDisposable
{
    private const string CsrfHeader = "X-XSRF-TOKEN";
    private const string CsrfCookie = "XSRF-TOKEN";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public HttpClient Http => http;

    /// <summary>Gets a CSRF token for the current session and sends it on every later request.</summary>
    public async Task RefreshCsrfAsync()
    {
        using var response = await http.GetAsync("/api/auth/csrf", Ct);
        response.EnsureSuccessStatusCode();

        var token = response.Headers.GetValues("Set-Cookie")
            .Select(c => c.Split(';')[0])
            .Single(c => c.StartsWith(CsrfCookie + "=", StringComparison.Ordinal))[(CsrfCookie.Length + 1)..];

        http.DefaultRequestHeaders.Remove(CsrfHeader);
        http.DefaultRequestHeaders.Add(CsrfHeader, Uri.UnescapeDataString(token));
    }

    public async Task<HttpResponseMessage> LoginAsync(string email, string password = AppFactory.Password)
    {
        await RefreshCsrfAsync();
        var response = await http.PostAsJsonAsync("/api/auth/login", new { email, password }, Ct);
        if (response.IsSuccessStatusCode)
            await RefreshCsrfAsync(); // tokens are bound to the signed-in user
        return response;
    }

    public async Task SignInAsync(string email)
    {
        using var response = await LoginAsync(email);
        response.EnsureSuccessStatusCode();
    }

    public Task<HttpResponseMessage> GetAsync(string url) => http.GetAsync(url, Ct);

    public Task<HttpResponseMessage> PostAsync(string url, object? body = null) =>
        body is null ? http.PostAsync(url, content: null, Ct) : http.PostAsJsonAsync(url, body, Ct);

    public async Task<T> GetJsonAsync<T>(string url)
    {
        using var response = await http.GetAsync(url, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(Ct))!;
    }

    public void Dispose() => http.Dispose();
}
