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
                $"([Status] = N'{Closed}' AND [ClockOutUtc] IS NOT NULL AND [ClockOutSource] IS NOT NULL AND [ClockOutRequestId] IS NOT NULL)"
                + $" OR ([Status] IN (N'{Open}', N'{Incomplete}') AND [ClockOutUtc] IS NULL AND [ClockOutSource] IS NULL AND [ClockOutRequestId] IS NULL)");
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

        // Idempotency keys are unique per tenant, employee and operation.
        builder.HasIndex(s => new { s.TenantId, s.EmployeeId, s.ClockInRequestId })
            .IsUnique()
            .HasDatabaseName("UX_Shifts_ClockInRequestId");

        builder.HasIndex(s => new { s.TenantId, s.EmployeeId, s.ClockOutRequestId })
            .IsUnique()
            .HasFilter("[ClockOutRequestId] IS NOT NULL")
            .HasDatabaseName("UX_Shifts_ClockOutRequestId");

        builder.HasIndex(s => new { s.TenantId, s.EmployeeId, s.ClockInUtc }).HasDatabaseName("IX_Shifts_Employee_ClockIn");
        builder.HasIndex(s => new { s.TenantId, s.ClockInUtc }).HasDatabaseName("IX_Shifts_Tenant_ClockIn");
    }
}
