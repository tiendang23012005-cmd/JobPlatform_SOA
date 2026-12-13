using System.ComponentModel.DataAnnotations;

namespace Shared.Contracts.Profiles;

public sealed class ExperienceDto
{
    [StringLength(200)] public string Company { get; set; } = "";
    [StringLength(200)] public string Position { get; set; } = "";
    [RegularExpression(@"^\d{4}-(0[1-9]|1[0-2])$", ErrorMessage = "Ngày bắt đầu phải có dạng yyyy-MM.")]
    public string? StartDate { get; set; }
    [RegularExpression(@"^\d{4}-(0[1-9]|1[0-2])$", ErrorMessage = "Ngày kết thúc phải có dạng yyyy-MM.")]
    public string? EndDate { get; set; }
    public bool IsCurrent { get; set; }
    [StringLength(1500)] public string? Description { get; set; }
}

public sealed class EducationDto
{
    [StringLength(200)] public string School { get; set; } = "";
    [StringLength(200)] public string? Major { get; set; }
    [StringLength(100)] public string? Degree { get; set; }
    [Range(1950, 2100)] public int? StartYear { get; set; }
    [Range(1950, 2100)] public int? EndYear { get; set; }
}

public sealed class CvDraftResponse
{
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string? Bio { get; set; }
    public string? Skills { get; set; }
    public List<ExperienceDto> Experiences { get; set; } = [];
    public List<EducationDto> Educations { get; set; } = [];
    public string? RawCvText { get; set; }
    public bool AiUsed { get; set; }
    public string? Warning { get; set; }
}

public sealed record ProfileSummaryEducation(string School, string? Major, string? Degree, int? EndYear);

public sealed record ProfileSummaryResponse(
    Guid UserId, string FullName, IReadOnlyList<string> Skills, double TotalExperienceYears,
    int ExperienceCount, IReadOnlyList<ProfileSummaryEducation> Education, int CompletionPercent);
