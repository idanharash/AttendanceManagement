using Attendance.Infrastructure.Persistence;
using Attendance.Infrastructure.Time;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Attendance.Infrastructure.Health;

public static class HealthCheckRegistration
{
    public const string ReadyTag = "ready";

    /// <summary>
    /// Readiness: the database (Unhealthy → 503) and the time providers (at worst Degraded → 200: a provider outage
    /// only affects clock-in and clock-out; sign-in, shifts, reports and employee management keep working).
    /// </summary>
    public static IHealthChecksBuilder AddInfrastructureChecks(this IHealthChecksBuilder builder) => builder
        .AddCheck<DatabaseHealthCheck>("database", HealthStatus.Unhealthy, [ReadyTag], timeout: TimeSpan.FromSeconds(5))
        .AddCheck<TimeProviderHealthCheck>("time-providers", HealthStatus.Degraded, [ReadyTag]);
}

/// <summary>Can the API open a connection to its database? Runs no tenant query.</summary>
internal sealed class DatabaseHealthCheck(AttendanceDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy("The database is reachable.")
            : HealthCheckResult.Unhealthy("The database is not reachable.");
}

/// <summary>
/// Reports each enabled provider from its latest real call (<see cref="TimeProviderStatus"/>); it never calls a
/// provider. A provider is "unknown" when it has not been called since startup or its latest call is older than
/// <see cref="StaleAfter"/>. Degraded when the latest recent call of any provider failed, otherwise Healthy.
/// </summary>
internal sealed class TimeProviderHealthCheck(TimeProviderStatus status, IOptions<TimeProvidersOptions> options, TimeProvider clock) : IHealthCheck
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var data = new Dictionary<string, object>();
        var failed = new List<string>();

        foreach (var provider in options.Value.EnabledProviders)
        {
            var latest = status.Latest(provider);
            if (latest is null || now - latest.At > StaleAfter)
            {
                data[provider] = "unknown";
            }
            else if (latest.Succeeded)
            {
                data[provider] = "healthy";
            }
            else
            {
                data[provider] = $"failed ({latest.Outcome})";
                failed.Add(provider);
            }
        }

        var result = failed.Count == 0
            ? HealthCheckResult.Healthy("No recent time provider failure.", data)
            : HealthCheckResult.Degraded($"Latest call failed: {string.Join(", ", failed)}. Clock-in and clock-out may be slower or unavailable.", data: data);
        return Task.FromResult(result);
    }
}
