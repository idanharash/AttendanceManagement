using Attendance.Application.Tenancy;
using Attendance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Enforces tenant ownership on every write of an <see cref="ITenantOwned"/> entity, whether it was loaded,
/// added, attached or updated from a detached instance:
/// <list type="bullet">
/// <item>no write without a current tenant;</item>
/// <item>added entities must already carry the current tenant (callers pass it explicitly; it is never filled in here);</item>
/// <item>modified and deleted entities must originally belong to the current tenant, and TenantId can never change.</item>
/// </list>
/// A forged entity that claims the current tenant but points at another tenant's row passes these checks;
/// TenantId is a concurrency token, so the UPDATE/DELETE matches no row and EF raises a concurrency exception.
/// </summary>
public sealed class TenantSaveChangesInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        EnforceTenantOwnership(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        EnforceTenantOwnership(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private static void EnforceTenantOwnership(DbContext? context)
    {
        if (context is not AttendanceDbContext db)
            throw new InvalidOperationException($"{nameof(TenantSaveChangesInterceptor)} only supports {nameof(AttendanceDbContext)}.");

        db.ChangeTracker.DetectChanges();

        foreach (var entry in db.ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            var entityName = entry.Metadata.ClrType.Name;
            var currentTenantId = db.CurrentTenantId
                ?? throw new TenantIsolationException($"Cannot write {entityName} without a current tenant.");

            var tenantIdProperty = entry.Property(e => e.TenantId);

            if (entry.State == EntityState.Added)
            {
                if (tenantIdProperty.CurrentValue != currentTenantId)
                    throw new TenantIsolationException($"Cannot add {entityName} for a different tenant.");
                continue;
            }

            if (tenantIdProperty.OriginalValue != currentTenantId)
                throw new TenantIsolationException($"Cannot {Verb(entry.State)} {entityName} of a different tenant.");

            if (tenantIdProperty.CurrentValue != tenantIdProperty.OriginalValue)
                throw new TenantIsolationException($"Cannot change the tenant of {entityName}.");
        }
    }

    private static string Verb(EntityState state) => state == EntityState.Deleted ? "delete" : "modify";
}
