namespace Attendance.Domain;

/// <summary>A domain rule was broken. The message describes the rule, never user data.</summary>
public sealed class DomainException(string message) : Exception(message);
