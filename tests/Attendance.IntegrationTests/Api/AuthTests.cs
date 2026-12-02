using System.Net;
using System.Net.Http.Json;
using Attendance.Application.Employees;
using Attendance.Infrastructure.Identity;
using Attendance.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Attendance.IntegrationTests.Api;

public sealed class AuthTests(SqlServerFixture db) : IAsyncDisposable
{
    private readonly AppFactory _app = new(db);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Login_starts_a_session_with_the_users_tenant_and_role()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();

        await client.SignInAsync(tenant.Admin.Email);
        var me = await client.GetJsonAsync<MeDto>("/api/auth/me");

        Assert.Equal(tenant.Admin.Id, me.Id);
        Assert.Equal(tenant.Id, me.TenantId);
        Assert.Equal(tenant.Admin.Email, me.Email);
        Assert.Equal(AppRoles.CompanyAdmin, me.Role);
        Assert.Equal(tenant.Name, me.TenantName);
        Assert.Equal("Europe/Zurich", me.TimeZoneId);
    }

    public enum LoginFailure { UnknownEmail, WrongPassword, Deactivated, LockedOut }

    [Theory]
    [InlineData(LoginFailure.UnknownEmail)]
    [InlineData(LoginFailure.WrongPassword)]
    [InlineData(LoginFailure.Deactivated)]
    [InlineData(LoginFailure.LockedOut)]
    public async Task Every_login_failure_returns_the_same_401(LoginFailure failure)
    {
        var tenant = await _app.CreateTenantAsync();
        var email = tenant.Employee.Email;
        var password = AppFactory.Password;
        switch (failure)
        {
            case LoginFailure.UnknownEmail: email = $"nobody-{Guid.NewGuid():N}@example.test"; break;
            case LoginFailure.WrongPassword: password = "Wrong-Password-123"; break;
            case LoginFailure.Deactivated: await UpdateUserAsync(email, (users, u) => { u.IsActive = false; return users.UpdateAsync(u); }); break;
            case LoginFailure.LockedOut: await UpdateUserAsync(email, (users, u) => users.SetLockoutEndDateAsync(u, DateTimeOffset.UtcNow.AddHours(1))); break;
        }
        using var client = _app.CreateApiClient();

        using var response = await client.LoginAsync(email, password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(Ct);
        Assert.Equal("Invalid email or password.", problem!.Title);
        Assert.Null(response.Headers.Location);
    }

    [Theory]
    [InlineData("/api/auth/me")]
    [InlineData("/api/employees")]
    public async Task Without_a_session_the_api_returns_401_not_a_redirect(string url)
    {
        using var client = _app.CreateApiClient();

        using var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Login_without_a_csrf_token_is_rejected()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();

        using var response = await client.PostAsync("/api/auth/login", new { email = tenant.Admin.Email, password = AppFactory.Password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_state_changing_request_without_a_csrf_token_is_rejected()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();
        await client.SignInAsync(tenant.Admin.Email);
        client.Http.DefaultRequestHeaders.Remove("X-XSRF-TOKEN");

        using var response = await client.PostAsync($"/api/employees/{tenant.Employee.Id}/deactivate");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await client.GetJsonAsync<List<EmployeeSummary>>("/api/employees")).Single(e => e.Id == tenant.Employee.Id).IsActive);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);

        using (var logout = await client.PostAsync("/api/auth/logout"))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var me = await client.GetAsync("/api/auth/me");

        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task An_employee_cannot_use_admin_endpoints()
    {
        var tenant = await _app.CreateTenantAsync();
        using var client = _app.CreateApiClient();
        await client.SignInAsync(tenant.Employee.Email);

        using var list = await client.GetAsync("/api/employees");
        using var deactivate = await client.PostAsync($"/api/employees/{tenant.Admin.Id}/deactivate");

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deactivate.StatusCode);
    }

    private async Task UpdateUserAsync(string email, Func<UserManager<AppUser>, AppUser, Task<IdentityResult>> change)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = (await users.FindByEmailAsync(email))!;
        Assert.True((await change(users, user)).Succeeded);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private sealed record MeDto(Guid Id, Guid TenantId, string Email, string FullName, string Role, string TenantName, string TimeZoneId);
}
