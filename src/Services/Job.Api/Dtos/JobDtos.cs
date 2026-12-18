using System.ComponentModel.DataAnnotations;

namespace Job.Api.Dtos;

public class CreateJobRequest
{
    [Required]
    [StringLength(200, MinimumLength = 5)]
    public string Title { get; set; } = string.Empty;

    [Required]
    [StringLength(5000, MinimumLength = 10)]
    public string Description { get; set; } = string.Empty;

    [Required]
    [StringLength(1000)]
    public string Skills { get; set; } = string.Empty;

    [Range(typeof(decimal), "1", "999999999999")]
    public decimal BudgetMin { get; set; }

    [Range(typeof(decimal), "1", "999999999999")]
    public decimal BudgetMax { get; set; }

    // Số năm kinh nghiệm tối thiểu yêu cầu.
    // 0 nghĩa là không yêu cầu kinh nghiệm cụ thể.
    [Range(0, int.MaxValue)]
    public int RequiredExperienceYears { get; set; } = 0;
}

public class UpdateJobRequest : CreateJobRequest
{
}

public class RejectJobRequest
{
    [Required]
    [StringLength(1000)]
    public string Reason { get; set; } = string.Empty;
}

public class JobResponse
{
    public Guid Id { get; set; }

    public Guid EmployerId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Skills { get; set; } = string.Empty;

    public decimal BudgetMin { get; set; }

    public decimal BudgetMax { get; set; }

    public int RequiredExperienceYears { get; set; }

    public string Status { get; set; } = string.Empty;

    public string? RejectionReason { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? UpdatedAt { get; set; }

    // Điểm phù hợp từ 0 đến 100.
    // Null khi không sử dụng chế độ xếp hạng.
    public double? MatchScore { get; set; }

    // Những kỹ năng ứng viên có và tin tuyển dụng yêu cầu.
    public List<string> MatchedSkills { get; set; } = [];

    // Những kỹ năng tin tuyển dụng yêu cầu nhưng hồ sơ chưa có.
    public List<string> MissingSkills { get; set; } = [];
}

public class JobSearchRequest
{
    public string? Keyword { get; set; }

    public string? Skills { get; set; }

    public decimal? MinBudget { get; set; }

    public decimal? MaxBudget { get; set; }

    // Thứ tự sắp xếp: newest hoặc match.
    public string? Sort { get; set; } = "newest";

    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 10;
}

public class PagedResponse<T>
{
    public List<T> Items { get; set; } = new();

    public int Page { get; set; }

    public int PageSize { get; set; }

    public int TotalCount { get; set; }

    public int TotalPages =>
        PageSize > 0
            ? (int)Math.Ceiling(
                (double)TotalCount / PageSize)
            : 0;

    // Cho biết kết quả có thực sự được xếp hạng phù hợp hay không.
    public bool MatchMode { get; set; }

    // Phần trăm hoàn thiện hồ sơ Freelancer.
    public int? ProfileCompletionPercent { get; set; }

    // Thông báo cho giao diện, ví dụ khi hồ sơ thiếu dữ liệu
    // hoặc Identity Service không phản hồi.
    public string? MatchMessage { get; set; }
}