namespace Attendance.Application.Employees;

/// <summary>The two roles of the system. Seeded by a migration, so they exist in every environment.</summary>
public static class AppRoles
{
    public const string Employee = "Employee";
    public const string CompanyAdmin = "CompanyAdmin";
}
