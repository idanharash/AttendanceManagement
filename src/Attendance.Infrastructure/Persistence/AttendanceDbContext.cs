using Attendance.Application.Tenancy;
using Attendance.Domain.Shifts;
using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Infrastructure.Persistence;

public sealed class AttendanceDbContext(DbContextOptions<AttendanceDbContext> options, ICurrentTenant currentTenant)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>Shadow rowversion column used for optimistic concurrency on tenant-owned entities.</summary>
    public const string RowVersionProperty = "RowVersion";

    /// <summary>
    /// The tenant used by the query filters and the write interceptor. Null means "no tenant": filters match nothing
    /// and writes to tenant-owned entities are rejected. Read per query, so one model serves all tenants.
    /// </summary>
    public Guid? CurrentTenantId => currentTenant.TenantId;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<ShiftRequest> ShiftRequests => Set<ShiftRequest>();
    public DbSet<ShiftCorrection> ShiftCorrections => Set<ShiftCorrection>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AttendanceDbContext).Assembly);

        // Fail closed: when CurrentTenantId is null, "TenantId == null" is false for every row.
        builder.Entity<Shift>().HasQueryFilter(s => s.TenantId == CurrentTenantId);
        builder.Entity<ShiftRequest>().HasQueryFilter(r => r.TenantId == CurrentTenantId);
        builder.Entity<ShiftCorrection>().HasQueryFilter(c => c.TenantId == CurrentTenantId);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // All DateTime values are stored as UTC and read back with DateTimeKind.Utc.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>().HavePrecision(7);
    }
}
