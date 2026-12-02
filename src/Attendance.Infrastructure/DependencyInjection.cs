using Attendance.Application.Employees;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure;

public static class DependencyInjection
{
    public const string IdentitySection = "Identity";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DatabaseOptions>()
            .Configure(o => o.ConnectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? string.Empty)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Every registered EF interceptor is applied (tests add their own to simulate database failures).
        services.AddSingleton<IInterceptor, TenantSaveChangesInterceptor>();
        services.AddDbContext<AttendanceDbContext>((sp, options) => options
            .UseSqlServer(sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)
            .AddInterceptors(sp.GetServices<IInterceptor>()));

        AddIdentity(services, configuration);

        services.AddScoped<IEmployeeRepository, EmployeeRepository>();
        services.AddScoped<IUserAccountService, UserAccountService>();

        return services;
    }

    private static void AddIdentity(IServiceCollection services, IConfiguration configuration)
    {
        services.AddIdentityCore<AppUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AttendanceDbContext>()
            .AddSignInManager<AppSignInManager>()
            .AddClaimsPrincipalFactory<TenantClaimsPrincipalFactory>();

        // Password and lockout policies are configurable (appsettings.json, "Identity" section).
        services.Configure<IdentityOptions>(configuration.GetSection(IdentitySection));

        // Data-integrity guarantees are not configurable: login email is unique across all tenants.
        services.PostConfigure<IdentityOptions>(o =>
        {
            o.User.RequireUniqueEmail = true;
            o.Lockout.AllowedForNewUsers = true;
            o.SignIn.RequireConfirmedAccount = false; // accounts are created by company admins, not self-registered
        });
    }
}
