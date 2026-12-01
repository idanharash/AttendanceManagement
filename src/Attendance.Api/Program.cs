using Attendance.Api.Tenancy;
using Attendance.Application.Tenancy;
using Attendance.Infrastructure;
using Attendance.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

// Composition root: every service is registered here or through the layers' Add* methods.
// Registrations and scopes are validated when the host is built, in every environment.
builder.Host.UseDefaultServiceProvider(o =>
{
    o.ValidateOnBuild = true;
    o.ValidateScopes = true;
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentTenant, HttpContextCurrentTenant>();
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddHealthChecks();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    // Development only. Other environments apply migrations with a script or bundle (see README).
    await DevelopmentDatabaseInitializer.InitializeAsync(app.Services);
}

// Liveness: the process is up. No dependency checks (readiness is added with monitoring).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });

await app.RunAsync();
