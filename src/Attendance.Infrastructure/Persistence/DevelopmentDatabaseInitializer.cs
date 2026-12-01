using Attendance.Domain.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Development only: applies migrations and seeds demo tenants. Safe to run on every start.
/// Other environments apply migrations with a migration script or bundle, never at startup.
/// </summary>
public static class DevelopmentDatabaseInitializer
{
    public static readonly Guid ZurichTenantId = new("0b6f6c1e-4a51-4c8e-9a51-6f0c2f9a0001");
    public static readonly Guid NewYorkTenantId = new("0b6f6c1e-4a51-4c8e-9a51-6f0c2f9a0002");

    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AttendanceDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevelopmentDatabaseInitializer));

        await db.Database.MigrateAsync(cancellationToken);

        Tenant[] demoTenants =
        [
            new(ZurichTenantId, "Zurich Demo AG", "Europe/Zurich"),
            new(NewYorkTenantId, "New York Demo Inc", "America/New_York"),
        ];

        var existingIds = await db.Tenants.Select(t => t.Id).ToListAsync(cancellationToken);
        var missing = demoTenants.Where(t => !existingIds.Contains(t.Id)).ToList();
        if (missing.Count == 0)
            return;

        db.Tenants.AddRange(missing);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded {Count} demo tenant(s)", missing.Count);
    }
}
