using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Identity.Api.Controllers;
using Identity.Api.Data;
using Identity.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Contracts.Profiles;
using Shared.Infrastructure.Ai;

internal static class CvReviewerChecks
{
    public static async Task RunAsync()
    {
        var ct = CancellationToken.None;
        var mock = new CvFeedback(new MockAiClient());
        var job = new CvJobSummary(Guid.NewGuid(), "Lập trình API", ["c#", "Docker"], "Phát triển REST API.");
        var exp = new ExperienceDto
        {
            StartDate = "2024-01", IsCurrent = true,
            Description = "Dùng C# xây chức năng quản lý yêu cầu. Thời gian phản hồi đo được là 180 ms trong thử nghiệm nội bộ."
        };
        var bio = "Lập trình viên Backend xây dựng API và kiểm thử tích hợp cho hệ thống quản lý yêu cầu.";
        var full = await mock.ReviewAsync(bio, "C#, SQL Server, REST", [exp], 1, job, 1, ct);
        var empty = await mock.ReviewAsync(null, null, [], 0, null, 1, ct);
        var repeated = await mock.ReviewAsync(bio, "C#, SQL Server, REST", [exp], 1, job, 1, ct);
        Check(full.OverallScore is > 0 and <= 100 && empty.OverallScore == 0 && empty.MissingInformation.Count == 4 &&
            full.Suggestions.SequenceEqual(repeated.Suggestions) && full.OverallScore == repeated.OverallScore,
            "Điểm xác định theo hồ sơ, phân biệt hồ sơ đầy đủ và hồ sơ còn thiếu.");
        Check(full.JobComparison?.JobId == job.Id && full.JobComparison.MatchedSkills.SequenceEqual(["c#"]) &&
            full.JobComparison.MissingSkills.SequenceEqual(["Docker"]) &&
            full.JobComparison.RelevantStrengths.Any(item => item.Contains("kinh nghiệm")) &&
            !string.Join(" ", full.Suggestions).Contains("180"),
            "Đối chiếu kỹ năng theo dữ liệu thật, gợi ý không tự tạo số liệu.");
        var chat = await mock.ChatAsync(bio, "C#", [exp], 1, "Cho ví dụ cụ thể hơn",
            [new("user", "Cải thiện phần giới thiệu"), new("assistant", "Gợi ý ngắn")], null, 1, ct);
        Check(chat.Answer.Contains("Mẫu giới thiệu") && chat.Answer.Contains("[dự án đã làm]") && chat.Mode == "Mock",
            "Mock Chat sử dụng chủ đề câu hỏi trước và đưa mẫu với chỗ trống để người dùng tự điền.");

        foreach (var raw in new[] { "{", "{\"actions\":[\"unknown\"]}", "{\"actions\":[\"intro\",\"intro\"]}", "{\"actions\":[\"intro\"],\"score\":101}" })
        {
            try { CvFeedback.ValidateActions(raw, new Dictionary<string, string> { ["intro"] = "Tư vấn" }); }
            catch (AiUnavailableException) { continue; }
            throw new InvalidOperationException("Chấp nhận JSON AI sai.");
        }
        Console.WriteLine("PASS Từ chối JSON AI lỗi, mã lạ, mã lặp và trường dư.");

        var quotaOptions = Options.Create(new CvAiOptions { ReviewsPerDay = 2, ChatsPerDay = 1 });
        var clock = new TestClock(new(2026, 12, 16, 23, 59, 50, TimeSpan.Zero));
        var quota = new CvAiQuota(clock, quotaOptions);
        var userId = Guid.NewGuid();
        var parallel = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => quota.Reserve(userId, false))));
        Check(parallel.Count(item => item.Request is not null) == 1, "Request Review song song nhận đúng một lượt đang xử lý.");
        parallel.Single(item => item.Request is not null).Request!.Dispose();
        quota.Reserve(userId, false).Request!.Dispose();
        Check(quota.Reserve(userId, false).RetryAfter == 10 && quota.Reserve(Guid.NewGuid(), false).Request is not null &&
            quota.Reserve(userId, true).Request is not null, "Quota tách theo JWT UserId/tác vụ và trả Retry-After đến hết ngày UTC.");
        clock.Now = clock.Now.AddSeconds(10);
        Check(quota.Reserve(userId, false).Request is not null, "Quota tự cấp lại sang ngày UTC tiếp theo.");

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new IdentityDbContext(new DbContextOptionsBuilder<IdentityDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new User
        {
            Id = userId, Email = "f2@example.test", Role = "Freelancer", Status = UserStatus.Active, IsVerified = true,
            Profile = new Profile { UserId = userId, FullName = "Hồ sơ tổng hợp", Bio = bio, Skills = "C#", RawCvText = "raw-cv-private" }
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        using var http = new HttpClient(new SummaryStub(job)) { BaseAddress = new("http://job.example.test/") };
        var options = Options.Create(new CvAiOptions());
        var apiQuota = new CvAiQuota(TimeProvider.System, options);
        CvFeedbackController Controller(CvFeedback service, Guid id)
        {
            var context = new DefaultHttpContext { TraceIdentifier = "f2-test-correlation" };
            context.Request.Headers.Authorization = "Bearer fixture-token";
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", id.ToString())], "fixture"));
            return new CvFeedbackController(db, service, apiQuota, new CvJobClient(http), options)
            {
                ControllerContext = new ControllerContext { HttpContext = context }
            };
        }
        var controller = Controller(mock, userId);
        var ok = await controller.Review(new(job.Id), ct) as OkObjectResult;
        var evt = await db.OutboxMessages.SingleAsync();
        using var payload = JsonDocument.Parse(evt.Payload);
        Check(ok?.Value is CvReviewResult result && result.JobComparison?.JobId == job.Id && evt.EventType == "CvReviewed" &&
            payload.RootElement.GetProperty("SchemaVersion").GetInt32() == 1 &&
            payload.RootElement.GetProperty("EventId").GetGuid() == evt.Id &&
            payload.RootElement.GetProperty("CorrelationId").GetString() == "f2-test-correlation" &&
            payload.RootElement.GetProperty("UserId").GetGuid() == userId && !evt.Payload.Contains("raw-cv-private"),
            "Review dùng Job Summary và ghi Outbox CvReviewed kèm EventId, CorrelationId, SchemaVersion.");
        var bad = Controller(new CvFeedback(new InvalidAi()), userId);
        Check(await bad.Review(new(null), ct) is ObjectResult { StatusCode: 503 } &&
            await db.OutboxMessages.CountAsync() == 1, "AI lỗi trả 503 và không ghi event Review thành công.");
        Check(await Controller(mock, Guid.NewGuid()).Review(new(null), ct) is ObjectResult { StatusCode: 403 } &&
            (await db.Profiles.SingleAsync()).Bio == bio, "Không đọc hồ sơ của tài khoản khác và không sửa hồ sơ.");
        Check(await controller.Chat(new("  ", []), ct) is BadRequestObjectResult &&
            await controller.Chat(new("Cải thiện CV", [new("assistant", "Sai thứ tự")]), ct) is BadRequestObjectResult,
            "Kiểm tra câu hỏi rỗng và lịch sử chat sai định dạng.");
        Check(await controller.Review(new(Guid.NewGuid()), ct) is ObjectResult { StatusCode: 503 } &&
            await db.OutboxMessages.CountAsync() == 1, "Job Summary trả mã không khớp bị từ chối.");
    }

    private static void Check(bool passed, string label)
    {
        if (!passed) throw new InvalidOperationException(label);
        Console.WriteLine($"PASS {label}");
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class InvalidAi : IAiClient
    {
        public Task<string> GenerateJsonAsync(string kind, string instruction, string content, CancellationToken ct) =>
            Task.FromResult("{");
    }

    private sealed class SummaryStub(CvJobSummary job) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.Authorization?.Parameter != "fixture-token") throw new InvalidOperationException("Thiếu JWT gốc.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(job) });
        }
    }
}
