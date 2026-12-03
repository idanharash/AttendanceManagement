using Attendance.Application.Employees;
using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Development only: applies migrations and seeds demo tenants and users. Safe to run on every start.
/// Other environments apply migrations with a migration script or bundle, never at startup.
/// </summary>
public static class DevelopmentDatabaseInitializer
{
    public const string DemoPasswordSetting = "DevelopmentSeed:DemoPassword";

    public static readonly Guid ZurichTenantId = new("0b6f6c1e-4a51-4c8e-9a51-6f0c2f9a0001");
    public static readonly Guid NewYorkTenantId = new("0b6f6c1e-4a51-4c8e-9a51-6f0c2f9a0002");

    private static readonly Tenant[] DemoTenants =
    [
        new(ZurichTenantId, "Zurich Demo AG", "Europe/Zurich"),
        new(NewYorkTenantId, "New York Demo Inc", "America/New_York"),
    ];

    private static readonly (Guid TenantId, string Email, string FullName, string Role)[] DemoUsers =
    [
        (ZurichTenantId, "admin@zurich.example.com", "Zurich Admin", AppRoles.CompanyAdmin),
        (ZurichTenantId, "employee@zurich.example.com", "Zurich Employee", AppRoles.Employee),
        (NewYorkTenantId, "admin@newyork.example.com", "New York Admin", AppRoles.CompanyAdmin),
        (NewYorkTenantId, "employee@newyork.example.com", "New York Employee", AppRoles.Employee),
    ];

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var db = provider.GetRequiredService<AttendanceDbContext>();
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevelopmentDatabaseInitializer));

        var demoPassword = DemoPassword(provider);

        await db.Database.MigrateAsync(cancellationToken);
        await SeedTenantsAsync(db, logger, cancellationToken);
        await SeedUsersAsync(provider.GetRequiredService<UserManager<AppUser>>(), demoPassword, logger);
    }

    /// <summary>
    /// The Demo environment (docker-compose.demo.yml): the demo companies and accounts only. Migrations are applied
    /// before the API starts, by the migration bundle, as in production.
    /// </summary>
    public static async Task SeedDemoDataAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevelopmentDatabaseInitializer));
        var demoPassword = DemoPassword(provider);

        await SeedTenantsAsync(provider.GetRequiredService<AttendanceDbContext>(), logger, cancellationToken);
        await SeedUsersAsync(provider.GetRequiredService<UserManager<AppUser>>(), demoPassword, logger);
    }

    private static string DemoPassword(IServiceProvider provider) =>
        provider.GetRequiredService<IConfiguration>()[DemoPasswordSetting] is { } password && !string.IsNullOrWhiteSpace(password)
            ? password
            : throw new InvalidOperationException($"{DemoPasswordSetting} is required to seed the demo accounts.");

    private static async Task SeedTenantsAsync(AttendanceDbContext db, ILogger logger, CancellationToken cancellationToken)
    {
        var existingIds = await db.Tenants.Select(t => t.Id).ToListAsync(cancellationToken);
        var missing = DemoTenants.Where(t => !existingIds.Contains(t.Id)).ToList();
        if (missing.Count == 0)
            return;

        db.Tenants.AddRange(missing);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded {Count} demo tenant(s)", missing.Count);
    }

    private static async Task SeedUsersAsync(UserManager<AppUser> userManager, string password, ILogger logger)
    {
        foreach (var (tenantId, email, fullName, role) in DemoUsers)
        {
            if (await userManager.FindByEmailAsync(email) is not null)
                continue;

            var user = new AppUser { Id = Guid.CreateVersion7(), TenantId = tenantId, UserName = email, Email = email, FullName = fullName };
            Ensure(await userManager.CreateAsync(user, password), email);
            Ensure(await userManager.AddToRoleAsync(user, role), email);
            logger.LogInformation("Seeded demo user {Email} ({Role})", email, role);
        }
    }

    private static void Ensure(IdentityResult result, string email)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                $"Seeding demo user {email} failed: {string.Join(", ", result.Errors.Select(e => e.Code))}.");
    }
}
