using Attendance.Application.Attendance;
using Attendance.Application.Employees;
using Attendance.Application.Time;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Persistence;
using Attendance.Infrastructure.Time;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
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
        services.AddScoped<IShiftRepository, ShiftRepository>();

        AddTimeProviders(services, configuration);

        return services;
    }

    private static void AddTimeProviders(IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TimeProvidersOptions>()
            .Bind(configuration.GetSection(TimeProvidersOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<TimeProvidersOptions>>(sp =>
        {
            var environment = sp.GetRequiredService<IHostEnvironment>();
            return new TimeProvidersOptionsValidator(
                allowLoopbackHttp: !environment.IsProduction(), isDemoEnvironment: environment.IsEnvironment(AppEnvironments.Demo));
        });

        services.AddMetrics();
        services.TryAddSingleton(TimeProvider.System); // health-check bookkeeping only, never attendance timestamps
        services.AddSingleton<TimeProviderMetrics>();
        services.AddSingleton<TimeProviderStatus>();
        AddProviderAdapter<IpGeolocationAdapter>(services, o => o.IpGeolocation);
        AddProviderAdapter<TimeZoneDbAdapter>(services, o => o.TimeZoneDb);
        // Demo mode: simulated time instead of the providers. Outside the Demo environment the options validation
        // above stops the application at startup, so this registration is never used there.
        if (configuration.GetSection(TimeProvidersOptions.Section).Get<TimeProvidersOptions>()?.IsDemo == true)
            services.AddSingleton<IExternalTimeProvider, DemoClockTimeProvider>();
        else
            services.AddScoped<IExternalTimeProvider, FallbackTimeProvider>();
    }

    private static void AddProviderAdapter<TAdapter>(IServiceCollection services, Func<TimeProvidersOptions, TimeProviderApiOptions> api)
        where TAdapter : class, ITimeProviderAdapter
    {
        services.AddHttpClient<TAdapter>((sp, client) =>
            {
                client.BaseAddress = api(sp.GetRequiredService<IOptions<TimeProvidersOptions>>().Value).BaseUrl;
                client.Timeout = Timeout.InfiniteTimeSpan; // FallbackTimeProvider's per-attempt timeout is the only one
                client.MaxResponseContentBufferSize = 64 * 1024; // a time response is well under 2 KB
            })
            // The request URL carries the API key in its query string: no automatic request/response logging.
            .RemoveAllLoggers();
        services.AddTransient<ITimeProviderAdapter>(sp => sp.GetRequiredService<TAdapter>());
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
