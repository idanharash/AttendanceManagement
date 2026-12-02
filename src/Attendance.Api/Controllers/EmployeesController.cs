using System.ComponentModel.DataAnnotations;
using Attendance.Application.Employees;
using Attendance.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Attendance.Api.Controllers;

/// <summary>A company admin manages the employees of their own company. Other companies' employees return 404.</summary>
[Route("api/employees")]
[Authorize(Roles = AppRoles.CompanyAdmin)]
public sealed class EmployeesController(EmployeeService employees) : ApiControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<EmployeeSummary>>(StatusCodes.Status200OK)]
    public async Task<IReadOnlyList<EmployeeSummary>> List(CancellationToken cancellationToken) =>
        await employees.ListAsync(cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<EmployeeSummary>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EmployeeSummary>> Get(Guid id, CancellationToken cancellationToken)
    {
        var result = await employees.GetAsync(id, cancellationToken);
        return result.IsSuccess ? result.Value : Problem(result.Error!);
    }

    [HttpPost]
    [ProducesResponseType<EmployeeSummary>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EmployeeSummary>> Create(CreateEmployeeRequest request, CancellationToken cancellationToken)
    {
        var result = await employees.CreateAsync(request.Email, request.FullName, request.Password, cancellationToken);
        return result.IsSuccess
            ? CreatedAtAction(nameof(Get), new { id = result.Value.Id }, result.Value)
            : Problem(result.Error!);
    }

    [HttpPost("{id:guid}/deactivate")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deactivate(Guid id, CancellationToken cancellationToken)
    {
        var result = await employees.DeactivateAsync(id, CurrentUserId, cancellationToken);
        return result.IsSuccess ? NoContent() : Problem(result.Error!);
    }
}

public sealed record CreateEmployeeRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(AppUser.FullNameMaxLength)] string FullName,
    [Required, MaxLength(256)] string Password);
