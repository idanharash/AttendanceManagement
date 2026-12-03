using Attendance.Application.Attendance;
using Attendance.Application.Employees;
using Microsoft.Extensions.DependencyInjection;

namespace Attendance.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<EmployeeService>();
        services.AddScoped<AttendanceService>();
        services.AddSingleton<AttendanceMetrics>();
        services.AddScoped<AttendanceQueries>();
        services.AddScoped<ShiftCorrectionService>();
        return services;
    }
}
