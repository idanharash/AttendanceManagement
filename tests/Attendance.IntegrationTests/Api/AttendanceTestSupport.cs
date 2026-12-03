using System.Net.Http.Json;
using System.Text.Json;
using Attendance.Application.Attendance;
using Attendance.Domain.Shifts;
using Attendance.Infrastructure.Persistence;
using Attendance.IntegrationTests.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Attendance.IntegrationTests.Api;

internal static class AttendanceTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<HttpResponseMessage> ClockInAsync(this ApiClient client, Guid requestId, Guid? closeOpenShiftId = null) =>
        client.PostAsync("/api/attendance/clock-in", new { requestId, closeOpenShiftId });

    /// <summary>
    /// Clock-out of <paramref name="expectedShiftId"/>; by default the shift that is open now, as the UI sends it
    /// (a random ID when none is open, so the request is still well-formed).
    /// </summary>
    public static async Task<HttpResponseMessage> ClockOutAsync(this ApiClient client, Guid requestId, Guid? expectedShiftId = null)
    {
        expectedShiftId ??= await client.OpenShiftIdAsync() ?? Guid.NewGuid();
        return await client.PostAsync("/api/attendance/clock-out", new { requestId, expectedShiftId });
    }

    public static async Task<Guid?> OpenShiftIdAsync(this ApiClient client)
    {
        using var response = await client.GetAsync("/api/attendance/current");
        return response.StatusCode == System.Net.HttpStatusCode.OK ? (await response.ReadShiftAsync()).Id : null;
    }

    public static async Task<ShiftView> ReadShiftAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<ShiftView>(Ct))!;

    public static async Task<JsonElement> ReadProblemAsync(this HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response) =>
        (await response.ReadProblemAsync()).TryGetProperty("code", out var code) ? code.GetString() : null;

    /// <summary>All shifts of the employee, read directly from the database as the employee's tenant.</summary>
    public static async Task<List<Shift>> ShiftsInDatabaseAsync(this SqlServerFixture db, Guid tenantId, Guid employeeId)
    {
        await using var context = db.CreateContext(tenantId);
        return await context.Shifts.AsNoTracking().Where(s => s.EmployeeId == employeeId).OrderBy(s => s.ClockInUtc).ToListAsync(Ct);
    }

    /// <summary>The employee's stored request IDs (ShiftRequests), read as the employee's tenant.</summary>
    public static async Task<List<ShiftRequest>> RequestsInDatabaseAsync(this SqlServerFixture db, Guid tenantId, Guid employeeId)
    {
        await using var context = db.CreateContext(tenantId);
        return await context.ShiftRequests.AsNoTracking().Where(r => r.EmployeeId == employeeId).ToListAsync(Ct);
    }

    public static async Task<byte[]> RowVersionAsync(this SqlServerFixture db, Guid tenantId, Guid shiftId)
    {
        await using var context = db.CreateContext(tenantId);
        return await context.Shifts.Where(s => s.Id == shiftId)
            .Select(s => EF.Property<byte[]>(s, AttendanceDbContext.RowVersionProperty))
            .SingleAsync(Ct);
    }

    public static DateTime Utc(int year, int month, int day, int hour, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);
}
