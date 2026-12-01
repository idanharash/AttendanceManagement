using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Attendance.Infrastructure.Persistence.Configurations;

internal sealed class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> builder)
    {
        builder.Property(u => u.FullName).HasMaxLength(AppUser.FullNameMaxLength);

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(u => u.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        // Target of the Shifts (TenantId, EmployeeId) foreign key.
        builder.HasAlternateKey(u => new { u.TenantId, u.Id });

        // Login email is unique across all tenants (login happens before the tenant is known).
        builder.HasIndex(u => u.NormalizedEmail).IsUnique();
    }
}
