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

// The built React app (src/Attendance.Web, `npm run build` writes it to wwwroot) is served on the same origin as
// the API, so the SameSite=Strict session cookie works. Static files are public and served before authentication.
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

// Liveness: the process is up. No dependency checks (readiness is added with monitoring).
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapControllers();

// Unknown /api paths stay API responses (404, or 401 without a session); every other path without a file
// extension returns the React app, which shows the login screen when there is no session.
app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallbackToFile("index.html").AllowAnonymous();

await app.RunAsync();
