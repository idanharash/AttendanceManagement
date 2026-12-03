using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Attendance.Infrastructure.Persistence.Configurations;

internal sealed class ShiftConfiguration : IEntityTypeConfiguration<Shift>
{
    private const string Open = nameof(ShiftStatus.Open);
    private const string Closed = nameof(ShiftStatus.Closed);
    private const string Incomplete = nameof(ShiftStatus.Incomplete);

    public void Configure(EntityTypeBuilder<Shift> builder)
    {
        builder.ToTable("Shifts", t =>
        {
            t.HasCheckConstraint("CK_Shifts_Status",
                $"[Status] IN (N'{Open}', N'{Closed}', N'{Incomplete}')");

            // Also catches clock skew between the two time providers.
            t.HasCheckConstraint("CK_Shifts_ClockOutNotBeforeClockIn",
                "[ClockOutUtc] IS NULL OR [ClockOutUtc] >= [ClockInUtc]");

            // Closed shifts have every clock-out field; open and incomplete shifts have none (no invented clock-out).
            t.HasCheckConstraint("CK_Shifts_StatusMatchesClockOut",
                $"([Status] = N'{Closed}' AND [ClockOutUtc] IS NOT NULL AND [ClockOutSource] IS NOT NULL)"
                + $" OR ([Status] IN (N'{Open}', N'{Incomplete}') AND [ClockOutUtc] IS NULL AND [ClockOutSource] IS NULL)");
        });

        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();

        // TenantId is part of every UPDATE/DELETE WHERE clause. An attached or forged entity whose row belongs
        // to another tenant matches no row, so EF raises a concurrency exception instead of changing it.
        builder.Property(s => s.TenantId).IsConcurrencyToken();
        builder.Property<byte[]>(AttendanceDbContext.RowVersionProperty).IsRowVersion();

        // Binary collation: the database's default collation is case-insensitive, which would let 'open' pass
        // the status check constraint and the open-shift index filter.
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(16).UseCollation("Latin1_General_100_BIN2");
        builder.Property(s => s.ClockInSource).HasMaxLength(TimeReading.SourceMaxLength);
        builder.Property(s => s.ClockOutSource).HasMaxLength(TimeReading.SourceMaxLength);

        // A shift's employee must belong to the shift's tenant.
        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(s => new { s.TenantId, s.EmployeeId })
            .HasPrincipalKey(u => new { u.TenantId, u.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(s => new { s.TenantId, s.EmployeeId })
            .IsUnique()
            .HasFilter($"[Status] = N'{Open}'")
            .HasDatabaseName("UX_Shifts_OneOpenShiftPerEmployee");

        // Request IDs live in ShiftRequests. Their composite foreign key needs this key, so a request row always has
        // the tenant and the employee of its shift.
        builder.HasAlternateKey(s => new { s.TenantId, s.EmployeeId, s.Id }).HasName("AK_Shifts_TenantId_EmployeeId_Id");
        builder.HasMany<ShiftRequest>("_requests")
            .WithOne()
            .HasForeignKey(r => new { r.TenantId, r.EmployeeId, r.ShiftId })
            .HasPrincipalKey(s => new { s.TenantId, s.EmployeeId, s.Id })
            // EF never touches request rows when a shift is deleted (the application deletes none); the database refuses
            // to delete a shift that has requests (NO ACTION). Deletes of another tenant's shift still reach the tenant check.
            .OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasIndex(s => new { s.TenantId, s.EmployeeId, s.ClockInUtc }).HasDatabaseName("IX_Shifts_Employee_ClockIn");
        builder.HasIndex(s => new { s.TenantId, s.ClockInUtc }).HasDatabaseName("IX_Shifts_Tenant_ClockIn");
    }
}
