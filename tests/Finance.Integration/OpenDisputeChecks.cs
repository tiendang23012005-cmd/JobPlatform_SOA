using System.Security.Claims;
using Contract.Api.Controllers;
using Contract.Api.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Contracts;

internal static class OpenDisputeChecks
{
    public static async Task RunAsync()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new ContractDbContext(new DbContextOptionsBuilder<ContractDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var owner = Guid.NewGuid();
        var active = Contract(owner, ContractStatus.Active);
        var draft = Contract(owner, ContractStatus.Draft);
        db.Contracts.AddRange(active, draft);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers();
        using var provider = services.BuildServiceProvider();
        var valid = new OpenCaseRequest(active.Id, CaseKind.Dispute, active.Milestones[0].Id,
            "Tiến độ", "Đề nghị xem xét tiến độ.", "Mô tả QA", " https://example.test/chung-cu ", false, null);

        Task<IActionResult> Open(OpenCaseRequest request, Guid? actor = null)
        {
            var http = new DefaultHttpContext { RequestServices = provider, TraceIdentifier = "dispute-test" };
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("sub", (actor ?? owner).ToString()), new Claim("role", "Employer")], "test"));
            var controller = new DisputesController(db) { ControllerContext = new ControllerContext { HttpContext = http } };
            return controller.Open(request, CancellationToken.None);
        }

        foreach (var invalid in new[] { "khong-phai-url", "ftp://example.test/tep", "https://", "https://example.test/chung cu",
                     "https://example.test/" + new string('a', OpenCaseRules.MaxEvidenceUrlLength) })
            Invalid(await Open(valid with { EvidenceUrl = invalid }), "evidenceUrl");
        Check(OpenCaseRules.EvidenceUrlError(null) is null && OpenCaseRules.EvidenceUrlError(" ") is null,
            "URL sai bị từ chối theo trường. Bằng chứng được phép để trống.");

        Invalid(await Open(valid with { Reason = " " }), "reason");
        Invalid(await Open(valid with { Reason = new string('a', OpenCaseRules.MaxReasonLength + 1) }), "reason");
        Invalid(await Open(valid with { Description = new string('a', OpenCaseRules.MaxDescriptionLength + 1) }), "description");
        Invalid(await Open(valid with { Category = "" }), "category");
        Invalid(await Open(valid with { Kind = null }), "kind");
        Invalid(await Open(valid with { Kind = (CaseKind)999 }), "kind");
        Invalid(await Open(valid with { ContractId = Guid.Empty }), "contractId");
        Invalid(await Open(valid with { MilestoneId = Guid.Empty }), "milestoneId");
        Invalid(await Open(valid with { MilestoneId = draft.Milestones[0].Id }), "milestoneId");
        Check(await db.Cases.CountAsync() == 0 && await db.OutboxMessages.CountAsync() == 0,
            "Dữ liệu thiếu, quá dài, sai enum hoặc sai milestone trả 400 có trường lỗi và không ghi dữ liệu.");

        Check(await Open(valid, Guid.NewGuid()) is NotFoundObjectResult &&
            await Open(valid with { ContractId = draft.Id, MilestoneId = draft.Milestones[0].Id }) is ConflictObjectResult,
            "Người ngoài hợp đồng nhận 404. Hợp đồng Draft nhận 409.");

        var created = await Open(valid);
        var item = await db.Cases.Include(x => x.Entries).SingleAsync();
        var contract = await db.Contracts.Include(x => x.Milestones).SingleAsync(x => x.Id == active.Id);
        Check(created is CreatedAtActionResult && item.Phase == CasePhase.HoldPending &&
            item.Entries.Single().EvidenceUrl == "https://example.test/chung-cu" &&
            contract.InDispute && contract.Milestones.Single().Status == MilestoneStatus.Pending &&
            await db.OutboxMessages.CountAsync() == 2,
            "Mở tranh chấp hợp lệ khi milestone chưa ký quỹ. Hồ sơ, URL đã chuẩn hóa và Outbox cùng được lưu.");

        Check(await Open(valid) is ConflictObjectResult && await db.Cases.CountAsync() == 1 &&
            await db.OutboxMessages.CountAsync() == 2, "Mở lại hồ sơ khi đang xử lý trả 409 và không ghi trùng.");
    }

    private static ContractEntity Contract(Guid owner, ContractStatus status) => new()
    {
        ApplicationId = Guid.NewGuid(),
        EmployerId = owner,
        FreelancerId = Guid.NewGuid(),
        Status = status,
        Milestones = [new Milestone { Amount = 1000, Order = 1 }]
    };

    private static void Invalid(IActionResult result, string field)
    {
        if (result is not ObjectResult { StatusCode: 400, Value: ValidationProblemDetails details } ||
            !details.Errors.TryGetValue(field, out var messages) || messages.Length == 0)
            throw new InvalidOperationException($"Thiếu lỗi validation cho trường {field}.");
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {message}");
    }
}
