using System.Security.Claims;
using Attendance.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace Attendance.Api.Controllers;

[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    /// <summary>The signed-in user's ID. Only valid on endpoints that require authentication.</summary>
    protected Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("The signed-in user has no ID claim."));

    /// <summary>Maps an application error to an RFC 9457 problem response.</summary>
    protected ActionResult Problem(Error error)
    {
        if (error.Type == ErrorType.Validation)
        {
            foreach (var (field, messages) in error.Details)
                foreach (var message in messages)
                    ModelState.AddModelError(field, message);
            return ValidationProblem(title: error.Message);
        }

        var status = error.Type switch
        {
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Unavailable => StatusCodes.Status503ServiceUnavailable,
            ErrorType.Unprocessable => StatusCodes.Status422UnprocessableEntity,
            _ => throw new ArgumentOutOfRangeException(nameof(error), error.Type, "Unknown error type."),
        };

        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, status, title: error.Message);
        problem.Extensions["code"] = error.Code;
        foreach (var (key, value) in error.Data)
            problem.Extensions[key] = value;
        return new ObjectResult(problem) { StatusCode = status };
    }
}
