using Microsoft.EntityFrameworkCore;

namespace Notification.Api.Data;

public class Notification
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string EventType { get; set; } = "";
    public string Content { get; set; } = "";
    public string? Link { get; set; }
    public Guid? EventId { get; set; }
    public string? CorrelationId { get; set; }
    public bool IsRead { get; set; }
    public string DeliveryStatus { get; set; } = "Pending";   // Pending | Sent | Failed
    public string? EmailStatus { get; set; }
    public int EmailAttempts { get; set; }
    public DateTime? EmailNextAttemptAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Ghi nhận sự kiện đã xử lý để consumer idempotent theo EventId.</summary>
public class ProcessedEvent
{
    public Guid EventId { get; set; }
    public DateTime ProcessedAt { get; set; } = DateTime.UtcNow;
}

public class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Notification>(e =>
        {
            e.HasIndex(x => x.UserId);
            e.Property(x => x.EventType).HasMaxLength(100);
            e.Property(x => x.Link).HasMaxLength(300);
            e.Property(x => x.CorrelationId).HasMaxLength(128);
            e.Property(x => x.DeliveryStatus).HasMaxLength(20);
            e.Property(x => x.EmailStatus).HasMaxLength(20);
            e.HasIndex(x => new { x.EmailStatus, x.EmailNextAttemptAt });
        });
        b.Entity<ProcessedEvent>().HasKey(x => x.EventId);
    }
}
