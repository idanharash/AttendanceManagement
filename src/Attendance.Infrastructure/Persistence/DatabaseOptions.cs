using System.ComponentModel.DataAnnotations;

namespace Attendance.Infrastructure.Persistence;

public sealed class DatabaseOptions
{
    public const string ConnectionStringName = "Attendance";

    // The message names the setting only; the value is a secret and is never printed.
    [Required(AllowEmptyStrings = false, ErrorMessage = "ConnectionStrings:" + ConnectionStringName + " is required.")]
    public string ConnectionString { get; set; } = string.Empty;
}
