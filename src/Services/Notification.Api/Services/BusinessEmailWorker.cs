using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Notification.Api.Data;

namespace Notification.Api.Services;

internal sealed class BusinessEmailWorker(IServiceScopeFactory scopes, IOptions<SmtpOptions> smtp,
    ILogger<BusinessEmailWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(smtp.Value.Host)) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(ct))
        {
            try { await DeliverAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { log.LogWarning("Lỗi tải hàng đợi email ({ErrorType}).", ex.GetType().Name); }
        }
    }

    private async Task DeliverAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var now = DateTime.UtcNow;
        var ids = await db.Notifications.Where(x => x.EmailStatus == "Pending" &&
            (x.EmailNextAttemptAt == null || x.EmailNextAttemptAt <= now))
            .OrderBy(x => x.CreatedAt).Select(x => x.Id).Take(20).ToListAsync(ct);

        foreach (var id in ids)
        {
            var until = DateTime.UtcNow.AddMinutes(2);
            var claimed = await db.Notifications.Where(x => x.Id == id && x.EmailStatus == "Pending" &&
                (x.EmailNextAttemptAt == null || x.EmailNextAttemptAt <= now))
                .ExecuteUpdateAsync(x => x.SetProperty(n => n.EmailNextAttemptAt, until), ct);
            if (claimed == 0) continue;

            var entry = await db.Notifications.FindAsync([id], ct) ?? throw new InvalidOperationException();
            entry.EmailAttempts++;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var email = await scope.ServiceProvider.GetRequiredService<IIdentityEmailClient>()
                    .GetEmailAsync(entry.UserId, timeout.Token);
                if (string.IsNullOrWhiteSpace(email)) entry.EmailStatus = "Failed";
                else
                {
                    await scope.ServiceProvider.GetRequiredService<IEmailSender>()
                        .SendAsync(email, "Thông báo JobPlatform", entry.Content, timeout.Token);
                    entry.EmailStatus = "Sent";
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                entry.EmailStatus = entry.EmailAttempts >= 5 ? "Failed" : "Pending";
                log.LogWarning("Gửi email {Id} lỗi lần {Attempt} ({ErrorType}).", id, entry.EmailAttempts, ex.GetType().Name);
            }
            entry.EmailNextAttemptAt = entry.EmailStatus == "Pending"
                ? DateTime.UtcNow.AddSeconds(10 * Math.Pow(2, entry.EmailAttempts - 1)) : null;
            await db.SaveChangesAsync(ct);
        }
    }
}
