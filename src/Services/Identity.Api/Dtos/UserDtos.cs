
using System.ComponentModel.DataAnnotations;
using Shared.Contracts.Profiles;

namespace Identity.Api.Dtos;

public sealed class UpdateProfileRequest : IValidatableObject
{
    [Required(ErrorMessage = "Vui lòng nhập họ tên.")]
    [StringLength(100, ErrorMessage = "Họ tên không được vượt quá 100 ký tự.")]
    public string FullName { get; set; } = "";

    [Phone(ErrorMessage = "Số điện thoại không hợp lệ.")]
    [StringLength(20, ErrorMessage = "Số điện thoại không được vượt quá 20 ký tự.")]
    public string? Phone { get; set; }

    [StringLength(2000, ErrorMessage = "Kỹ năng không được vượt quá 2000 ký tự.")]
    public string? Skills { get; set; }

    [StringLength(2000, ErrorMessage = "Giới thiệu không được vượt quá 2000 ký tự.")]
    public string? Bio { get; set; }

    /// <summary>
    /// Ngân sách tối thiểu Freelancer mong muốn (VNĐ).
    /// Null nghĩa là chưa khai báo.
    /// </summary>
    [Range(typeof(decimal), "0.01", "9999999999999999.99",
        ErrorMessage = "Ngân sách tối thiểu phải lớn hơn 0.")]
    public decimal? DesiredBudgetMin { get; set; }

    /// <summary>
    /// Ngân sách tối đa Freelancer mong muốn (VNĐ).
    /// Null nghĩa là chưa khai báo.
    /// </summary>
    [Range(typeof(decimal), "0.01", "9999999999999999.99",
        ErrorMessage = "Ngân sách tối đa phải lớn hơn 0.")]
    public decimal? DesiredBudgetMax { get; set; }

    /// <summary>
    /// null = giữ nguyên danh sách hiện có;
    /// có giá trị (kể cả rỗng) = thay thế toàn bộ.
    /// </summary>
    [MaxLength(30, ErrorMessage = "Tối đa 30 mục kinh nghiệm.")]
    public List<ExperienceDto>? Experiences { get; set; }

    [MaxLength(10, ErrorMessage = "Tối đa 10 mục học vấn.")]
    public List<EducationDto>? Educations { get; set; }

    /// <summary>
    /// Văn bản trích từ CV (chỉ gửi khi vừa tải CV);
    /// null = giữ nguyên.
    /// </summary>
    [StringLength(30000)]
    public string? RawCvText { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (DesiredBudgetMin.HasValue &&
            DesiredBudgetMax.HasValue &&
            DesiredBudgetMin.Value > DesiredBudgetMax.Value)
        {
            yield return new ValidationResult(
                "Ngân sách tối thiểu không được lớn hơn ngân sách tối đa.",
                [nameof(DesiredBudgetMin), nameof(DesiredBudgetMax)]);
        }
    }
}

public sealed class ChangePasswordRequest
{
    [Required] public string CurrentPassword { get; set; } = "";
    [Required, StringLength(100, MinimumLength = 8)] public string NewPassword { get; set; } = "";
}

public sealed record UserListItem(
    Guid Id, string Email, string Role, string Status, bool IsVerified,
    string? FullName, string? Phone, DateTime CreatedAt);

public sealed record PagedUsersResponse(
    IReadOnlyList<UserListItem> Items, int Page, int PageSize, int TotalItems, int TotalPages);
