using Attendance.Api.Auth;
using Attendance.Api.Configuration;
using Attendance.Api.Tenancy;
using Attendance.Application;
using Attendance.Application.Tenancy;
using Attendance.Infrastructure;
using Attendance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddProviderSettingsFiles(builder.Environment);

// Composition root: every service is registered here or through the layers' Add* methods.
// Registrations and scopes are validated when the host is built, in every environment.
builder.Host.UseDefaultServiceProvider(o =>
{
    o.ValidateOnBuild = true;
    o.ValidateScopes = true;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentTenant, HttpContextCurrentTenant>();
builder.Services.AddApplication();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddCookieAuthentication(builder.Configuration);

builder.Services.AddControllers(o =>
{
    // CSRF: every POST/PUT/PATCH/DELETE must carry the antiforgery token in the X-XSRF-TOKEN header.
    o.Filters.Add<ValidateCsrfTokenFilter>();
});
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Development only. Other environments apply migrations with a script or bundle (see README).
    await DevelopmentDatabaseInitializer.InitializeAsync(app.Services);
}

// Unhandled exceptions become a 500 problem response; details are not exposed outside Development.
app.UseExceptionHandler();
app.UseStatusCodePages();

app.UseAuthentication();
app.UseAuthorization();

// Liveness: the process is up. No dependency checks (readiness is added with monitoring).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapControllers();

await app.RunAsync();
