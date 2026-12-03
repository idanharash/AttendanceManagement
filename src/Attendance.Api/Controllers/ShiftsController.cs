using System.ComponentModel.DataAnnotations;
using Attendance.Application.Attendance;
using Attendance.Application.Employees;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Attendance.Api.Controllers;

/// <summary>Administrator corrections of the company's shifts, with their audit history.</summary>
[Route("api/shifts")]
[Authorize(Roles = AppRoles.CompanyAdmin)]
public sealed class ShiftsController(ShiftCorrectionService corrections) : ApiControllerBase
{
    /// <summary>
    /// Sets both times of a closed or incomplete shift (local wall times in the company's time zone, no offset); the
    /// shift becomes closed. <c>expectedRowVersion</c> is the shift's <c>rowVersion</c> from the report: if the shift
    /// changed since then, 409 <c>shift_changed</c> and nothing changes.
    /// </summary>
    [HttpPost("{id:guid}/correction")]
    [ProducesResponseType<CorrectedShift>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<CorrectedShift>> Correct(Guid id, ShiftCorrectionRequest request, CancellationToken cancellationToken)
    {
        var result = await corrections.CorrectAsync(CurrentUserId, id, request.ClockInLocal!.Value, request.ClockOutLocal!.Value,
            request.Reason, request.ExpectedRowVersion!, cancellationToken);
        return result.IsSuccess ? result.Value : Problem(result.Error!);
    }

    /// <summary>The corrections of a shift, newest first.</summary>
    [HttpGet("{id:guid}/corrections")]
    [ProducesResponseType<IReadOnlyList<ShiftCorrectionView>>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<ShiftCorrectionView>>> Corrections(Guid id, CancellationToken cancellationToken)
    {
        var result = await corrections.GetCorrectionsAsync(id, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : Problem(result.Error!);
    }
}

public sealed record ShiftCorrectionRequest(
    [Required] DateTime? ClockInLocal,
    [Required] DateTime? ClockOutLocal,
    [Required] string? Reason,
    [Required] byte[]? ExpectedRowVersion);
