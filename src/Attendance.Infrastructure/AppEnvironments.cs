namespace Attendance.Infrastructure;

public static class AppEnvironments
{
    /// <summary>
    /// The reviewer demo (docker-compose.demo.yml): the demo accounts are seeded on startup and the simulated time
    /// provider may be enabled. Never Production or Development.
    /// </summary>
    public const string Demo = "Demo";
}
