using System.Globalization;
using System.Net.Http;
using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Polly.CircuitBreaker;
using Polly.Timeout;

using Job.Api.Data;
using Job.Api.Dtos;
using Job.Api.Enums;
using Job.Api.Services;

using Shared.Contracts.Constants;
using Shared.Contracts.Events;
using Shared.Contracts.Profiles;

using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.Outbox;

using JobEntity = Job.Api.Entities.Job;

namespace Job.Api.Controllers;

[ApiController]
[Route("api/v1/jobs")]
[Authorize]
public class JobsController(
    JobDbContext db,
    IdentityClient identity,
    ILogger<JobsController> logger) : ControllerBase
{
    private Guid CurrentUserId =>
        Guid.Parse(User.FindFirstValue("sub")!);

    // =========================================================
    // 1. EMPLOYER ĐĂNG TIN TUYỂN DỤNG
    // =========================================================

    [HttpPost]
    [Authorize(Policy = Policies.EmployerOnly)]
    [Authorize(Policy = Policies.VerifiedUser)]
    public async Task<IActionResult> Create(
        CreateJobRequest request,
        CancellationToken ct)
    {
        if (request.BudgetMin > request.BudgetMax)
        {
            return BadRequest(new
            {
                error = "Ngân sách tối thiểu không được lớn hơn ngân sách tối đa."
            });
        }

        if (!await identity.IsActiveAsync(
            Request.Headers["Authorization"].ToString(), ct))
        {
            return StatusCode(403, new
            {
                error = "Tài khoản không còn hoạt động."
            });
        }

        var job = new JobEntity
        {
            EmployerId = CurrentUserId,
            Title = request.Title.Trim(),
            Description = request.Description.Trim(),
            Skills = request.Skills.Trim(),
            BudgetMin = request.BudgetMin,
            BudgetMax = request.BudgetMax,
            RequiredExperienceYears =
                request.RequiredExperienceYears,
            Status = JobStatus.Pending
        };

        db.Jobs.Add(job);
        await db.SaveChangesAsync(ct);

        return CreatedAtAction(
            nameof(GetById),
            new { id = job.Id },
            ToResponse(job));
    }

    // =========================================================
    // 2. EMPLOYER CHỈNH SỬA TIN
    // =========================================================

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.EmployerOnly)]
    [Authorize(Policy = Policies.VerifiedUser)]
    public async Task<IActionResult> Update(
        Guid id,
        UpdateJobRequest request,
        CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync(
            new object[] { id }, ct);

        if (job is null)
        {
            return NotFound(new
            {
                error = "Không tìm thấy tin tuyển dụng."
            });
        }

        if (job.EmployerId != CurrentUserId)
            return Forbid();

        if (job.Status == JobStatus.Closed)
        {
            return BadRequest(new
            {
                error = "Không thể chỉnh sửa tin đã đóng."
            });
        }

        if (request.BudgetMin > request.BudgetMax)
        {
            return BadRequest(new
            {
                error = "Ngân sách không hợp lệ."
            });
        }

        if (!await identity.IsActiveAsync(
            Request.Headers["Authorization"].ToString(), ct))
        {
            return StatusCode(403, new
            {
                error = "Tài khoản không còn hoạt động."
            });
        }

        job.Title = request.Title.Trim();
        job.Description = request.Description.Trim();
        job.Skills = request.Skills.Trim();
        job.BudgetMin = request.BudgetMin;
        job.BudgetMax = request.BudgetMax;

        job.RequiredExperienceYears =
            request.RequiredExperienceYears;

        // Tin chỉnh sửa phải được xét duyệt lại.
        job.Status = JobStatus.Pending;
        job.RejectionReason = null;
        job.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        return Ok(ToResponse(job));
    }

    // =========================================================
    // 3. EMPLOYER ĐÓNG TIN
    // =========================================================

    [HttpPut("{id:guid}/close")]
    [Authorize(Policy = Policies.EmployerOnly)]
    public async Task<IActionResult> Close(
        Guid id,
        CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync(
            new object[] { id }, ct);

        if (job is null)
        {
            return NotFound(new
            {
                error = "Không tìm thấy tin tuyển dụng."
            });
        }

        if (job.EmployerId != CurrentUserId)
            return Forbid();

        if (!await identity.IsActiveAsync(
            Request.Headers["Authorization"].ToString(), ct))
        {
            return StatusCode(403, new
            {
                error = "Tài khoản không còn hoạt động."
            });
        }

        if (job.Status == JobStatus.Closed)
            return Ok(ToResponse(job));

        job.Status = JobStatus.Closed;
        job.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        return Ok(ToResponse(job));
    }

    // =========================================================
    // 4. EMPLOYER XEM CÁC TIN CỦA MÌNH
    // =========================================================

    [HttpGet("mine")]
    [Authorize(Policy = Policies.EmployerOnly)]
    public async Task<IActionResult> Mine(
        CancellationToken ct)
    {
        var jobs = await db.Jobs
            .AsNoTracking()
            .Where(x => x.EmployerId == CurrentUserId)
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(ct);

        return Ok(jobs.Select(ToResponse));
    }

    // =========================================================
    // 5. TÌM KIẾM, LỌC, PHÂN TRANG VÀ XẾP HẠNG
    // =========================================================

    [HttpGet]
    [Authorize(Policy = Policies.VerifiedUser)]
    public async Task<IActionResult> Search(
        [FromQuery] JobSearchRequest request,
        CancellationToken ct)
    {
        // -----------------------------------------------------
        // 5.1. Kiểm tra dữ liệu đầu vào
        // -----------------------------------------------------

        if (request.MinBudget < 0 ||
            request.MaxBudget < 0 ||
            request.MinBudget > request.MaxBudget)
        {
            return BadRequest(new
            {
                error = "Khoảng ngân sách không hợp lệ."
            });
        }

        var sort = string.IsNullOrWhiteSpace(request.Sort)
            ? "newest"
            : request.Sort.Trim().ToLowerInvariant();

        if (sort != "newest" && sort != "match")
        {
            return BadRequest(new
            {
                error = "Sort chỉ chấp nhận newest hoặc match."
            });
        }

        // -----------------------------------------------------
        // 5.2. Chỉ Freelancer được sử dụng match
        // -----------------------------------------------------

        if (sort == "match" &&
            !User.IsInRole(Roles.Freelancer))
        {
            return Forbid();
        }

        // -----------------------------------------------------
        // 5.3. Truy vấn các tin đã được duyệt
        // -----------------------------------------------------

        IQueryable<JobEntity> query = db.Jobs
            .AsNoTracking()
            .Where(x => x.Status == JobStatus.Approved);

        if (!string.IsNullOrWhiteSpace(request.Keyword))
        {
            var keyword = request.Keyword.Trim();

            query = query.Where(x =>
                x.Title.Contains(keyword) ||
                x.Description.Contains(keyword));
        }

        if (!string.IsNullOrWhiteSpace(request.Skills))
        {
            var skills = request.Skills.Trim();

            query = query.Where(x =>
                x.Skills.Contains(skills));
        }

        if (request.MinBudget.HasValue)
        {
            query = query.Where(x =>
                x.BudgetMax >= request.MinBudget.Value);
        }

        if (request.MaxBudget.HasValue)
        {
            query = query.Where(x =>
                x.BudgetMin <= request.MaxBudget.Value);
        }

        var totalCount = await query.CountAsync(ct);

        var offset = (long)(request.Page - 1)
                     * request.PageSize;

        if (offset > int.MaxValue)
        {
            return BadRequest(new
            {
                error = "Số trang vượt quá giới hạn."
            });
        }

        // -----------------------------------------------------
        // 5.4. Chế độ tìm kiếm thông thường
        // -----------------------------------------------------

        if (sort == "newest")
        {
            return await GetNewestResults(
                query,
                request,
                totalCount,
                null,
                ct);
        }

        // -----------------------------------------------------
        // 5.5. Lấy hồ sơ Freelancer từ Identity Service
        // -----------------------------------------------------

        ApplicantProfileResponse? profile;

        try
        {
            profile = await identity.GetApplicantProfileAsync(
                CurrentUserId, ct);
        }
        catch (Exception ex) when (
            ex is HttpRequestException ||
            ex is TimeoutRejectedException ||
            ex is BrokenCircuitException ||
            ex is InvalidOperationException)
        {
            // Không được để Identity Service gặp sự cố
            // làm hỏng chức năng tìm kiếm việc làm.

            logger.LogWarning(
                ex,
                "Không thể lấy hồ sơ Freelancer {UserId} từ Identity Service. Chuyển sang sắp xếp mới nhất.",
                CurrentUserId);

            return await GetNewestResults(
                query,
                request,
                totalCount,
                "Không thể tải hồ sơ của bạn. Hệ thống tạm thời hiển thị việc làm mới nhất.",
                ct);
        }

        if (profile is null)
        {
            return await GetNewestResults(
                query,
                request,
                totalCount,
                "Bạn chưa có hồ sơ Freelancer. Hãy hoàn thiện hồ sơ để sử dụng tính năng gợi ý việc làm.",
                ct);
        }

        // -----------------------------------------------------
        // 5.6. Chuẩn hóa và kiểm tra dữ liệu hồ sơ
        // -----------------------------------------------------

        var profileSkills = ProfileChecklist.SplitSkills(
            string.Join(",", profile.Skills ?? []));

        var validExperiences = GetValidExperiences(
            profile.Experiences ?? []);

        var hasUsableBudget =
            profile.DesiredBudgetMin.HasValue &&
            profile.DesiredBudgetMax.HasValue &&
            profile.DesiredBudgetMin.Value >= 0 &&
            profile.DesiredBudgetMax.Value >=
                profile.DesiredBudgetMin.Value;

        var hasUsableProfileData =
            profileSkills.Count > 0 ||
            validExperiences.Count > 0 ||
            hasUsableBudget;

        if (!hasUsableProfileData)
        {
            return await GetNewestResults(
                query,
                request,
                totalCount,
                "Hồ sơ chưa có kỹ năng, kinh nghiệm hợp lệ hoặc khoảng ngân sách mong muốn. Hãy cập nhật hồ sơ để nhận gợi ý phù hợp.",
                ct,
                profile.CompletionPercent);
        }

        // -----------------------------------------------------
        // 5.7. Lấy toàn bộ kết quả trước khi phân trang
        // -----------------------------------------------------

        var allJobs = await query.ToListAsync(ct);

        // -----------------------------------------------------
        // 5.8. Tính điểm phù hợp cho từng tin
        // -----------------------------------------------------

        var rankedJobs = allJobs
            .Select(job =>
            {
                var result = CalculateMatch(
                    job,
                    profile,
                    profileSkills,
                    validExperiences,
                    hasUsableBudget);

                return new RankedJob(job, result);
            })
            .OrderByDescending(x => x.Result.Score)
            .ThenByDescending(x => x.Job.CreatedAt)
            .ThenBy(x => x.Job.Id)
            .ToList();

        // -----------------------------------------------------
        // 5.9. Phân trang SAU KHI đã xếp hạng
        // -----------------------------------------------------

        var pageJobs = rankedJobs
            .Skip((int)offset)
            .Take(request.PageSize)
            .ToList();

        var response = new PagedResponse<JobResponse>
        {
            Items = pageJobs.Select(x =>
            {
                var item = ToResponse(x.Job);

                item.MatchScore =
                    Math.Round(x.Result.Score, 2);

                item.MatchedSkills =
                    x.Result.MatchedSkills;

                item.MissingSkills =
                    x.Result.MissingSkills;

                return item;
            }).ToList(),

            Page = request.Page,
            PageSize = request.PageSize,
            TotalCount = totalCount,

            MatchMode = true,
            ProfileCompletionPercent =
                profile.CompletionPercent,

            MatchMessage =
                "Việc làm được sắp xếp theo mức độ phù hợp với hồ sơ của bạn."
        };

        return Ok(response);
    }

    // =========================================================
    // 6. XEM CHI TIẾT TIN TUYỂN DỤNG
    // =========================================================

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(
        Guid id,
        CancellationToken ct)
    {
        var job = await db.Jobs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (job is null)
        {
            return NotFound(new
            {
                error = "Không tìm thấy tin tuyển dụng."
            });
        }

        var isAdmin = User.IsInRole(Roles.Admin);
        var isOwner = job.EmployerId == CurrentUserId;

        if (job.Status != JobStatus.Approved &&
            !isAdmin && !isOwner)
        {
            return NotFound(new
            {
                error = "Tin tuyển dụng không khả dụng."
            });
        }

        return Ok(ToResponse(job));
    }

    // =========================================================
    // 6B. TÓM TẮT TIN CHO AI / ĐỐI CHIẾU CV
    // =========================================================

    [HttpGet("{id:guid}/summary")]
    [Authorize(Policy = Policies.VerifiedUser)]
    public async Task<IActionResult> GetSummary(
        Guid id,
        CancellationToken ct)
    {
        var job = await db.Jobs
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (job is null ||
            (job.Status != JobStatus.Approved &&
             !User.IsInRole(Roles.Admin) &&
             job.EmployerId != CurrentUserId))
        {
            return NotFound(new
            {
                error = "Tin tuyển dụng không khả dụng."
            });
        }

        return Ok(new
        {
            job.Id,
            job.Title,

            Skills = ProfileChecklist.SplitSkills(
                job.Skills),

            job.BudgetMin,
            job.BudgetMax,
            job.RequiredExperienceYears,

            Description = job.Description.Length > 2000
                ? job.Description[..2000]
                : job.Description
        });
    }

    // =========================================================
    // 7. ADMIN XEM CÁC TIN CHỜ DUYỆT
    // =========================================================

    [HttpGet("pending")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Pending(
        CancellationToken ct)
    {
        var jobs = await db.Jobs
            .AsNoTracking()
            .Where(x => x.Status == JobStatus.Pending)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(ct);

        return Ok(jobs.Select(ToResponse));
    }

    // =========================================================
    // 8. ADMIN DUYỆT TIN
    // =========================================================

    [HttpPut("{id:guid}/approve")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Approve(
        Guid id,
        CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync(
            new object[] { id }, ct);

        if (job is null)
        {
            return NotFound(new
            {
                error = "Không tìm thấy tin tuyển dụng."
            });
        }

        if (job.Status != JobStatus.Pending)
        {
            return BadRequest(new
            {
                error = "Chỉ được duyệt tin đang chờ duyệt."
            });
        }

        job.Status = JobStatus.Approved;
        job.RejectionReason = null;
        job.UpdatedAt = DateTime.UtcNow;

        db.AddOutbox(new JobApprovedEvent(
            job.Id,
            job.EmployerId,
            job.Title));

        await db.SaveChangesAsync(ct);

        return Ok(ToResponse(job));
    }

    // =========================================================
    // 9. ADMIN TỪ CHỐI TIN
    // =========================================================

    [HttpPut("{id:guid}/reject")]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> Reject(
        Guid id,
        RejectJobRequest request,
        CancellationToken ct)
    {
        var job = await db.Jobs.FindAsync(
            new object[] { id }, ct);

        if (job is null)
        {
            return NotFound(new
            {
                error = "Không tìm thấy tin tuyển dụng."
            });
        }

        if (job.Status != JobStatus.Pending)
        {
            return BadRequest(new
            {
                error = "Chỉ được từ chối tin đang chờ duyệt."
            });
        }

        job.Status = JobStatus.Rejected;
        job.RejectionReason = request.Reason.Trim();
        job.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);

        return Ok(ToResponse(job));
    }

    // =========================================================
    // 10. LẤY KẾT QUẢ SẮP XẾP MỚI NHẤT
    // =========================================================

    private async Task<IActionResult> GetNewestResults(
        IQueryable<JobEntity> query,
        JobSearchRequest request,
        int totalCount,
        string? message,
        CancellationToken ct,
        int? completionPercent = null)
    {
        var offset = (int)(
            (long)(request.Page - 1) * request.PageSize);

        var jobs = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .Skip(offset)
            .Take(request.PageSize)
            .ToListAsync(ct);

        return Ok(new PagedResponse<JobResponse>
        {
            Items = jobs.Select(ToResponse).ToList(),
            Page = request.Page,
            PageSize = request.PageSize,
            TotalCount = totalCount,

            MatchMode = false,
            ProfileCompletionPercent = completionPercent,
            MatchMessage = message
        });
    }

    // =========================================================
    // 11. LỌC CÁC BẢN GHI KINH NGHIỆM HỢP LỆ
    // =========================================================

    private static List<ExperienceDto> GetValidExperiences(
        IEnumerable<ExperienceDto> experiences)
    {
        return experiences
            .Where(e =>
                !string.IsNullOrWhiteSpace(e.Company) &&
                !string.IsNullOrWhiteSpace(e.Position) &&
                IsValidMonth(e.StartDate) &&
                (
                    e.IsCurrent ||
                    (
                        IsValidMonth(e.EndDate) &&
                        string.CompareOrdinal(
                            e.EndDate,
                            e.StartDate) >= 0
                    )
                ))
            .ToList();
    }

    private static bool IsValidMonth(string? value)
    {
        return DateTime.TryParseExact(
            value,
            "yyyy-MM",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out _);
    }

    // =========================================================
    // 12. THUẬT TOÁN TÍNH ĐIỂM PHÙ HỢP
    // =========================================================

    private static MatchResult CalculateMatch(
        JobEntity job,
        ApplicantProfileResponse profile,
        IReadOnlyList<string> profileSkills,
        IReadOnlyList<ExperienceDto> validExperiences,
        bool hasUsableBudget)
    {
        const double SkillWeight = 60.0;
        const double ExperienceWeight = 20.0;
        const double BudgetWeight = 20.0;

        double totalPoints = 0;
        double activeWeight = 0;

        // -----------------------------------------------------
        // A. SO KHỚP KỸ NĂNG - 60%
        // -----------------------------------------------------

        var requiredSkills =
            ProfileChecklist.SplitSkills(job.Skills);

        var profileSkillSet = new HashSet<string>(
            profileSkills,
            StringComparer.OrdinalIgnoreCase);

        var matchedSkills = requiredSkills
            .Where(profileSkillSet.Contains)
            .ToList();

        var missingSkills = requiredSkills
            .Where(skill => !profileSkillSet.Contains(skill))
            .ToList();

        if (requiredSkills.Count > 0 &&
            profileSkills.Count > 0)
        {
            var skillRatio =
                (double)matchedSkills.Count /
                requiredSkills.Count;

            totalPoints += skillRatio * SkillWeight;
            activeWeight += SkillWeight;
        }

        // -----------------------------------------------------
        // B. SO KHỚP KINH NGHIỆM - 20%
        // -----------------------------------------------------

        if (job.RequiredExperienceYears > 0 &&
            validExperiences.Count > 0)
        {
            var actualYears =
                ProfileChecklist.TotalExperienceYears(
                    validExperiences,
                    DateTime.UtcNow);

            var experienceRatio = Math.Min(
                actualYears / job.RequiredExperienceYears,
                1.0);

            totalPoints +=
                experienceRatio * ExperienceWeight;

            activeWeight += ExperienceWeight;
        }

        // -----------------------------------------------------
        // C. SO KHỚP NGÂN SÁCH - 20%
        // -----------------------------------------------------

        if (hasUsableBudget)
        {
            var desiredMin =
                profile.DesiredBudgetMin!.Value;

            var desiredMax =
                profile.DesiredBudgetMax!.Value;

            double budgetRatio;

            if (desiredMin == desiredMax)
            {
                // Người dùng muốn một mức ngân sách cố định.
                budgetRatio =
                    desiredMin >= job.BudgetMin &&
                    desiredMin <= job.BudgetMax
                        ? 1.0
                        : 0.0;
            }
            else
            {
                // Tính tỷ lệ giao nhau giữa hai khoảng.
                var overlap = Math.Max(
                    0m,
                    Math.Min(job.BudgetMax, desiredMax) -
                    Math.Max(job.BudgetMin, desiredMin));

                var desiredRange = desiredMax - desiredMin;

                budgetRatio = desiredRange > 0
                    ? (double)(overlap / desiredRange)
                    : 0.0;

                budgetRatio = Math.Clamp(
                    budgetRatio, 0.0, 1.0);
            }

            totalPoints +=
                budgetRatio * BudgetWeight;

            activeWeight += BudgetWeight;
        }

        // -----------------------------------------------------
        // D. CHUẨN HÓA ĐIỂM
        // -----------------------------------------------------

        var finalScore = activeWeight > 0
            ? totalPoints / activeWeight * 100.0
            : 0.0;

        finalScore = Math.Clamp(
            finalScore, 0.0, 100.0);

        return new MatchResult(
            finalScore,
            matchedSkills,
            missingSkills);
    }

    // =========================================================
    // 13. CHUYỂN ENTITY SANG DTO
    // =========================================================

    private static JobResponse ToResponse(JobEntity job)
    {
        return new JobResponse
        {
            Id = job.Id,
            EmployerId = job.EmployerId,
            Title = job.Title,
            Description = job.Description,
            Skills = job.Skills,
            BudgetMin = job.BudgetMin,
            BudgetMax = job.BudgetMax,
            RequiredExperienceYears =
                job.RequiredExperienceYears,
            Status = job.Status.ToString(),
            RejectionReason = job.RejectionReason,
            CreatedAt = job.CreatedAt,
            UpdatedAt = job.UpdatedAt
        };
    }

    // =========================================================
    // 14. CÁC KIỂU DỮ LIỆU NỘI BỘ CHO THUẬT TOÁN
    // =========================================================

    private sealed record MatchResult(
        double Score,
        List<string> MatchedSkills,
        List<string> MissingSkills);

    private sealed record RankedJob(
        JobEntity Job,
        MatchResult Result);
}