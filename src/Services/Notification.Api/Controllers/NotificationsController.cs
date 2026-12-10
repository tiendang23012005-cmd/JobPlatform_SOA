
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Notification.Api.Data;
using Shared.Contracts.Notifications;
using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Shared.Infrastructure.Extensions;

namespace Notification.Api.Controllers;

[ApiController]
[Route("api/v1/notifications")]
[Authorize(Policy = Policies.VerifiedUser)]
public class NotificationsController(NotificationDbContext db) : ControllerBase
{
    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue("sub")!);

    // Lấy danh sách thông báo của người dùng
    [HttpGet]
    public async Task<IActionResult> List()
    {
        var notifications = await ForUser()
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Take(50)
            .Select(Projection)
            .ToListAsync();

        return Ok(notifications);
    }

    [HttpGet("page")]
    public async Task<NotificationPage> Page([Range(1, 1000000)] int page = 1,
        [Range(1, 50)] int pageSize = 20, CancellationToken ct = default)
    {
        var query = ForUser();
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).Select(Projection).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    private IQueryable<Data.Notification> ForUser() => db.Notifications.AsNoTracking().Where(n => n.UserId == CurrentUserId);

    private static readonly Expression<Func<Data.Notification, NotificationItem>> Projection =
        n => new NotificationItem(n.Id, n.EventType, n.Content, n.IsRead, n.CreatedAt, n.Link, n.EventId, n.CorrelationId);

    // Đếm số thông báo chưa đọc
    [HttpGet("unread-count")]
    public async Task<IActionResult> UnreadCount()
    {
        var count = await db.Notifications
            .CountAsync(n => n.UserId == CurrentUserId && !n.IsRead);

        return Ok(new { unreadCount = count });
    }

    // Đánh dấu một thông báo đã đọc
    [HttpPut("{id:guid}/read")]
    public Task<IActionResult> MarkRead(Guid id, CancellationToken ct) => SetRead(id, true, ct);

    [HttpPut("{id:guid}/unread")]
    public Task<IActionResult> MarkUnread(Guid id, CancellationToken ct) => SetRead(id, false, ct);

    private async Task<IActionResult> SetRead(Guid id, bool isRead, CancellationToken ct)
    {
        var notification = await db.Notifications
            .FirstOrDefaultAsync(n => n.Id == id && n.UserId == CurrentUserId, ct);

        if (notification is null)
            return NotFound();

        notification.IsRead = isRead;
        await db.SaveChangesAsync(ct);

        return NoContent();
    }

    // Đánh dấu tất cả thông báo đã đọc
    [HttpPut("read-all")]
    public async Task<IActionResult> MarkAllRead()
    {
        await db.Notifications
            .Where(n => n.UserId == CurrentUserId && !n.IsRead)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsRead, true));

        return NoContent();
    }
}
