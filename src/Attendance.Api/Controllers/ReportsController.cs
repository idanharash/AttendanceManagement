using System.ComponentModel.DataAnnotations;
using Attendance.Application.Attendance;
using Attendance.Application.Employees;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Attendance.Api.Controllers;

[Route("api/reports")]
[Authorize(Roles = AppRoles.CompanyAdmin)]
public sealed class ReportsController(AttendanceQueries queries) : ApiControllerBase
{
    /// <summary>
    /// The company's shifts that started on the local dates from..to (inclusive, company time zone), optionally for
    /// one employee, with worked time per employee. Only closed shifts count towards worked time.
    /// </summary>
    [HttpGet("attendance")]
    [ProducesResponseType<AttendanceReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AttendanceReport>> Attendance(
        [FromQuery, Required] DateOnly? from, [FromQuery, Required] DateOnly? to, [FromQuery] Guid? employeeId,
        CancellationToken cancellationToken)
    {
        var result = await queries.GetReportAsync(from!.Value, to!.Value, employeeId, cancellationToken);
        return result.IsSuccess ? result.Value : Problem(result.Error!);
    }
}
