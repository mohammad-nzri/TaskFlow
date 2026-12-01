using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TaskFlow.Application.Features.Auth;
using TaskFlow.Infrastructure.Identity;
using TaskFlow.Infrastructure.Jobs;

namespace TaskFlow.API.Controllers;

/// <summary>
/// Registration, sign-in and session management.
/// </summary>
/// <remarks>
/// Sign-in, registration and refresh are limited per IP address (<c>RateLimiting:AuthPermitLimit</c> per minute).
/// </remarks>
[Route("api/auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly IAuthService _auth;

    public AuthController(IAuthService auth)
    {
        _auth = auth;
    }

    /// <summary>
    /// Creates an account and signs it in.
    /// </summary>
    /// <response code="201">Account created; the response contains a token pair.</response>
    /// <response code="400">The request failed validation (e.g. weak password).</response>
    /// <response code="409">The email is already registered.</response>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AuthResponse>> Register(RegisterRequest request, CancellationToken cancellationToken)
    {
        var response = await _auth.RegisterAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Me), null, response);
    }

    /// <summary>
    /// Signs in with email and password.
    /// </summary>
    /// <remarks>The account is locked for a while after too many failed attempts.</remarks>
    /// <response code="200">Signed in.</response>
    /// <response code="401">Wrong credentials, or the account is locked or disabled.</response>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public Task<AuthResponse> Login(LoginRequest request, CancellationToken cancellationToken) =>
        _auth.LoginAsync(request, cancellationToken);

    /// <summary>
    /// Exchanges a refresh token for a new token pair.
    /// </summary>
    /// <remarks>
    /// Refresh tokens are single-use. Presenting one that was already used, or racing two requests with
    /// the same token, revokes every token issued from the same sign-in.
    /// </remarks>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public Task<AuthResponse> Refresh(RefreshRequest request, CancellationToken cancellationToken) =>
        _auth.RefreshAsync(request, cancellationToken);

    /// <summary>
    /// Revokes one refresh token (sign out on this device).
    /// </summary>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken cancellationToken)
    {
        await _auth.LogoutAsync(request, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Signs out everywhere: revokes all refresh tokens and invalidates every access token already issued.
    /// </summary>
    [HttpPost("logout-all")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
    {
        await _auth.RevokeAllSessionsAsync(cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Changes the password and signs out every other session.
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        await _auth.ChangePasswordAsync(request, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Returns the signed-in user.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public Task<UserDto> Me(CancellationToken cancellationToken) => _auth.GetCurrentAsync(cancellationToken);

    /// <summary>
    /// Opens the background jobs dashboard for a system administrator.
    /// </summary>
    /// <remarks>
    /// Copies the current access token into an HttpOnly, SameSite=Strict cookie scoped to the dashboard
    /// path, so the browser can open the dashboard. The cookie expires with the token.
    /// </remarks>
    [HttpPost("jobs-dashboard-session")]
    [Authorize(Roles = JwtTokenService.SystemAdminRole)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public IActionResult JobsDashboardSession([FromServices] IOptions<HangfireOptions> hangfire, [FromServices] IOptions<JwtOptions> jwt, [FromServices] IWebHostEnvironment environment)
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return Unauthorized();

        Response.Cookies.Append(DashboardCookie.Name, header["Bearer ".Length..].Trim(), new CookieOptions
        {
            HttpOnly = true,
            // Behind a TLS-terminating proxy the request looks like plain http, so only Development
            // (where the dashboard may really be opened over http) sends the cookie without Secure.
            Secure = Request.IsHttps || !environment.IsDevelopment(),
            SameSite = SameSiteMode.Strict,
            Path = hangfire.Value.DashboardPath,
            MaxAge = TimeSpan.FromMinutes(jwt.Value.AccessTokenMinutes)
        });

        return NoContent();
    }
}
