namespace Shared.Contracts.Notifications;

public sealed record NotificationItem(Guid Id, string EventType, string Content, bool IsRead, DateTime CreatedAt,
    string? Link = null, Guid? EventId = null, string? CorrelationId = null);

public sealed record NotificationPage(IReadOnlyList<NotificationItem> Items, int Page, int PageSize, int TotalCount);
