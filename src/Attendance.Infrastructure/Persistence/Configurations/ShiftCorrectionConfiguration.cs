using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Attendance.Infrastructure.Persistence.Configurations;

internal sealed class ShiftCorrectionConfiguration : IEntityTypeConfiguration<ShiftCorrection>
{
    public void Configure(EntityTypeBuilder<ShiftCorrection> builder)
    {
        builder.ToTable("ShiftCorrections", t =>
        {
            // Only closed and incomplete shifts can be corrected.
            t.HasCheckConstraint("CK_ShiftCorrections_PreviousStatus",
                $"[PreviousStatus] IN (N'{nameof(ShiftStatus.Closed)}', N'{nameof(ShiftStatus.Incomplete)}')");
            t.HasCheckConstraint("CK_ShiftCorrections_ClockOutNotBeforeClockIn", "[ClockOutUtc] >= [ClockInUtc]");
        });

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();

        builder.Property(c => c.Reason).HasMaxLength(ShiftCorrection.ReasonMaxLength);
        // Binary collation, as for Shift.Status.
        builder.Property(c => c.PreviousStatus).HasConversion<string>().HasMaxLength(16).UseCollation("Latin1_General_100_BIN2");
        builder.Property(c => c.PreviousClockInSource).HasMaxLength(TimeReading.SourceMaxLength);
        builder.Property(c => c.PreviousClockOutSource).HasMaxLength(TimeReading.SourceMaxLength);

        // The corrected shift, with the same tenant and employee (the shift's alternate key). No delete path.
        builder.HasOne<Shift>()
            .WithMany("_corrections")
            .HasForeignKey(c => new { c.TenantId, c.EmployeeId, c.ShiftId })
            .HasPrincipalKey(s => new { s.TenantId, s.EmployeeId, s.Id })
            .OnDelete(DeleteBehavior.ClientNoAction);

        // The administrator belongs to the same tenant.
        builder.HasOne<AppUser>()
            .WithMany()
            .HasForeignKey(c => new { c.TenantId, c.CorrectedByUserId })
            .HasPrincipalKey(u => new { u.TenantId, u.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
