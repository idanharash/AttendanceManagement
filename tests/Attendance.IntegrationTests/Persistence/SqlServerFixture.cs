using Attendance.Application.Tenancy;
using Attendance.Domain.Shifts;
using Attendance.Domain.Tenants;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Persistence;
using Attendance.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(SqlServerFixture))]

namespace Attendance.IntegrationTests.Persistence;

/// <summary>
/// One real SQL Server container for the whole test run, migrated once. Tests stay independent by
/// creating their own tenants and employees with new IDs, so no cleanup between tests is needed.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();

    public string ConnectionString => _container.GetConnectionString();

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext(tenantId: null);
        await db.Database.MigrateAsync();
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>
    /// A context configured like production (same interceptor) for the given tenant, or for no tenant; on the shared
    /// test database, or on another <paramref name="database"/> in the same container (migration tests).
    /// </summary>
    public AttendanceDbContext CreateContext(Guid? tenantId, string? database = null)
    {
        var connectionString = database is null
            ? ConnectionString
            : new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = database }.ConnectionString;
        var options = new DbContextOptionsBuilder<AttendanceDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(new TenantSaveChangesInterceptor())
            .Options;

        return new AttendanceDbContext(options, new FixedTenant(tenantId));
    }

    /// <summary>Creates a tenant with one employee and returns their IDs.</summary>
    public async Task<(Guid TenantId, Guid EmployeeId)> CreateTenantWithEmployeeAsync()
    {
        var tenantId = Guid.NewGuid();
        var employeeId = await AddTenantAndEmployeesAsync(tenantId, 1);
        return (tenantId, employeeId[0]);
    }

    public async Task<Guid[]> AddTenantAndEmployeesAsync(Guid tenantId, int employeeCount)
    {
        await using var db = CreateContext(tenantId: null);
        db.Tenants.Add(new Tenant(tenantId, $"Tenant {tenantId:N}", "Europe/Zurich"));

        var ids = Enumerable.Range(0, employeeCount).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
        {
            var email = $"{id:N}@example.test";
            db.Users.Add(new AppUser
            {
                Id = id,
                TenantId = tenantId,
                FullName = "Test Employee",
                UserName = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email = email,
                NormalizedEmail = email.ToUpperInvariant(),
                SecurityStamp = Guid.NewGuid().ToString(),
            });
        }

        await db.SaveChangesAsync();
        return ids;
    }

    /// <summary>Saves an open shift for the employee, written as the employee's tenant.</summary>
    public async Task<Shift> AddOpenShiftAsync(Guid tenantId, Guid employeeId, DateTime? clockInUtc = null)
    {
        await using var db = CreateContext(tenantId);
        var shift = Shift.Open(tenantId, employeeId, Guid.NewGuid(), Reading(clockInUtc ?? DefaultClockIn));
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();
        return shift;
    }

    public static readonly DateTime DefaultClockIn = new(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc);

    public static TimeReading Reading(DateTime utc) => new(utc, "TestSource");

    private sealed class FixedTenant(Guid? tenantId) : ICurrentTenant
    {
        public Guid? TenantId => tenantId;
        public string? TimeZoneId => tenantId is null ? null : "Europe/Zurich";
    }
}
