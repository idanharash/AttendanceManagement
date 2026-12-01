using Attendance.Application.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Attendance.Infrastructure.Persistence;

/// <summary>
/// Used only by the dotnet-ef tool to create migrations. It never connects to a database,
/// so it needs no real connection string and does not start the API.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AttendanceDbContext>
{
    public AttendanceDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AttendanceDbContext>()
            .UseSqlServer("Server=design-time-only;Database=Attendance;")
            .Options;

        return new AttendanceDbContext(options, new NoTenant());
    }

    private sealed class NoTenant : ICurrentTenant
    {
        public Guid? TenantId => null;
        public string? TimeZoneId => null;
    }
}
