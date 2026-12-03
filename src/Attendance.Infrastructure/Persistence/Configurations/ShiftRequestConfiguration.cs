using Attendance.Domain.Shifts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Attendance.Infrastructure.Persistence.Configurations;

internal sealed class ShiftRequestConfiguration : IEntityTypeConfiguration<ShiftRequest>
{
    public const string PrimaryKeyName = "PK_ShiftRequests";
    public const string ShiftOperationIndexName = "UX_ShiftRequests_ShiftOperation";

    public void Configure(EntityTypeBuilder<ShiftRequest> builder)
    {
        builder.ToTable("ShiftRequests", t =>
            t.HasCheckConstraint("CK_ShiftRequests_Operation",
                $"[Operation] IN (N'{nameof(ShiftOperation.ClockIn)}', N'{nameof(ShiftOperation.ClockOut)}')"));

        // A request ID identifies one operation of one employee, whatever the operation: a clock-in ID can never
        // also be stored as a clock-out ID, even when two requests race.
        builder.HasKey(r => new { r.TenantId, r.EmployeeId, r.RequestId }).HasName(PrimaryKeyName);

        // Binary collation, as for Shift.Status: a case-insensitive comparison would let 'clockin' pass the check.
        builder.Property(r => r.Operation).HasConversion<string>().HasMaxLength(16).UseCollation("Latin1_General_100_BIN2");

        // One clock-in and at most one clock-out request per shift.
        builder.HasIndex(r => new { r.ShiftId, r.Operation }).IsUnique().HasDatabaseName(ShiftOperationIndexName);
    }
}
