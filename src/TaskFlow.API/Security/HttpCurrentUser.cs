using System.Security.Claims;
using TaskFlow.Application.Abstractions;
using TaskFlow.Infrastructure.Identity;

namespace TaskFlow.API.Security;

/// <summary>
/// The signed-in user of the current HTTP request, or nobody (background jobs, anonymous calls).
/// </summary>
public sealed class HttpCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _accessor;

    public HttpCurrentUser(IHttpContextAccessor accessor)
    {
        _accessor = accessor;
    }

    private ClaimsPrincipal? Principal => _accessor.HttpContext?.User;

    public Guid? UserId =>
        Principal?.Identity?.IsAuthenticated == true
        && Guid.TryParse(Principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? Principal.FindFirstValue("sub"), out var id)
            ? id
            : null;

    public bool IsSystemAdmin => Principal?.IsInRole(JwtTokenService.SystemAdminRole) == true;

    public string? IpAddress => _accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? CorrelationId => _accessor.HttpContext?.TraceIdentifier;
}
