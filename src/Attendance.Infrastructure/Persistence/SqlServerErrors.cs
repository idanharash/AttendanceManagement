using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Attendance.Infrastructure.Persistence;

/// <summary>Recognizes SQL Server constraint violations so repositories can turn them into application errors.</summary>
internal static class SqlServerErrors
{
    private const int DuplicateKeyInUniqueIndex = 2601;
    private const int UniqueConstraintViolation = 2627;
    private const int ConstraintViolation = 547;

    /// <summary>True when the save failed on the named unique index or unique constraint.</summary>
    public static bool IsUniqueViolation(DbUpdateException exception, string indexName) =>
        exception.InnerException is SqlException { Number: DuplicateKeyInUniqueIndex or UniqueConstraintViolation } sql
        && sql.Message.Contains($"'{indexName}'", StringComparison.Ordinal);

    /// <summary>True when the save failed on the named check constraint.</summary>
    public static bool IsCheckViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is SqlException { Number: ConstraintViolation } sql
        && sql.Message.Contains($"\"{constraintName}\"", StringComparison.Ordinal);
}
