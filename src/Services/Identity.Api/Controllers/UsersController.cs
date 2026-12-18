
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Identity.Api.Data;
using Identity.Api.Dtos;
using Identity.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Constants;
using Shared.Contracts.Events;
using Shared.Contracts.Profiles;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.Outbox;

namespace Identity.Api.Controllers;

[ApiController]
[Route("api/v1/users")]
[Authorize]
public class UsersController(
    IdentityDbContext db,
    IConfiguration configuration) : ControllerBase
{
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var id = CurrentUserId();
        var user = await db.Users
            .AsNoTracking()
            .Include(x => x.Profile)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (user is null)
            return NotFound(new { error = "Không tìm thấy tài khoản." });

        var (exps, edus) = await ProfileData.LoadAsync(db, id, ct);

        return Ok(new
        {
            user.Id,
            user.Email,
            user.Role,
            user.Status,
            user.IsVerified,
            FullName = user.Profile?.FullName,
            Phone = user.Profile?.Phone,
            Skills = user.Profile?.Skills,
            Bio = user.Profile?.Bio,
            DesiredBudgetMin = user.Profile?.DesiredBudgetMin,
            DesiredBudgetMax = user.Profile?.DesiredBudgetMax,
            Experiences = exps,
            Educations = edus,
            HasCv = !string.IsNullOrEmpty(user.Profile?.RawCvText)
        });
    }

    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe(
        UpdateProfileRequest request,
        CancellationToken ct)
    {
        var id = CurrentUserId();

        var user = await db.Users
            .Include(x => x.Profile)
            .FirstOrDefaultAsync(x => x.Id == id, ct);

        if (user is null)
            return NotFound(new { error = "Không tìm thấy tài khoản." });

        var isFreelancer = string.Equals(
            user.Role, Roles.Freelancer, StringComparison.OrdinalIgnoreCase);

        // Chỉ Freelancer được phép cập nhật ngân sách mong muốn.
        if (!isFreelancer &&
            (request.DesiredBudgetMin.HasValue || request.DesiredBudgetMax.HasValue))
        {
            return BadRequest(new
            {
                error = "Chỉ Freelancer mới được phép cập nhật ngân sách mong muốn."
            });
        }

        if (user.Profile is null)
            user.Profile = new Profile { UserId = user.Id };

        user.Profile.FullName = request.FullName.Trim();
        user.Profile.Phone = NormalizeOptional(request.Phone);
        user.Profile.Bio = NormalizeOptional(request.Bio);

        if (request.RawCvText is not null)
            user.Profile.RawCvText = NormalizeOptional(request.RawCvText);

        // Chỉ Freelancer được lưu khoảng ngân sách.
        // Giá trị null có nghĩa là người dùng chưa khai báo hoặc muốn xóa dữ liệu.
        if (isFreelancer)
        {
            user.Profile.DesiredBudgetMin = request.DesiredBudgetMin;
            user.Profile.DesiredBudgetMax = request.DesiredBudgetMax;
        }

        // Kỹ năng chuẩn hóa: Profile.Skills và bảng UserSkills.
        var skillNames = ProfileChecklist.SplitSkills(request.Skills);
        user.Profile.Skills = skillNames.Count == 0
            ? null
            : string.Join(", ", skillNames);

        db.UserSkills.RemoveRange(
            await db.UserSkills.Where(x => x.UserId == id).ToListAsync(ct));

        db.UserSkills.AddRange(
            skillNames.Select(n => new UserSkill { UserId = id, Name = n }));

        if (request.Experiences is not null)
        {
            var rows = request.Experiences
                .Where(e =>
                    !string.IsNullOrWhiteSpace(e.Company) ||
                    !string.IsNullOrWhiteSpace(e.Position) ||
                    !string.IsNullOrWhiteSpace(e.Description))
                .Select(e =>
                {
                    if (e.IsCurrent)
                        e.EndDate = null;
                    return e;
                })
                .ToList();

            var bad = rows.FindIndex(e =>
                e.StartDate is not null &&
                e.EndDate is not null &&
                string.CompareOrdinal(e.EndDate, e.StartDate) < 0);

            if (bad >= 0)
                return BadRequest(new
                {
                    error = $"Kinh nghiệm #{bad + 1}: ngày kết thúc phải sau ngày bắt đầu."
                });

            db.UserExperiences.RemoveRange(
                await db.UserExperiences.Where(x => x.UserId == id).ToListAsync(ct));

            db.UserExperiences.AddRange(rows.Select((e, i) => new UserExperience
            {
                UserId = id,
                SortOrder = i,
                Company = e.Company.Trim(),
                Position = e.Position.Trim(),
                StartDate = e.StartDate,
                EndDate = e.EndDate,
                IsCurrent = e.IsCurrent,
                Description = NormalizeOptional(e.Description)
            }));
        }

        if (request.Educations is not null)
        {
            var rows = request.Educations
                .Where(e => !string.IsNullOrWhiteSpace(e.School))
                .ToList();

            var bad = rows.FindIndex(e =>
                e.StartYear is not null &&
                e.EndYear is not null &&
                e.EndYear < e.StartYear);

            if (bad >= 0)
                return BadRequest(new
                {
                    error = $"Học vấn #{bad + 1}: năm kết thúc phải sau năm bắt đầu."
                });

            db.UserEducations.RemoveRange(
                await db.UserEducations.Where(x => x.UserId == id).ToListAsync(ct));

            db.UserEducations.AddRange(rows.Select((e, i) => new UserEducation
            {
                UserId = id,
                SortOrder = i,
                School = e.School.Trim(),
                Major = NormalizeOptional(e.Major),
                Degree = NormalizeOptional(e.Degree),
                StartYear = e.StartYear,
                EndYear = e.EndYear
            }));
        }

        var saved = await ProfileData.LoadAsync(db, id, ct);
        var exps = request.Experiences ?? saved.Exps;
        var edus = request.Educations ?? saved.Edus;

        var completion = ProfileChecklist.Build(
            user.Profile.FullName,
            user.Profile.Phone,
            user.Profile.Bio,
            user.Profile.Skills,
            exps,
            edus).CompletionPercent;

        db.AddOutbox(new ProfileUpdatedEvent(
            id, skillNames.Count, exps.Count, edus.Count, completion));

        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            message = "Cập nhật hồ sơ thành công.",
            user.Id,
            user.Email,
            user.Role,
            user.Status,
            user.Profile.FullName,
            user.Profile.Phone,
            user.Profile.Skills,
            user.Profile.Bio,
            DesiredBudgetMin = user.Profile.DesiredBudgetMin,
            DesiredBudgetMax = user.Profile.DesiredBudgetMax,
            CompletionPercent = completion
        });
    }

    // Tóm tắt hồ sơ cho Job Service / AI.
    // Chính chủ, Admin hoặc lời gọi nội bộ có X-Internal-Api-Key.
    [HttpGet("{id:guid}/profile-summary")]
    [AllowAnonymous]
    public async Task<IActionResult> ProfileSummary(Guid id, CancellationToken ct)
    {
        if (!HasInternalKey())
        {
            if (User.Identity?.IsAuthenticated != true)
                return Unauthorized(new { error = "Cần đăng nhập." });

            if (CurrentUserId() != id && !User.IsInRole(Roles.Admin))
                return StatusCode(StatusCodes.Status403Forbidden,
                    new { error = "Bạn không có quyền xem hồ sơ này." });
        }

        var profile = await db.Profiles
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == id, ct);

        if (profile is null)
            return NotFound(new { error = "Không tìm thấy hồ sơ." });

        var skills = await db.UserSkills
            .AsNoTracking()
            .Where(x => x.UserId == id)
            .Select(x => x.Name)
            .OrderBy(x => x)
            .ToListAsync(ct);

        var (exps, edus) = await ProfileData.LoadAsync(db, id, ct);

        var completion = ProfileChecklist.Build(
            profile.FullName, profile.Phone, profile.Bio,
            profile.Skills, exps, edus).CompletionPercent;

        return Ok(new ProfileSummaryResponse(
            id,
            profile.FullName,
            skills,
            ProfileChecklist.TotalExperienceYears(exps, DateTime.UtcNow),
            exps.Count,
            edus.Select(e => new ProfileSummaryEducation(
                e.School, e.Major, e.Degree, e.EndYear)).ToList(),
            completion));
    }

    [HttpPut("me/password")]
    public async Task<IActionResult> ChangePassword(
        ChangePasswordRequest request,
        CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(
            x => x.Id == CurrentUserId(), ct);

        if (user is null)
            return NotFound(new { error = "Không tìm thấy tài khoản." });

        if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, user.PasswordHash))
            return BadRequest(new { error = "Mật khẩu hiện tại không chính xác." });

        if (!PasswordRules.IsValid(request.NewPassword))
            return BadRequest(new { error = PasswordRules.Message });

        if (BCrypt.Net.BCrypt.Verify(request.NewPassword, user.PasswordHash))
            return BadRequest(new
            {
                error = "Mật khẩu mới phải khác mật khẩu hiện tại."
            });

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        await db.SaveChangesAsync(ct);

        return Ok(new
        {
            message = "Đổi mật khẩu thành công. Lần đăng nhập tiếp theo hãy sử dụng mật khẩu mới."
        });
    }

    /// <summary>Admin tìm kiếm, lọc và phân trang danh sách người dùng.</summary>
    [HttpGet]
    [Authorize(Policy = Policies.AdminOnly)]
    public async Task<IActionResult> GetUsers(
        [FromQuery] string? search,
        [FromQuery] string? role,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.Users
            .AsNoTracking()
            .Include(x => x.Profile)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var keyword = search.Trim();
            query = query.Where(x => x.Email.Contains(keyword) ||
                (x.Profile != null && x.Profile.FullName.Contains(keyword)));
        }

        if (!string.IsNullOrWhiteSpace(role))
            query = query.Where(x => x.Role == role);

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(x => x.Status == status);

        var totalItems = await query.CountAsync(ct);
        var totalPages = (int)Math.Ceiling(totalItems / (double)pageSize);

        var items = await query
            .OrderByDescending(x => x.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new UserListItem(
                x.Id,
                x.Email,
                x.Role,
                x.Status,
                x.IsVerified,
                x.Profile == null ? null : x.Profile.FullName,
                x.Profile == null ? null : x.Profile.Phone,
                x.CreatedAt))
            .ToListAsync(ct);

        return Ok(new PagedUsersResponse(
            items, page, pageSize, totalItems, totalPages));
    }

    /// <summary>Endpoint thử phân quyền: chỉ Admin vào được.</summary>
    [HttpGet("admin-ping")]
    [Authorize(Policy = Policies.AdminOnly)]
    public IActionResult AdminPing() => Ok("admin ok");

    [HttpPut("{id:guid}/lock")]
    [Authorize(Policy = Policies.AdminOnly)]
    public Task<IActionResult> Lock(Guid id)
        => SetStatus(id, UserStatus.Locked);

    [HttpPut("{id:guid}/unlock")]
    [Authorize(Policy = Policies.AdminOnly)]
    public Task<IActionResult> Unlock(Guid id)
        => SetStatus(id, UserStatus.Active);

    private async Task<IActionResult> SetStatus(Guid id, string status)
    {
        var user = await db.Users.FindAsync(id);

        if (user is null)
            return NotFound(new { error = "Không tìm thấy tài khoản." });

        if (user.Role == Roles.Admin)
            return BadRequest(new
            {
                error = "Không thể khóa hoặc mở khóa tài khoản Admin qua chức năng này."
            });

        if (!user.IsVerified)
            return BadRequest(new { error = "Tài khoản chưa xác minh email." });

        if (user.Id == CurrentUserId())
            return BadRequest(new
            {
                error = "Không thể tự khóa tài khoản đang đăng nhập."
            });

        if (user.Status == status)
            return Ok(new
            {
                user.Id,
                user.Status,
                message = "Trạng thái tài khoản không thay đổi."
            });

        if (status == UserStatus.Active && user.Status != UserStatus.Locked)
            return BadRequest(new
            {
                error = "Chỉ có thể mở khóa tài khoản đang bị khóa."
            });

        if (status == UserStatus.Locked && user.Status != UserStatus.Active)
            return BadRequest(new
            {
                error = "Chỉ có thể khóa tài khoản đang hoạt động."
            });

        user.Status = status;
        var adminId = CurrentUserId();

        if (status == UserStatus.Locked)
            db.AddOutbox(new UserLockedEvent(user.Id, adminId));
        else
            db.AddOutbox(new UserUnlockedEvent(user.Id, adminId));

        await db.SaveChangesAsync();

        return Ok(new
        {
            user.Id,
            user.Status,
            message = status == UserStatus.Locked
                ? "Đã khóa tài khoản."
                : "Đã mở khóa tài khoản."
        });
    }

    [HttpGet("internal/{id:guid}/email")]
    [AllowAnonymous]
    public async Task<IActionResult> GetUserEmail(Guid id, CancellationToken ct)
    {
        if (!HasInternalKey())
            return Unauthorized();

        var user = await db.Users
            .Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Email })
            .FirstOrDefaultAsync(ct);

        return user is null ? NotFound() : Ok(user);
    }

    [HttpGet("internal/notification-admins")]
    [AllowAnonymous]
    public async Task<IActionResult> NotificationAdmins(CancellationToken ct)
    {
        if (!HasInternalKey())
            return Unauthorized();

        return Ok(await db.Users
            .Where(x => x.Role == Roles.Admin && x.Status == UserStatus.Active)
            .Select(x => x.Id)
            .ToListAsync(ct));
    }

    // Job Service gọi kèm X-Internal-Api-Key để lấy hồ sơ ứng viên.
    [HttpGet("internal/{id:guid}/applicant-profile")]
    [AllowAnonymous]
    public async Task<IActionResult> InternalApplicantProfile(
        Guid id,
        CancellationToken ct)
    {
        if (!HasInternalKey())
            return Unauthorized();

        var user = await db.Users
            .AsNoTracking()
            .Include(x => x.Profile)
            .FirstOrDefaultAsync(
                x => x.Id == id && x.Role == Roles.Freelancer, ct);

        if (user is null)
            return NotFound(new { error = "Không tìm thấy hồ sơ ứng viên." });

        var p = user.Profile;
        var (exps, edus) = await ProfileData.LoadAsync(db, id, ct);

        return Ok(new ApplicantProfileResponse
        {
            UserId = id,
            FullName = p?.FullName ?? "",
            Email = user.Email,
            Phone = p?.Phone,
            Bio = p?.Bio,
            Skills = ProfileChecklist.SplitSkills(p?.Skills),
            DesiredBudgetMin = p?.DesiredBudgetMin,
            DesiredBudgetMax = p?.DesiredBudgetMax,
            TotalExperienceYears = ProfileChecklist.TotalExperienceYears(
                exps, DateTime.UtcNow),
            Experiences = exps,
            Educations = edus,
            CompletionPercent = ProfileChecklist.Build(
                p?.FullName, p?.Phone, p?.Bio, p?.Skills, exps, edus)
                .CompletionPercent
        });
    }

    [HttpGet("internal/{id:guid}/status")]
    [AllowAnonymous]
    public async Task<IActionResult> InternalStatus(Guid id, CancellationToken ct)
    {
        if (!HasInternalKey())
            return Unauthorized();

        var account = await db.Users
            .Where(x => x.Id == id)
            .Select(x => new { x.Id, x.Role, x.Status, x.IsVerified })
            .SingleOrDefaultAsync(ct);

        return account is null ? NotFound() : Ok(account);
    }

    private bool HasInternalKey()
    {
        var expectedKey = configuration["InternalApi:Key"];
        var providedKey = Request.Headers["X-Internal-Api-Key"].ToString();

        if (string.IsNullOrWhiteSpace(expectedKey) ||
            string.IsNullOrWhiteSpace(providedKey))
            return false;

        var expectedBytes = Encoding.UTF8.GetBytes(expectedKey);
        var providedBytes = Encoding.UTF8.GetBytes(providedKey);

        return expectedBytes.Length == providedBytes.Length &&
            CryptographicOperations.FixedTimeEquals(
                expectedBytes, providedBytes);
    }

    private Guid CurrentUserId()
        => Guid.Parse(User.FindFirstValue("sub")!);

    private static string? NormalizeOptional(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
