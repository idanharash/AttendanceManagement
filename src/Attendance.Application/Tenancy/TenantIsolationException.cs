namespace Attendance.Application.Tenancy;

/// <summary>
/// A write would cross a tenant boundary or was attempted without a tenant.
/// Always a bug or an attack, never a normal business outcome.
/// </summary>
public sealed class TenantIsolationException(string message) : Exception(message);
