using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Attendance.Api.Auth;

/// <summary>
/// CSRF protection for the API: every state-changing request (anything but GET, HEAD, OPTIONS, TRACE) must carry
/// a valid antiforgery token in the X-XSRF-TOKEN header. Registered as a global filter, so no action can forget it.
/// (MVC's AutoValidateAntiforgeryToken needs the view services, which a controllers-only API does not register.)
/// </summary>
internal sealed class ValidateCsrfTokenFilter(IAntiforgery antiforgery, ProblemDetailsFactory problems) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method))
            return;

        // A missing session is already a 401: the authorization middleware runs before MVC filters.
        if (await antiforgery.IsRequestValidAsync(context.HttpContext))
            return;

        var problem = problems.CreateProblemDetails(context.HttpContext, StatusCodes.Status400BadRequest,
            title: "Missing or invalid CSRF token.");
        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
    }
}
