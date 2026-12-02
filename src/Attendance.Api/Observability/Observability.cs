using System.Security.Claims;
using System.Text.Json;
using Attendance.Application.Attendance;
using Attendance.Infrastructure.Identity;
using Attendance.Infrastructure.Time;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpLogging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Attendance.Api.Observability;

internal static class ObservabilityExtensions
{
    public const string ServiceName = "attendance-api";

    /// <summary>
    /// Logs: TraceId/SpanId on every entry; one line per request with method, path, status and duration only
    /// (no query string, headers, cookies or bodies). The console format (JSON outside Development) is configuration.
    /// Metrics: exported over OTLP only when OTEL_EXPORTER_OTLP_ENDPOINT is set.
    /// </summary>
    public static WebApplicationBuilder AddObservability(this WebApplicationBuilder builder)
    {
        builder.Logging.Configure(o => o.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);
        builder.Services.AddHttpLogging(o =>
        {
            o.LoggingFields = HttpLoggingFields.RequestMethod | HttpLoggingFields.RequestPath
                | HttpLoggingFields.ResponseStatusCode | HttpLoggingFields.Duration;
            o.CombineLogs = true;
        });

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.Services.AddOpenTelemetry()
                .ConfigureResource(r => r.AddService(ServiceName))
                .WithMetrics(m => m
                    .AddMeter("Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel", "Microsoft.AspNetCore.RateLimiting",
                        "System.Net.Http", "System.Runtime", AttendanceMetrics.MeterName, TimeProviderMetrics.MeterName))
                .UseOtlpExporter();
        }

        return builder;
    }

    /// <summary>Adds TenantId and UserId to the log scope of authenticated requests (IDs only, never names or emails).</summary>
    public static IApplicationBuilder UseRequestLogScope(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Attendance.Api.Request");
        using (logger.BeginScope("TenantId:{TenantId} UserId:{UserId}",
            user.FindFirstValue(TenantClaimTypes.TenantId), user.FindFirstValue(ClaimTypes.NameIdentifier)))
        {
            await next(context);
        }
    });

    /// <summary>Health endpoints: status per check, description and data; never exception details.</summary>
    public static HealthCheckOptions HealthOptions(Func<HealthCheckRegistration, bool> predicate) => new()
    {
        Predicate = predicate,
        ResponseWriter = WriteHealthResponse,
    };

    private static Task WriteHealthResponse(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        context.Response.Headers.CacheControl = "no-store";
        var body = new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(e => e.Key, e => new
            {
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                data = e.Value.Data.Count == 0 ? null : e.Value.Data,
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonSerializerOptions.Web));
    }
}
