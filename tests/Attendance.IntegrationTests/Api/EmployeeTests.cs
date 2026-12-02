using System.Data.Common;
using System.Net;
using Attendance.Application.Employees;
using Attendance.Infrastructure.Identity;
using Attendance.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Attendance.IntegrationTests.Api;

public sealed class EmployeeTests(SqlServerFixture db) : IAsyncDisposable
{
    private readonly AppFactory _app = new(db);

    // ---------- Tenant isolation ----------

    [Fact]
    public async Task An_admin_lists_only_the_users_of_their_own_tenant()
    {
        var tenantA = await _app.CreateTenantAsync();
        var tenantB = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenantA.Admin);

        var employees = await admin.GetJsonAsync<List<EmployeeSummary>>("/api/employees");

        Assert.Equal(
            new[] { tenantA.Admin.Id, tenantA.Employee.Id }.Order(),
            employees.Select(e => e.Id).Order());
        Assert.DoesNotContain(employees, e => e.Id == tenantB.Employee.Id);
    }

    [Fact]
    public async Task Another_tenants_employee_is_not_found_and_cannot_be_deactivated()
    {
        var tenantA = await _app.CreateTenantAsync();
        var tenantB = await _app.CreateTenantAsync();
        using var adminA = await SignedInAsync(tenantA.Admin);

        using var get = await adminA.GetAsync($"/api/employees/{tenantB.Employee.Id}");
        using var deactivate = await adminA.PostAsync($"/api/employees/{tenantB.Employee.Id}/deactivate");

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deactivate.StatusCode);
        using var adminB = await SignedInAsync(tenantB.Admin);
        Assert.True((await adminB.GetJsonAsync<EmployeeSummary>($"/api/employees/{tenantB.Employee.Id}")).IsActive);
    }

    // ---------- Create ----------

    [Fact]
    public async Task A_created_employee_belongs_to_the_admins_tenant_and_can_log_in()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);
        var email = NewEmail();

        using var response = await admin.PostAsync("/api/employees", NewEmployee(email));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        var created = await admin.GetJsonAsync<List<EmployeeSummary>>("/api/employees");
        Assert.Contains(created, e => e.Email == email && e.Role == AppRoles.Employee && e.IsActive);

        using var employee = _app.CreateApiClient();
        await employee.SignInAsync(email);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_duplicate_email_returns_409_even_across_tenants(bool otherTenant)
    {
        var tenant = await _app.CreateTenantAsync();
        var existing = otherTenant ? (await _app.CreateTenantAsync()).Employee : tenant.Employee;
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.PostAsync("/api/employees", NewEmployee(existing.Email.ToUpperInvariant()));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("not-an-email", AppFactory.Password)]
    [InlineData(null, "short")]
    [InlineData(null, "nouppercaseordigit")]
    public async Task Invalid_input_returns_400(string? email, string password)
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.PostAsync("/api/employees", new { email = email ?? NewEmail(), fullName = "New Employee", password });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Concurrent_creation_with_the_same_email_creates_one_user_and_returns_409_to_the_rest()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);
        var email = NewEmail();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => admin.PostAsync("/api/employees", NewEmployee(email))));

        var statuses = responses.Select(r => r.StatusCode).ToList();
        foreach (var response in responses) response.Dispose();
        Assert.Equal(1, statuses.Count(s => s == HttpStatusCode.Created));
        Assert.All(statuses.Where(s => s != HttpStatusCode.Created), s => Assert.Equal(HttpStatusCode.Conflict, s));
        Assert.Equal(1, await CountUsersAsync(email));
    }

    [Fact]
    public async Task The_unique_index_alone_turns_a_duplicate_email_into_409()
    {
        // Without Identity's validators, only the database's unique index can catch the duplicate:
        // this is the path a concurrent request takes when it passes the validator check in parallel.
        await using var app = new AppFactory(db, services => services.RemoveAll<IUserValidator<AppUser>>());
        var tenant = await _app.CreateTenantAsync();
        using var admin = app.CreateApiClient();
        await admin.SignInAsync(tenant.Admin.Email);

        using var response = await admin.PostAsync("/api/employees", NewEmployee(tenant.Employee.Email));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(1, await CountUsersAsync(tenant.Employee.Email));
    }

    [Fact]
    public async Task If_saving_the_role_fails_the_user_is_rolled_back()
    {
        // The role INSERT reaches the database and then fails, so the user row was already written
        // in the same transaction: the test proves it is rolled back, not merely never sent.
        await using var app = new AppFactory(db, services => services.AddSingleton<IInterceptor, FailAfterUserRoleInsert>());
        var tenant = await _app.CreateTenantAsync(); // seeded with the normal app
        using var admin = app.CreateApiClient();
        await admin.SignInAsync(tenant.Admin.Email);
        var email = NewEmail();

        using var response = await admin.PostAsync("/api/employees", NewEmployee(email));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(0, await CountUsersAsync(email));
    }

    // ---------- Deactivate ----------

    [Fact]
    public async Task A_deactivated_employee_loses_their_session_and_cannot_log_in()
    {
        var tenant = await _app.CreateTenantAsync();
        using var employee = await SignedInAsync(tenant.Employee);
        using var admin = await SignedInAsync(tenant.Admin);

        using (var deactivate = await admin.PostAsync($"/api/employees/{tenant.Employee.Id}/deactivate"))
            Assert.Equal(HttpStatusCode.NoContent, deactivate.StatusCode);

        using var me = await employee.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        using var client = _app.CreateApiClient();
        using var login = await client.LoginAsync(tenant.Employee.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.False((await admin.GetJsonAsync<EmployeeSummary>($"/api/employees/{tenant.Employee.Id}")).IsActive);
    }

    [Fact]
    public async Task An_admin_cannot_deactivate_themselves()
    {
        var tenant = await _app.CreateTenantAsync();
        using var admin = await SignedInAsync(tenant.Admin);

        using var response = await admin.PostAsync($"/api/employees/{tenant.Admin.Id}/deactivate");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ---------- Helpers ----------

    private async Task<ApiClient> SignedInAsync(TestUser user)
    {
        var client = _app.CreateApiClient();
        await client.SignInAsync(user.Email);
        return client;
    }

    private static string NewEmail() => $"new-{Guid.NewGuid():N}@example.test";

    private static object NewEmployee(string email) => new { email, fullName = "New Employee", password = AppFactory.Password };

    private async Task<int> CountUsersAsync(string email)
    {
        await using var context = db.CreateContext(tenantId: null);
        return await context.Users.CountAsync(u => u.NormalizedEmail == email.ToUpperInvariant(), TestContext.Current.CancellationToken);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Lets any command that inserts a role assignment run, then fails it.</summary>
    private sealed class FailAfterUserRoleInsert : DbCommandInterceptor
    {
        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("INSERT INTO [AspNetUserRoles]", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Simulated failure after the role insert.")
                : ValueTask.FromResult(result);

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("INSERT INTO [AspNetUserRoles]", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Simulated failure after the role insert.")
                : ValueTask.FromResult(result);
    }
}
