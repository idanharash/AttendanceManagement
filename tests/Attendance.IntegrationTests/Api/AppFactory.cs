using Attendance.Application.Employees;
using Attendance.Application.Time;
using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Persistence;
using Attendance.IntegrationTests.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Attendance.IntegrationTests.Api;

/// <summary>
/// The real API in memory, on the shared Testcontainers SQL Server. Sessions are revalidated on every request
/// so deactivation takes effect immediately. The external time providers are replaced by <see cref="Time"/>.
/// <paramref name="configureServices"/> lets a test replace a service.
/// </summary>
public sealed class AppFactory(SqlServerFixture db, Action<IServiceCollection>? configureServices = null)
    : WebApplicationFactory<Program>
{
    public const string Password = "Test-Password-123";

    public TestTimeProvider Time { get; } = new();

    /// <summary>Sign-in attempts per IP and minute. Tests sign in often from one address, so the default is high.</summary>
    public int LoginPermitLimit { get; init; } = 100_000;

    /// <summary>Optional web root (the built React app); by default the API project's wwwroot, absent in tests.</summary>
    public string? WebRoot { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (WebRoot is not null)
            builder.UseWebRoot(WebRoot);
        builder.UseSetting("ConnectionStrings:Attendance", db.ConnectionString);
        builder.UseSetting("TimeProviders:IpGeolocation:ApiKey", "test-ipgeolocation-key");
        builder.UseSetting("TimeProviders:TimeZoneDb:ApiKey", "test-timezonedb-key");
        builder.UseSetting("Session:SecurityStampValidationInterval", "00:00:00");
        builder.UseSetting("RateLimiting:Login:PermitLimit", LoginPermitLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IExternalTimeProvider>();
            services.AddSingleton<IExternalTimeProvider>(Time);
            configureServices?.Invoke(services);
        });
    }

    /// <summary>An HTTPS client (the auth cookie is Secure) that keeps cookies and never follows redirects.</summary>
    public ApiClient CreateApiClient() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = true,
        AllowAutoRedirect = false,
    }));

    /// <summary>Creates a tenant with one company admin and one employee.</summary>
    public async Task<TestTenant> CreateTenantAsync(string timeZoneId = "Europe/Zurich")
    {
        var tenantId = Guid.NewGuid();
        await using var scope = Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AttendanceDbContext>();
        context.Tenants.Add(new Tenant(tenantId, $"Tenant {tenantId:N}", timeZoneId));
        await context.SaveChangesAsync();

        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var admin = await CreateUserAsync(users, tenantId, AppRoles.CompanyAdmin);
        var employee = await CreateUserAsync(users, tenantId, AppRoles.Employee);
        return new TestTenant(tenantId, $"Tenant {tenantId:N}", admin, employee);
    }

    public async Task<TestUser> CreateUserAsync(Guid tenantId, string role)
    {
        await using var scope = Services.CreateAsyncScope();
        return await CreateUserAsync(scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>(), tenantId, role);
    }

    private static async Task<TestUser> CreateUserAsync(UserManager<AppUser> users, Guid tenantId, string role)
    {
        var id = Guid.NewGuid();
        var email = $"{role.ToLowerInvariant()}-{id:N}@example.test";
        var user = new AppUser { Id = id, TenantId = tenantId, UserName = email, Email = email, FullName = $"{role} {id:N}"[..20] };
        Ensure(await users.CreateAsync(user, Password));
        Ensure(await users.AddToRoleAsync(user, role));
        return new TestUser(id, email);
    }

    private static void Ensure(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(e => e.Code)));
    }
}

public sealed record TestUser(Guid Id, string Email);

public sealed record TestTenant(Guid Id, string Name, TestUser Admin, TestUser Employee);
