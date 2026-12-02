using Attendance.Application.Employees;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Attendance.Infrastructure.Persistence.Configurations;

/// <summary>The roles are reference data: seeded by migration, so every environment has them.</summary>
internal sealed class RoleConfiguration : IEntityTypeConfiguration<IdentityRole<Guid>>
{
    public static readonly Guid EmployeeRoleId = new("6a1d4f0e-2b7c-4c3e-8f51-000000000001");
    public static readonly Guid CompanyAdminRoleId = new("6a1d4f0e-2b7c-4c3e-8f51-000000000002");

    public void Configure(EntityTypeBuilder<IdentityRole<Guid>> builder)
    {
        builder.HasData(
            Role(EmployeeRoleId, AppRoles.Employee),
            Role(CompanyAdminRoleId, AppRoles.CompanyAdmin));
    }

    // Fixed concurrency stamps keep the seed data stable, so later migrations do not re-update these rows.
    private static IdentityRole<Guid> Role(Guid id, string name) => new()
    {
        Id = id,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = id.ToString(),
    };
}
