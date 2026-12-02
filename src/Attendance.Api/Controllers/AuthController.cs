using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Attendance.Api.Auth;
using Attendance.Infrastructure.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Attendance.Api.Controllers;

[Route("api/auth")]
public sealed class AuthController(SignInManager<AppUser> signInManager, IAntiforgery antiforgery) : ApiControllerBase
{
    /// <summary>
    /// Issues the CSRF token in a readable cookie. Call it before the first state-changing request, and again
    /// after login and logout: tokens are bound to the signed-in user.
    /// </summary>
    [HttpGet("csrf")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult Csrf()
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        Response.Cookies.Append(AuthServiceCollectionExtensions.AntiforgeryTokenCookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false, // the SPA reads it and sends it back in the X-XSRF-TOKEN header
            Secure = true,
            SameSite = SameSiteMode.Strict,
        });
        return NoContent();
    }

    /// <summary>
    /// Signs in with email and password. Every failure (unknown email, wrong password, deactivated or locked
    /// account) returns the same 401, so the response does not reveal whether an account exists.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(LoginRateLimiting.Policy)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        var user = await signInManager.UserManager.FindByEmailAsync(request.Email.Trim());
        if (user is not null)
        {
            var result = await signInManager.PasswordSignInAsync(user, request.Password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded)
                return NoContent();
        }

        return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout()
    {
        await signInManager.SignOutAsync();
        return NoContent();
    }

    /// <summary>The signed-in user, read from the session's claims.</summary>
    [HttpGet("me")]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    public ActionResult<MeResponse> Me() => new MeResponse(
        CurrentUserId,
        Guid.Parse(User.FindFirstValue(TenantClaimTypes.TenantId) ?? throw new InvalidOperationException("The signed-in user has no tenant claim.")),
        User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
        User.FindFirstValue(TenantClaimTypes.FullName) ?? string.Empty,
        User.FindFirstValue(ClaimTypes.Role) ?? string.Empty,
        User.FindFirstValue(TenantClaimTypes.TenantName) ?? string.Empty,
        User.FindFirstValue(TenantClaimTypes.TimeZoneId) ?? string.Empty);
}

public sealed record LoginRequest([Required, MaxLength(256)] string Email, [Required, MaxLength(256)] string Password);

public sealed record MeResponse(Guid Id, Guid TenantId, string Email, string FullName, string Role, string TenantName, string TimeZoneId);
