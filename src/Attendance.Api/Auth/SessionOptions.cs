using System.ComponentModel.DataAnnotations;

namespace Attendance.Api.Auth;

/// <summary>Login session policy ("Session" section in appsettings.json).</summary>
public sealed class SessionOptions
{
    public const string Section = "Session";

    /// <summary>Sliding lifetime of the authentication cookie.</summary>
    [Range(typeof(TimeSpan), "00:05:00", "7.00:00:00", ErrorMessage = "Session:Lifetime must be between 5 minutes and 7 days.")]
    public TimeSpan Lifetime { get; set; }

    /// <summary>
    /// How often a session is checked against the database (security stamp, active account, tenant claims).
    /// A deactivated user's session ends within this interval. Zero checks on every request.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00", "01:00:00", ErrorMessage = "Session:SecurityStampValidationInterval must be between 0 and 1 hour.")]
    public TimeSpan SecurityStampValidationInterval { get; set; }
}
