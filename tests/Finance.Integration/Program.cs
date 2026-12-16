using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using Contract.Api.Data;
using Contract.Api.Options;
using Contract.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Notification.Api.Data;
using Notification.Api.Services;
using Payment.Api.Controllers;
using Payment.Api.Data;
using Payment.Api.Services;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;

if (args.Contains("--cv-reviewer"))
{
    await CvReviewerChecks.RunAsync();
    return;
}
if (args.Contains("--notifications"))
{
    await NotificationChecks.RunAsync();
    return;
}
if (args.Contains("--notification-broker"))
{
    await NotificationBrokerChecks.RunAsync();
    return;
}

using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
connection.CreateCollation("Latin1_General_100_BIN2", StringComparer.Ordinal.Compare);
var paymentOptions = new DbContextOptionsBuilder<PaymentDbContext>().UseSqlite(connection)
    .AddInterceptors(new SqlServerLockInterceptor()).Options;
using var payment = new SqlitePayment(paymentOptions);
await payment.Database.EnsureCreatedAsync();

var employer = Guid.NewGuid();
var freelancer = Guid.NewGuid();
payment.Wallets.AddRange(new Wallet { UserId = employer, Balance = 400_000 },
    new Wallet { UserId = freelancer, Balance = 100_000 });
await payment.SaveChangesAsync();
payment.ChangeTracker.Clear();

var contractId = Guid.NewGuid();
var milestoneId = Guid.NewGuid();
var terms = new FundingTerms(contractId, 1, employer, freelancer, .075m, 30_000, true,
    [new FundingMilestone(milestoneId, 300_000, true)]);
var service = new ContractFundsService(payment);
var ct = CancellationToken.None;
await Reject(() => service.FundAsync(terms with { CanFund = false }, employer, FundKind.Escrow, milestoneId, "inactive", "qa", ct));
await Reject(() => service.FundAsync(terms, freelancer, FundKind.Escrow, milestoneId, "wrong-user", "qa", ct));
await Reject(() => service.FundAsync(terms with { DepositAmount = 2_000_001 }, freelancer, FundKind.Deposit, contractId, "over-cap", "qa", ct));
await Reject(() => service.FundAsync(terms with { DepositAmount = 200_000 }, freelancer, FundKind.Deposit, contractId, "insufficient", "qa", ct));
Check(await payment.Transactions.CountAsync() == 0 && await payment.OutboxMessages.CountAsync() == 0,
    "Từ chối hợp đồng chưa hiệu lực, sai chủ sở hữu, vượt trần hoặc thiếu tiền.");

var escrow = await service.FundAsync(terms, employer, FundKind.Escrow, milestoneId, "escrow", "qa", ct);
var again = await service.FundAsync(terms, employer, FundKind.Escrow, milestoneId, "escrow", "qa", ct);
var deposit = await service.FundAsync(terms, freelancer, FundKind.Deposit, contractId, "deposit", "qa", ct);
var againDeposit = await service.FundAsync(terms, freelancer, FundKind.Deposit, contractId, "deposit-2", "qa", ct);
await Reject(() => service.FundAsync(terms, employer, FundKind.Escrow, Guid.NewGuid(), "escrow", "qa", ct));
Check(escrow.Id == again.Id && deposit.Id == againDeposit.Id && await payment.Transactions.CountAsync() == 2,
    "Ký quỹ và đặt cọc đúng một lần.");
await CheckWallet(employer, 100_000m, 300_000m);
await CheckWallet(freelancer, 70_000m, 30_000m);

var caseId = Guid.NewGuid();
var hold = new FinancialCaseRequestedEvent(contractId, caseId, employer, freelancer, FinancialCaseAction.Hold);
await service.ApplyCaseAsync(hold, ct);
await service.ApplyCaseAsync(hold, ct);
var approve = new MilestoneApprovedEvent(contractId, milestoneId, employer, freelancer, 300_000m, .075m, false);
await service.ReleaseAsync(approve, ct);
await service.ReleaseAsync(approve, ct);
await CheckWallet(employer, 100_000m, 300_000m);
Check(await payment.DeferredPayouts.CountAsync() == 1 && await payment.Transactions.CountAsync() == 2,
    "Hồ sơ giữ tiền chặn giải ngân và chống lưu lệnh chờ trùng.");

var badPlan = new FinancialCaseRequestedEvent(contractId, caseId, employer, freelancer, FinancialCaseAction.Settle,
    new SettlementPlan([new MilestoneAllocation(milestoneId, 300_001)], 30_001));
await service.ApplyCaseAsync(badPlan, ct);
var badResult = await payment.OutboxMessages.Where(x => x.EventType == nameof(FundEventKind.FinancialCaseConfirmed))
    .Select(x => x.Payload).ToListAsync();
Check(badResult.Any(x => JsonSerializer.Deserialize<ContractFinancialEvent>(x) is { Applied: false } reject &&
    reject.CommandId == badPlan.EventId), "Từ chối phương án vượt quỹ hoặc cọc.");

var resume = new FinancialCaseRequestedEvent(contractId, caseId, employer, freelancer, FinancialCaseAction.Resume);
await service.ApplyCaseAsync(resume, ct);
await service.ApplyCaseAsync(resume, ct);
await service.ReleaseAsync(approve with { EventId = Guid.NewGuid() }, ct);
await CheckWallet(employer, 100_000m, 0);
await CheckWallet(freelancer, 347_500m, 30_000m);
await CheckWallet(new Guid("8996de54-3862-44a7-bd89-1f13a7cdfc9c"), 22_500m, 0);
Check(await payment.Transactions.CountAsync() == 5 && await payment.DeferredPayouts.CountAsync() == 0,
    "Giải ngân sau khi mở khóa, tách phí, chống trùng cả với EventId khác.");

var complete = new ContractFinancialEvent(FundEventKind.ContractCompleted, contractId, employer, freelancer);
await service.CompleteAsync(complete, ct);
await service.CompleteAsync(complete with { EventId = Guid.NewGuid() }, ct);
await CheckWallet(freelancer, 377_500m, 0);
Check(await payment.Transactions.CountAsync() == 6, "Hoàn cọc khi hoàn thành đúng một lần.");

var second = Guid.NewGuid();
var secondMilestone = Guid.NewGuid();
var secondCase = Guid.NewGuid();
var other = terms with { ContractId = second, DepositAmount = 10_000, Milestones = [new FundingMilestone(secondMilestone, 70_000, true)] };
await service.FundAsync(other, employer, FundKind.Escrow, secondMilestone, "escrow-2", "qa", ct);
await service.FundAsync(other, freelancer, FundKind.Deposit, second, "deposit-3", "qa", ct);
await service.ApplyCaseAsync(new(second, secondCase, employer, freelancer, FinancialCaseAction.RefundUnstarted), ct);
await CheckWallet(employer, 30_000, 70_000);
await service.ApplyCaseAsync(new(second, secondCase, employer, freelancer, FinancialCaseAction.Hold), ct);
var settle = new FinancialCaseRequestedEvent(second, secondCase, employer, freelancer, FinancialCaseAction.Settle,
    new SettlementPlan([new MilestoneAllocation(secondMilestone, 25_000)], 4_000));
await service.ApplyCaseAsync(settle, ct);
await service.ApplyCaseAsync(settle, ct);
await CheckWallet(employer, 79_000m, 0);
await CheckWallet(freelancer, 396_625m, 0);
await CheckWallet(new Guid("8996de54-3862-44a7-bd89-1f13a7cdfc9c"), 24_375m, 0);
var all = await payment.Wallets.AsNoTracking().ToListAsync();
Check(all.Sum(w => w.Balance + w.LockedBalance) == 500_000m &&
    (await service.SummaryAsync(second, ct)).Funds.All(f => f.Remaining == 0),
    "Hủy đơn phương bị chặn. Quyết toán một phần, hoàn quỹ và khấu trừ cọc bảo toàn tổng tiền.");

var third = Guid.NewGuid();
var thirdMilestone = Guid.NewGuid();
var thirdCase = Guid.NewGuid();
var continued = terms with { ContractId = third, DepositAmount = 100, Milestones = [new FundingMilestone(thirdMilestone, 400, true)] };
await service.FundAsync(continued, employer, FundKind.Escrow, thirdMilestone, "escrow-3", "qa", ct);
await service.FundAsync(continued, freelancer, FundKind.Deposit, third, "deposit-4", "qa", ct);
await service.ApplyCaseAsync(new(third, thirdCase, employer, freelancer, FinancialCaseAction.Hold), ct);
var resolve = new FinancialCaseRequestedEvent(third, thirdCase, employer, freelancer, FinancialCaseAction.PayAndResume,
    new SettlementPlan([new MilestoneAllocation(thirdMilestone, 400)], 0));
await service.ApplyCaseAsync(resolve, ct);
await service.ApplyCaseAsync(resolve, ct);
var remained = await service.SummaryAsync(third, ct);
await CheckWallet(employer, 78_600m, 0);
await CheckWallet(freelancer, 396_895m, 100);
Check(!remained.OnHold && !remained.Closed && remained.Funds.Single(x => x.Kind == FundKind.Deposit).Remaining == 100,
    "Admin giải ngân và tiếp tục hợp đồng: mở khóa hồ sơ, giữ nguyên cọc và xử lý đúng một lần.");

await payment.Database.ExecuteSqlRawAsync("""
    CREATE TRIGGER Test_Outbox_Failure BEFORE INSERT ON OutboxMessages BEGIN
        SELECT RAISE(ABORT, 'Outbox failure');
    END;
    """);
var count = await payment.Transactions.CountAsync();
var drainedContract = Guid.NewGuid();
var failed = false;
try
{
    await service.FundAsync(other with { ContractId = drainedContract }, freelancer, FundKind.Deposit,
        drainedContract, "forced-rollback", "qa", ct);
}
catch (DbUpdateException) { failed = true; }
payment.ChangeTracker.Clear();
await CheckWallet(freelancer, 396_895m, 100);
Check(failed && await payment.Transactions.CountAsync() == count &&
    !await payment.ContractFunds.AnyAsync(x => x.ContractId == drainedContract),
    "Lỗi Outbox rollback ví, sổ giao dịch và khoản giữ tiền.");

using var contractConnection = new SqliteConnection("Data Source=:memory:");
await contractConnection.OpenAsync();
using var contracts = new ContractDbContext(new DbContextOptionsBuilder<ContractDbContext>()
    .UseSqlite(contractConnection).Options);
await contracts.Database.EnsureCreatedAsync();
var row = new ContractEntity { Id = contractId, ApplicationId = Guid.NewGuid(),
    EmployerId = employer, FreelancerId = freelancer, Status = ContractStatus.Active, DepositAmount = 30_000,
    Milestones = [new Milestone { Id = milestoneId, Amount = 300_000, Order = 1 }] };
contracts.Contracts.Add(row);
await contracts.SaveChangesAsync();
contracts.ChangeTracker.Clear();
var consumer = new ContractFinancialEvents(contracts);
var funded = new ContractFinancialEvent(FundEventKind.EscrowFunded, contractId, employer, freelancer, milestoneId, 300_000m);
var held = new ContractFinancialEvent(FundEventKind.DepositHeld, contractId, employer, freelancer, contractId, 30_000m);
await consumer.ApplyAsync(held, ct);
await consumer.ApplyAsync(funded, ct);
await consumer.ApplyAsync(funded, ct);
var synced = await contracts.Contracts.Include(x => x.Milestones).SingleAsync();
Check(synced.PaymentDepositConfirmed && synced.Milestones.Single().PaymentEscrowConfirmed &&
    await contracts.FinancialReceipts.CountAsync() == 2,
    "Contract nhận cọc trước ký quỹ, cập nhật trạng thái và chống nhận trùng.");
synced.Milestones.Single().Status = MilestoneStatus.Approved;
await contracts.SaveChangesAsync();
var paid = new ContractFinancialEvent(FundEventKind.PaymentCompleted, contractId, employer, freelancer, milestoneId, 300_000m, 22_500m);
await consumer.ApplyAsync(paid, ct);
await consumer.ApplyAsync(paid, ct);
Check(synced.Status == ContractStatus.Completed && synced.Milestones.Single().Status == MilestoneStatus.Released &&
    await contracts.OutboxMessages.CountAsync(x => x.EventType == nameof(FundEventKind.ContractCompleted)) == 1,
    "Contract chỉ hoàn thành sau xác nhận Payment và phát kết quả một lần.");

var overdue = ForAutoApproval();
var disputed = ForAutoApproval();
disputed.InDispute = true;
var noDeposit = ForAutoApproval();
noDeposit.PaymentDepositConfirmed = false;
contracts.Contracts.AddRange(overdue, disputed, noDeposit);
await contracts.SaveChangesAsync();
contracts.ChangeTracker.Clear();
using var provider = new ServiceCollection().AddLogging()
    .AddDbContext<ContractDbContext>(o => o.UseSqlite(contractConnection))
    .Configure<ContractPolicyOptions>(p => p.AutoApproveDays = 7)
    .BuildServiceProvider();
var scheduler = ActivatorUtilities.CreateInstance<ContractLifecycleService>(provider);
await scheduler.ScanAsync(ct);
await scheduler.ScanAsync(ct);
var changed = await contracts.Milestones.Where(x => x.ContractId != contractId).ToListAsync();
Check(changed.Single(x => x.ContractId == overdue.Id) is { Status: MilestoneStatus.Approved, AutoApproved: true } &&
    changed.Where(x => x.ContractId != overdue.Id).All(x => x.Status == MilestoneStatus.Submitted) &&
    await contracts.OutboxMessages.CountAsync(x => x.EventType == "MilestoneApproved") == 1,
    "Tự nghiệm thu đúng một lần và bỏ qua milestone đang tranh chấp hoặc chưa có cọc đã xác nhận.");

using var unavailable = new HttpClient(new SlowDependency())
    { BaseAddress = new Uri("http://localhost:1/"), Timeout = TimeSpan.FromMilliseconds(20) };
var context = new DefaultHttpContext();
context.Request.Headers.Authorization = "Bearer qa-test-token";
context.User = new ClaimsPrincipal(new ClaimsIdentity(
    [new Claim("sub", employer.ToString()), new Claim("role", "Employer")], "test"));
var action = new ActionContext(context, new RouteData(), new ActionDescriptor());
var result = new ResourceExecutingContext(action, [], []);
var account = new ActiveContractAccount(unavailable, new ConfigurationBuilder().Build());
await account.OnResourceExecutionAsync(result, () => throw new InvalidOperationException("Đã gọi nghiệp vụ sau timeout."));
Check(result.Result is ObjectResult { StatusCode: 503 } && context.Response.Headers.RetryAfter == "10",
    "Identity timeout trả 503 và Retry-After trước khi đi vào nghiệp vụ Contract.");

context = new DefaultHttpContext();
context.Request.Headers.Authorization = "Bearer qa-test-token";
var escrowApi = new EscrowController(new ContractFundingClient(unavailable), service)
    { ControllerContext = new ControllerContext { HttpContext = context } };
var unavailableFunding = await escrowApi.Fund(contractId, milestoneId, "timeout-test", ct);
Check(unavailableFunding is ObjectResult { StatusCode: 503 } && context.Response.Headers.RetryAfter == "5" &&
    !await payment.FundingRequests.AnyAsync(x => x.Key == "timeout-test"),
    "Contract timeout trả 503 và Retry-After, chưa thể ghi yêu cầu giữ tiền.");

var smtpAddress = new TcpListener(IPAddress.Loopback, 0);
smtpAddress.Start();
var smtpPort = ((IPEndPoint)smtpAddress.LocalEndpoint).Port;
smtpAddress.Stop();
var mailDatabase = $"Data Source=finance-mail-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
using var mailKeeper = new SqliteConnection(mailDatabase);
await mailKeeper.OpenAsync();
using var mail = new ServiceCollection().AddLogging()
    .AddDbContext<NotificationDbContext>(o => o.UseSqlite(mailDatabase))
    .Configure<SmtpOptions>(o => { o.Host = "127.0.0.1"; o.Port = smtpPort; o.EnableSsl = false; })
    .AddSingleton<IIdentityEmailClient, MailRecipient>()
    .AddSingleton<IEmailSender, SmtpEmailSender>()
    .BuildServiceProvider();
using (var scope = mail.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
    await db.Database.EnsureCreatedAsync();
    db.Notifications.AddRange(
        new Notification.Api.Data.Notification { UserId = freelancer, DeliveryStatus = "Sent", EmailStatus = "Pending" },
        new Notification.Api.Data.Notification { UserId = employer, DeliveryStatus = "Sent", EmailStatus = "Pending", EmailAttempts = 4 });
    await db.SaveChangesAsync();
}
var mailWorkerType = typeof(NotificationDbContext).Assembly.GetType("Notification.Api.Services.BusinessEmailWorker", throwOnError: true)!;
using var worker = (BackgroundService)ActivatorUtilities.CreateInstance(mail, mailWorkerType);
var deliver = mailWorkerType.GetMethod("DeliverAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
await (Task)deliver.Invoke(worker, [ct])!;
using (var scope = mail.CreateScope())
{
    var deliveries = await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Notifications.AsNoTracking().ToListAsync();
    Check(deliveries.Single(x => x.UserId == freelancer) is { EmailStatus: "Pending", EmailAttempts: 1, EmailNextAttemptAt: not null },
        "SMTP không khả dụng: tiếp tục chờ và lên lịch retry.");
    Check(deliveries.Single(x => x.UserId == employer) is { EmailStatus: "Failed", EmailAttempts: 5 } &&
        deliveries.All(x => x.DeliveryStatus == "Sent"),
        "SMTP lỗi quá giới hạn: ghi Failed và giữ thông báo trong ứng dụng.");
}

ContractEntity ForAutoApproval() => new()
{
    ApplicationId = Guid.NewGuid(), EmployerId = employer, FreelancerId = freelancer,
    Status = ContractStatus.Active, DepositHeld = true, PaymentDepositConfirmed = true, FeeRate = .075m,
    Milestones = [new Milestone
        { Order = 1, Amount = 100m, Status = MilestoneStatus.Submitted, PaymentEscrowConfirmed = true,
          SubmittedAt = DateTime.UtcNow.AddDays(-8) }]
};

await OpenDisputeChecks.RunAsync();

async Task CheckWallet(Guid userId, decimal balance, decimal locked)
{
    var wallet = await payment.Wallets.AsNoTracking().SingleAsync(x => x.UserId == userId);
    if (wallet.Balance != balance || wallet.LockedBalance != locked)
        throw new InvalidOperationException($"Số dư thực tế {wallet.Balance}/{wallet.LockedBalance}, dự kiến {balance}/{locked}.");
}

static void Check(bool passed, string name)
{
    if (!passed) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
}

static async Task Reject(Func<Task> act)
{
    try { await act(); }
    catch (FundingConflict) { return; }
    throw new InvalidOperationException("Yêu cầu phải được từ chối.");
}

// SQLite chỉ kiểm tra luồng và transaction. SQL Server app lock cần kiểm thử riêng.
sealed class SqlServerLockInterceptor : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal)
            ? new(InterceptionResult<int>.SuppressWithResult(0))
            : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
}

sealed class SqlitePayment(DbContextOptions<PaymentDbContext> options) : PaymentDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        b.Entity<TopUpPayment>().ToTable(t => t.HasCheckConstraint("CK_TopUpPayments_Status",
            "([Status] = 'Pending' AND [CompletedAt] IS NULL) OR ([Status] IN ('SUCCESS', 'FAILED') AND [CompletedAt] IS NOT NULL)"));
    }
}

sealed class SlowDependency : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException();
    }
}

sealed class MailRecipient : IIdentityEmailClient
{
    public Task<string?> GetEmailAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>("qa@example.test");
    public Task<Guid[]> GetAdminIdsAsync(CancellationToken ct) => Task.FromResult(Array.Empty<Guid>());
}
