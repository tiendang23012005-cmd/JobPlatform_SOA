
namespace Shared.Contracts.Profiles;

/// <summary>
/// Hồ sơ Freelancer cho nhà tuyển dụng xem
/// (không có email nội bộ khác, không có văn bản CV gốc).
/// </summary>
public sealed class ApplicantProfileResponse
{
    public Guid UserId { get; set; }
    public string FullName { get; set; } = "";
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? Bio { get; set; }

    public List<string> Skills { get; set; } = [];

    // Khoảng ngân sách Freelancer mong muốn (VNĐ).
    public decimal? DesiredBudgetMin { get; set; }
    public decimal? DesiredBudgetMax { get; set; }

    public double TotalExperienceYears { get; set; }
    public List<ExperienceDto> Experiences { get; set; } = [];
    public List<EducationDto> Educations { get; set; } = [];
    public int CompletionPercent { get; set; }
}

/// <summary>
/// Hồ sơ ứng viên kèm đối chiếu kỹ năng với tin tuyển dụng.
/// </summary>
public sealed class ApplicantProfileView
{
    public ApplicantProfileResponse Profile { get; set; } = new();
    public List<string> JobSkills { get; set; } = [];
    public List<string> MatchedSkills { get; set; } = [];
    public List<string> MissingSkills { get; set; } = [];
}
