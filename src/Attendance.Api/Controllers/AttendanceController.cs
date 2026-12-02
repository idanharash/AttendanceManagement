using System.ComponentModel.DataAnnotations;
using Attendance.Application.Attendance;
using Microsoft.AspNetCore.Mvc;

namespace Attendance.Api.Controllers;

/// <summary>
/// Clock in and clock out for the signed-in user (employees and company admins). Timestamps come only from the
/// external time provider. Every POST carries a client-generated request ID; sending the same request again returns
/// the stored shift without asking the time provider.
/// </summary>
[Route("api/attendance")]
public sealed class AttendanceController(AttendanceService attendance, AttendanceQueries queries) : ApiControllerBase
{
    /// <summary>The signed-in user's open shift, or 204 when there is none. Reads only the database.</summary>
    [HttpGet("current")]
    [ProducesResponseType<ShiftView>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<ShiftView>> Current(CancellationToken cancellationToken) =>
        await attendance.GetOpenShiftAsync(CurrentUserId, cancellationToken) is { } open ? open : NoContent();

    /// <summary>
    /// Opens a shift. With an open shift, 409 <c>confirmation_required</c> returns that shift; send its ID as
    /// <c>closeOpenShiftId</c> to mark it incomplete and open a new one.
    /// </summary>
    [HttpPost("clock-in")]
    [ProducesResponseType<ShiftView>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ShiftView>> ClockIn(ClockInRequest request, CancellationToken cancellationToken)
    {
        var result = await attendance.ClockInAsync(CurrentUserId, request.RequestId!.Value, request.CloseOpenShiftId, cancellationToken);
        return result.IsSuccess ? result.Value : Problem(result.Error!);
    }

    /// <summary>
    /// Closes the open shift named by <c>expectedShiftId</c> (the shift the client showed). If another shift is open,
    /// 409 <c>shift_changed</c> and nothing changes, so a late retry cannot close a newer shift.
    /// </summary>
    [HttpPost("clock-out")]
    [ProducesResponseType<ShiftView>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ShiftView>> ClockOut(ClockOutRequest request, CancellationToken cancellationToken)
    {
        var result = await attendance.ClockOutAsync(CurrentUserId, request.RequestId!.Value, request.ExpectedShiftId!.Value, cancellationToken);
        return result.IsSuccess ? result.Value : Problem(result.Error!);
    }

    /// <summary>The signed-in user's shifts that started on the local dates from..to (inclusive, tenant time zone).</summary>
    [HttpGet("shifts")]
    [ProducesResponseType<IReadOnlyList<ShiftView>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<IReadOnlyList<ShiftView>>> Shifts(
        [FromQuery, Required] DateOnly? from, [FromQuery, Required] DateOnly? to, CancellationToken cancellationToken)
    {
        var result = await queries.GetEmployeeShiftsAsync(CurrentUserId, from!.Value, to!.Value, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : Problem(result.Error!);
    }
}

public sealed record ClockInRequest([Required] Guid? RequestId, Guid? CloseOpenShiftId);

public sealed record ClockOutRequest([Required] Guid? RequestId, [Required] Guid? ExpectedShiftId);
