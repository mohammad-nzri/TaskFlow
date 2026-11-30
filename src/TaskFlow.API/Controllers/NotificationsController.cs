using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TaskFlow.Application.Features.Notifications;
using TaskFlow.SharedKernel.Paging;

namespace TaskFlow.API.Controllers;

/// <summary>
/// The caller's notifications. New ones are also pushed live over <c>/hubs/notifications</c>.
/// </summary>
[Route("api/notifications")]
[Authorize]
public sealed class NotificationsController : ApiControllerBase
{
    private readonly INotificationService _notifications;

    public NotificationsController(INotificationService notifications)
    {
        _notifications = notifications;
    }

    [HttpGet]
    [ProducesResponseType(typeof(CursorPage<NotificationDto>), StatusCodes.Status200OK)]
    public Task<CursorPage<NotificationDto>> List([FromQuery] bool unreadOnly, [FromQuery] string? cursor, [FromQuery] int limit, CancellationToken cancellationToken) =>
        _notifications.ListAsync(unreadOnly, cursor, limit, cancellationToken);

    [HttpGet("unread-count")]
    [ProducesResponseType(typeof(UnreadCountDto), StatusCodes.Status200OK)]
    public Task<UnreadCountDto> UnreadCount(CancellationToken cancellationToken) => _notifications.UnreadCountAsync(cancellationToken);

    [HttpPost("{notificationId:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkRead(Guid notificationId, CancellationToken cancellationToken)
    {
        await _notifications.MarkReadAsync(notificationId, cancellationToken);
        return NoContent();
    }

    [HttpPost("read-all")]
    [ProducesResponseType(typeof(UnreadCountDto), StatusCodes.Status200OK)]
    public async Task<UnreadCountDto> MarkAllRead(CancellationToken cancellationToken)
    {
        await _notifications.MarkAllReadAsync(cancellationToken);
        return await _notifications.UnreadCountAsync(cancellationToken);
    }
}
