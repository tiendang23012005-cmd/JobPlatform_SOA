
using Microsoft.EntityFrameworkCore;
using Notification.Api.Data;
using Shared.Contracts.Events;
using Shared.Infrastructure.Messaging;

namespace Notification.Api.Consumers;

// Thông báo khi công việc được duyệt
public class JobApprovedConsumer(
    RabbitMqConnection mq,
    IServiceScopeFactory scopes,
    ILogger<JobApprovedConsumer> logger)
    : EventConsumer<JobApprovedEvent>(mq, scopes, logger)
{
    protected override string QueueName => "notification.job-approved";
    protected override string RoutingKey => "JobApproved";

    protected override Task HandleAsync(
        JobApprovedEvent evt, IServiceProvider sp, CancellationToken ct)
        => NotificationHelper.SaveAsync(
            evt, evt.EmployerId,
            $"Công việc '{evt.Title}' đã được duyệt.", sp, ct);
}

// Thông báo khi freelancer gửi đơn ứng tuyển
public class ApplicationSubmittedConsumer(
    RabbitMqConnection mq,
    IServiceScopeFactory scopes,
    ILogger<ApplicationSubmittedConsumer> logger)
    : EventConsumer<ApplicationSubmittedEvent>(mq, scopes, logger)
{
    protected override string QueueName => "notification.application-submitted";
    protected override string RoutingKey => "ApplicationSubmitted";

    protected override Task HandleAsync(
        ApplicationSubmittedEvent evt, IServiceProvider sp, CancellationToken ct)
        => NotificationHelper.SaveAsync(
            evt, evt.EmployerId,
            $"Có đơn ứng tuyển mới cho công việc '{evt.JobTitle}'.", sp, ct);
}

// Thông báo khi đơn ứng tuyển được chấp nhận
public class ApplicationAcceptedConsumer(
    RabbitMqConnection mq,
    IServiceScopeFactory scopes,
    ILogger<ApplicationAcceptedConsumer> logger)
    : EventConsumer<ApplicationAcceptedEvent>(mq, scopes, logger)
{
    protected override string QueueName => "notification.application-accepted";
    protected override string RoutingKey => "ApplicationAccepted";

    protected override async Task HandleAsync(
        ApplicationAcceptedEvent evt, IServiceProvider sp, CancellationToken ct)
    {
        await NotificationHelper.SaveAsync(
            evt, evt.FreelancerId,
            $"Đơn ứng tuyển vào '{evt.JobTitle}' đã được chấp nhận.", sp, ct);
    }
}

// Thông báo khi đơn ứng tuyển bị từ chối
public class ApplicationRejectedConsumer(
    RabbitMqConnection mq,
    IServiceScopeFactory scopes,
    ILogger<ApplicationRejectedConsumer> logger)
    : EventConsumer<ApplicationRejectedEvent>(mq, scopes, logger)
{
    protected override string QueueName => "notification.application-rejected";
    protected override string RoutingKey => "ApplicationRejected";

    protected override Task HandleAsync(
        ApplicationRejectedEvent evt, IServiceProvider sp, CancellationToken ct)
        => NotificationHelper.SaveAsync(
            evt, evt.FreelancerId,
            $"Đơn ứng tuyển vào '{evt.JobTitle}' đã bị từ chối. Lý do: {evt.Reason}",
            sp, ct);
}

// Thông báo khi nạp ví thành công
public class WalletTopUpCompletedConsumer(
    RabbitMqConnection mq,
    IServiceScopeFactory scopes,
    ILogger<WalletTopUpCompletedConsumer> logger)
    : EventConsumer<WalletTopUpCompletedEvent>(mq, scopes, logger)
{
    protected override string QueueName => "notification.wallet-topup-completed";
    protected override string RoutingKey => "WalletTopUpCompleted";

    protected override Task HandleAsync(
        WalletTopUpCompletedEvent evt, IServiceProvider sp, CancellationToken ct)
        => NotificationHelper.SaveAsync(
            evt, evt.UserId,
            $"Bạn đã nạp thành công {evt.Amount:N0} VNĐ vào ví.", sp, ct, "/soon/vi");
}

// Hàm dùng chung để lưu thông báo và chống xử lý trùng sự kiện
internal static class NotificationHelper
{
    public static Task SaveAsync(
        IntegrationEvent evt,
        Guid userId,
        string content,
        IServiceProvider sp,
        CancellationToken ct, string? link = null) => SaveForAsync(evt, [userId], content, sp, ct, link);

    public static async Task SaveForAsync(IntegrationEvent evt, IEnumerable<Guid> users,
        string content, IServiceProvider sp, CancellationToken ct, string? link = null, bool sendEmail = false)
    {
        var db = sp.GetRequiredService<NotificationDbContext>();

        if (await db.ProcessedEvents.AnyAsync(
            x => x.EventId == evt.EventId, ct))
            return;

        foreach (var userId in users.Where(id => id != Guid.Empty).Distinct())
            db.Notifications.Add(new Data.Notification
            {
                UserId = userId,
                EventType = evt.EventType,
                Content = content,
                Link = link,
                EventId = evt.EventId,
                CorrelationId = evt.CorrelationId,
                CreatedAt = evt.OccurredAt,
                DeliveryStatus = "Sent",
                EmailStatus = sendEmail ? "Pending" : null
            });

        db.ProcessedEvents.Add(new ProcessedEvent
        {
            EventId = evt.EventId
        });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Khóa chính Inbox là điểm phân xử khi hai consumer nhận cùng một EventId.
            db.ChangeTracker.Clear();
            if (!await db.ProcessedEvents.AnyAsync(x => x.EventId == evt.EventId, ct)) throw;
        }
    }
}
