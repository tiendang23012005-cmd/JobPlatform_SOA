using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using Identity.Api.Data;
using Identity.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Contracts.Constants;
using Shared.Contracts.Events;
using Shared.Contracts.Profiles;
using Shared.Infrastructure.Ai;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.Outbox;

namespace Identity.Api.Controllers;

[ApiController]
[Route("api/v1/cv")]
[Authorize(Policy = Policies.FreelancerOnly)]
[Authorize(Policy = Policies.VerifiedUser)]
[RequestSizeLimit(48 * 1024)]
public sealed class CvFeedbackController(IdentityDbContext db, CvFeedback feedback, CvAiQuota quota,
    CvJobClient jobs, IOptions<CvAiOptions> options) : ControllerBase
{
    [HttpPost("review")]
    [ProducesResponseType<CvReviewResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Review(CvReviewRequest request, CancellationToken ct)
    {
        if (request.JobId == Guid.Empty) return BadRequest(new { error = "Mã tin tuyển dụng không hợp lệ." });
        var (profile, failure) = await ProfileAsync(ct);
        if (failure is not null) return failure;

        CvJobSummary? job = null;
        if (request.JobId is Guid jobId)
        {
            if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var bearer) ||
                string.IsNullOrWhiteSpace(bearer.Parameter)) return Unauthorized();
            try { job = await jobs.GetAsync(jobId, bearer.Parameter, ct); }
            catch (CvJobUnavailableException) { return Unavailable("Chưa thể lấy tin tuyển dụng để đối chiếu. Thử lại sau."); }
            if (job is null) return NotFound(new { error = "Tin tuyển dụng không khả dụng." });
        }

        var user = profile!;
        var (experience, education) = await ProfileData.LoadAsync(db, user.UserId, ct);
        var reservation = quota.Reserve(user.UserId, chat: false);
        if (reservation.Request is null) return QuotaFailure(reservation);
        using var lease = reservation.Request;
        try
        {
            var result = await feedback.ReviewAsync(user.Bio, user.Skills, experience, education.Count, job, reservation.Remaining, ct);
            ct.ThrowIfCancellationRequested();
            db.AddOutbox(new CvReviewedEvent(user.UserId, job?.Id, result.Mode) { CorrelationId = HttpContext.TraceIdentifier });
            await db.SaveChangesAsync(ct);
            return Ok(result);
        }
        catch (AiUnavailableException) { return AiUnavailable(); }
        catch (DbUpdateException) { return Unavailable("Chưa ghi nhận được lần đánh giá CV. Thử lại sau."); }
    }

    [HttpPost("chat")]
    [ProducesResponseType<CvChatResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Chat(CvChatRequest request, CancellationToken ct)
    {
        var question = request.Question?.Trim();
        if (string.IsNullOrWhiteSpace(question) || request.Question!.Length > CvChatLimits.QuestionLength)
            return BadRequest(new { error = $"Nhập câu hỏi từ 1 đến {CvChatLimits.QuestionLength} ký tự." });
        var history = request.History ?? [];
        if (!ValidHistory(history))
            return BadRequest(new { error = "Lịch sử trò chuyện vượt giới hạn hoặc sai định dạng. Hãy xóa cuộc trò chuyện rồi thử lại." });

        var (profile, failure) = await ProfileAsync(ct);
        if (failure is not null) return failure;
        var user = profile!;
        var (experience, education) = await ProfileData.LoadAsync(db, user.UserId, ct);
        var reservation = quota.Reserve(user.UserId, chat: true);
        if (reservation.Request is null) return QuotaFailure(reservation);
        using var lease = reservation.Request;
        try
        {
            var fixture = feedback.Mode == "Mock" && options.Value.MockFaultUserId == user.UserId ? question switch
            {
                "qa-f2:invalid-json" => "cv-mock-invalid",
                "qa-f2:timeout" => "cv-mock-timeout",
                _ => null
            } : null;
            return Ok(await feedback.ChatAsync(user.Bio, user.Skills, experience, education.Count, question, history,
                fixture, reservation.Remaining, ct));
        }
        catch (AiUnavailableException) { return AiUnavailable(); }
    }

    private async Task<(OwnProfile?, IActionResult?)> ProfileAsync(CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue("sub"), out var id) || id == Guid.Empty)
            return (null, Unauthorized());
        var account = await db.Users.AsNoTracking().Where(u => u.Id == id)
            .Select(u => new { u.Role, u.Status, u.IsVerified, HasProfile = u.Profile != null,
                Bio = u.Profile == null ? null : u.Profile.Bio, Skills = u.Profile == null ? null : u.Profile.Skills })
            .SingleOrDefaultAsync(ct);
        if (account is not { Role: Roles.Freelancer, Status: UserStatus.Active, IsVerified: true })
            return (null, StatusCode(StatusCodes.Status403Forbidden, new { error = "Tính năng dành cho Freelancer đã xác minh và đang hoạt động." }));
        if (!account.HasProfile)
            return (null, Conflict(new { error = "Hãy tạo và lưu hồ sơ trước khi sử dụng trợ lý CV." }));
        return (new(id, account.Bio, account.Skills), null);
    }

    private static bool ValidHistory(IReadOnlyList<CvChatMessage> history)
    {
        if (history.Count > CvChatLimits.HistoryCount || history.Count % 2 != 0) return false;
        var total = 0;
        for (var index = 0; index < history.Count; index++)
        {
            var message = history[index];
            if (message is null || message.Role != (index % 2 == 0 ? "user" : "assistant") ||
                string.IsNullOrWhiteSpace(message.Text) || message.Text.Length > CvChatLimits.MessageLength)
                return false;
            total += message.Text.Length;
        }
        return total <= CvChatLimits.HistoryLength;
    }

    private IActionResult QuotaFailure(CvAiQuota.Reservation reservation)
    {
        if (reservation.RetryAfter == 0)
            return Conflict(new { error = "Một yêu cầu cùng loại đang xử lý. Vui lòng chờ." });
        Response.Headers.RetryAfter = reservation.RetryAfter.ToString(CultureInfo.InvariantCulture);
        return StatusCode(StatusCodes.Status429TooManyRequests, new { error = "Bạn đã hết lượt AI cho hôm nay. Hạn mức được cấp lại lúc 07:00 giờ Việt Nam.", remaining = 0 });
    }

    private IActionResult AiUnavailable() => Unavailable("Trợ lý CV tạm thời không khả dụng. Bạn có thể thử lại sau.");

    private IActionResult Unavailable(string message) => StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = message });

    private sealed record OwnProfile(Guid UserId, string? Bio, string? Skills);
}
