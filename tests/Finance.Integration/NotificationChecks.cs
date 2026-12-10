using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Notification.Api.Controllers;
using Notification.Api.Data;
using Notification.Api.Services;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Messaging;

internal static class NotificationChecks
{
    public static async Task RunAsync()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var admin = Guid.NewGuid();
        var employer = Guid.NewGuid();
        var freelancer = Guid.NewGuid();
        var contract = Guid.NewGuid();
        var milestone = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var fault = new FailNextNotificationSave();
        var services = new ServiceCollection().AddLogging().AddOptions<SmtpOptions>().Services
            .AddSingleton<IIdentityEmailClient>(new AdminDirectory(admin))
            .AddSingleton<RabbitMqConnection>()
            .AddDbContext<NotificationDbContext>(b => b.UseSqlite(connection).AddInterceptors(fault));
        var registration = typeof(NotificationDbContext).Assembly.GetType("Notification.Api.Consumers.ContractNotifications", true)!;
        registration.GetMethod("Register")!.Invoke(null, [services]);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        await db.Database.EnsureCreatedAsync();

        var created = new ContractCreatedEvent(contract, Guid.NewGuid(), employer, freelancer, "QA", 50000)
        { CorrelationId = "notification-qa", OccurredAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
        await Deliver(created);
        await Deliver(created);
        await CheckEvent(created, $"/hop-dong/{contract}", freelancer);
        Check(await db.ProcessedEvents.CountAsync(x => x.EventId == created.EventId) == 1,
            "Redelivery giữ một Inbox, một thông báo đúng UserId, CorrelationId và thời điểm.");
        var retry = created with { EventId = Guid.NewGuid() };
        fault.Armed = true;
        var failed = false;
        try { await Deliver(retry); }
        catch (DbUpdateException) { failed = true; }
        Check(failed && !await db.ProcessedEvents.AnyAsync(e => e.EventId == retry.EventId) &&
            !await db.Notifications.AnyAsync(n => n.EventId == retry.EventId), "Lỗi ghi NotificationDb không tạo Inbox hoặc thông báo dở dang.");
        await Deliver(retry);
        await CheckEvent(retry, $"/hop-dong/{contract}", freelancer);
        var draft = new ContractDraftRevisedEvent(contract, freelancer, 2);
        await Deliver(draft);
        await CheckEvent(draft, $"/hop-dong/{contract}", freelancer);
        Check(FinancialRouting.RequiredQueues(draft.EventType).SequenceEqual(["notification.finance.contractdraftrevised"]),
            "Sửa bản nháp chỉ đi đến Notification.");
        var activated = new ContractActivatedEvent(contract, employer, freelancer, 50000, 0.05m, 5000,
            [new MilestoneInfo(milestone, 1, 50000)]);
        await Deliver(activated);
        await CheckEvent(activated, $"/hop-dong/{contract}", employer, freelancer);
        var submitted = new MilestoneSubmittedEvent(contract, milestone, employer, freelancer, 1);
        await Deliver(submitted);
        await CheckEvent(submitted, $"/hop-dong/{contract}?milestoneId={milestone}", employer);
        var escrow = new ContractFinancialEvent(FundEventKind.EscrowFunded, contract, employer, freelancer, milestone);
        await Deliver(escrow);
        await CheckEvent(escrow, $"/hop-dong/{contract}?milestoneId={milestone}", freelancer);
        var deposit = new ContractFinancialEvent(FundEventKind.DepositHeld, contract, employer, freelancer);
        await Deliver(deposit);
        await CheckEvent(deposit, $"/hop-dong/{contract}", employer);
        var paid = new ContractFinancialEvent(FundEventKind.PaymentCompleted, contract, employer, freelancer, milestone, 50000, 5000);
        await Deliver(paid);
        await CheckEvent(paid, "/soon/vi", freelancer);
        var proposal = new CancellationProposedEvent(contract, caseId, employer);
        await Deliver(proposal);
        await CheckEvent(proposal, $"/tranh-chap/{caseId}", employer);
        var opened = new ContractFinancialEvent(FundEventKind.DisputeOpened, contract, employer, freelancer, CaseId: caseId);
        await Deliver(opened);
        await CheckEvent(opened, $"/tranh-chap/{caseId}", employer, freelancer, admin);
        var resolved = new ContractFinancialEvent(FundEventKind.DisputeResolved, contract, employer, freelancer, CaseId: caseId);
        await Deliver(resolved);
        await CheckEvent(resolved, $"/tranh-chap/{caseId}", employer, freelancer);
        Check(FinancialRouting.RequiredQueues(proposal.EventType).SequenceEqual(["notification.finance.cancellationproposed"]),
            "Sự kiện đề nghị hủy chỉ đi tới Notification, không đi tới Payment.");

        var foreign = await db.Notifications.AsNoTracking().SingleAsync(x => x.EventId == created.EventId);
        var controller = new NotificationsController(db)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", employer.ToString())], "test")) } }
        };
        var first = await controller.Page(pageSize: 1);
        var second = await controller.Page(2, 1);
        Check(first.TotalCount >= 2 && first.Items.Single().Id != second.Items.Single().Id &&
            await controller.MarkRead(foreign.Id, default) is NotFoundResult, "Danh sách có phân trang và từ chối thao tác trên thông báo tài khoản khác.");
        var own = first.Items.Single();
        await controller.MarkRead(own.Id, default);
        Check((await controller.Page(pageSize: 1)).Items.Single().IsRead, "Đánh dấu đã đọc vào đúng bản ghi.");
        await controller.MarkUnread(own.Id, default);
        Check(!(await controller.Page(pageSize: 1)).Items.Single().IsRead, "Đánh dấu chưa đọc vào đúng bản ghi.");
        await controller.MarkAllRead();
        Check((await controller.Page()).Items.All(x => x.IsRead) &&
            !await db.Notifications.AsNoTracking().Where(x => x.Id == foreign.Id).Select(x => x.IsRead).SingleAsync(),
            "Đánh dấu tất cả chỉ tác động tài khoản hiện tại.");

        using var sql = new NotificationDbContext(new DbContextOptionsBuilder<NotificationDbContext>()
            .UseSqlServer("Server=localhost;Database=NotificationFixture;Integrated Security=True").Options);
        var migration = sql.GetService<IMigrator>().GenerateScript("20261210014402_FinancialEmailDelivery");
        Check(migration.Contains("ADD [EventId] uniqueidentifier NULL", StringComparison.Ordinal) &&
            !migration.Contains("DROP", StringComparison.OrdinalIgnoreCase), "Migration nâng cấp chỉ thêm cột nullable, giữ dữ liệu cũ.");
        await CheckSmtpSandboxAsync();

        async Task Deliver(IntegrationEvent evt)
        {
            var queue = FinancialRouting.Queue("notification", evt.EventType);
            var consumer = provider.GetServices<IHostedService>().Single(service =>
                (string?)service.GetType().GetProperty("QueueName", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(service) == queue);
            var result = consumer.GetType().GetMethod("HandleAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(consumer, [evt, scope.ServiceProvider, CancellationToken.None]);
            await (Task)result!;
        }

        async Task CheckEvent(IntegrationEvent evt, string link, params Guid[] users)
        {
            var items = await db.Notifications.AsNoTracking().Where(x => x.EventId == evt.EventId).ToListAsync();
            Check(items.Select(n => n.UserId).Order().SequenceEqual(users.Order()) &&
                items.All(n => n.Link == link && n.CorrelationId == evt.CorrelationId && n.CreatedAt == evt.OccurredAt && n.EmailStatus == null),
                $"{evt.EventType}: đúng người nhận và đường dẫn. SMTP chưa cấu hình không chặn in-app.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {message}");
    }

    private static async Task CheckSmtpSandboxAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var options = new SmtpOptions
        {
            Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port,
            From = "sender@example.test", EnableSsl = false
        };
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync(timeout.Token);
        var services = new ServiceCollection().AddLogging().AddOptions()
            .AddSingleton<IOptions<SmtpOptions>>(Options.Create(options))
            .AddSingleton<RabbitMqConnection>()
            .AddSingleton<IEmailSender, SmtpEmailSender>()
            .AddSingleton<IIdentityEmailClient>(new SandboxEmailDirectory())
            .AddDbContext<NotificationDbContext>(b => b.UseSqlite(connection));
        var assembly = typeof(NotificationDbContext).Assembly;
        var registration = assembly.GetType("Notification.Api.Consumers.ContractNotifications", true)!;
        registration.GetMethod("Register")!.Invoke(null, [services]);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        await db.Database.EnsureCreatedAsync(timeout.Token);
        var created = new ContractCreatedEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "QA sandbox", 50_000);
        var queue = FinancialRouting.Queue("notification", created.EventType);
        var consumer = provider.GetServices<IHostedService>().Single(service =>
            (string?)service.GetType().GetProperty("QueueName", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(service) == queue);
        var dispatched = consumer.GetType().GetMethod("HandleAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(consumer, [created, scope.ServiceProvider, timeout.Token]);
        await (Task)dispatched!;
        Check(await db.Notifications.AsNoTracking().CountAsync(n => n.EventId == created.EventId && n.EmailStatus == "Pending") == 1,
            "Sự kiện tạo hợp đồng QA ghi một email Pending.");

        var capture = ReceiveAsync();
        var workerType = assembly.GetType("Notification.Api.Services.BusinessEmailWorker", true)!;
        using var worker = (BackgroundService)ActivatorUtilities.CreateInstance(provider, workerType);
        var delivery = workerType.GetMethod("DeliverAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)delivery.Invoke(worker, [timeout.Token])!;
        await (Task)delivery.Invoke(worker, [timeout.Token])!;
        var (recipient, data) = await capture;
        Check(recipient && data.Contains("Subject:", StringComparison.Ordinal) && data.Contains("qa@example.test", StringComparison.Ordinal),
            "SMTP sandbox loopback nhận email tạo hợp đồng QA qua worker.");
        Check(await db.Notifications.AsNoTracking().CountAsync(n => n.EventId == created.EventId && n.EmailStatus == "Sent" && n.EmailAttempts == 1) == 1,
            "Worker ghi Sent một lần và bỏ qua khi chạy lại.");

        async Task<(bool Recipient, string Data)> ReceiveAsync()
        {
            using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
            await using var stream = peer.GetStream();
            using var input = new StreamReader(stream);
            await using var output = new StreamWriter(stream) { AutoFlush = true, NewLine = "\r\n" };
            await output.WriteLineAsync("220 localhost SMTP sandbox");
            var recipient = false;
            var body = new System.Text.StringBuilder();
            while (await input.ReadLineAsync(timeout.Token) is { } command)
            {
                if (command.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
                    recipient = command.Contains("qa@example.test", StringComparison.OrdinalIgnoreCase);
                if (command == "DATA")
                {
                    await output.WriteLineAsync("354 End with dot");
                    while (await input.ReadLineAsync(timeout.Token) is { } line && line != ".") body.AppendLine(line);
                    await output.WriteLineAsync("250 Message accepted");
                }
                else if (command == "QUIT")
                {
                    await output.WriteLineAsync("221 Closing connection");
                    break;
                }
                else await output.WriteLineAsync("250 OK");
            }
            return (recipient, body.ToString());
        }
    }

    private sealed class AdminDirectory(Guid admin) : IIdentityEmailClient
    {
        public Task<string?> GetEmailAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<Guid[]> GetAdminIdsAsync(CancellationToken ct) => Task.FromResult<Guid[]>([admin]);
    }

    private sealed class SandboxEmailDirectory : IIdentityEmailClient
    {
        public Task<string?> GetEmailAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>("qa@example.test");
        public Task<Guid[]> GetAdminIdsAsync(CancellationToken ct) => Task.FromResult(Array.Empty<Guid>());
    }

    private sealed class FailNextNotificationSave : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Armed) return base.SavingChangesAsync(eventData, result, cancellationToken);
            Armed = false;
            throw new DbUpdateException("Lỗi ghi dữ liệu trong fixture Notification.");
        }
    }
}
