
namespace Identity.Api.Data;

public static class UserStatus
{
    public const string PendingVerification = "PendingVerification";
    public const string Active = "Active";
    public const string Locked = "Locked";
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "";
    public bool IsVerified { get; set; }
    public string Status { get; set; } = UserStatus.PendingVerification;
    public int FailedLoginCount { get; set; }
    public DateTime? LockoutEnd { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Profile? Profile { get; set; }
}

public class Profile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string FullName { get; set; } = "";
    public string? Phone { get; set; }
    public string? Skills { get; set; }
    public string? Bio { get; set; }
    public string? RawCvText { get; set; }

    // Khoảng ngân sách Freelancer mong muốn (VNĐ).
    // Nullable để không bắt buộc Freelancer phải khai báo.
    public decimal? DesiredBudgetMin { get; set; }
    public decimal? DesiredBudgetMax { get; set; }
}

public class EmailOtp
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string CodeHash { get; set; } = "";
    public DateTime ExpiresAt { get; set; }
    public int FailedCount { get; set; }
    public bool IsUsed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class UserSkill
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Name { get; set; } = "";
}

public class UserExperience
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public int SortOrder { get; set; }
    public string Company { get; set; } = "";
    public string Position { get; set; } = "";
    public string? StartDate { get; set; }   // yyyy-MM
    public string? EndDate { get; set; }     // yyyy-MM
    public bool IsCurrent { get; set; }
    public string? Description { get; set; }
}

public class UserEducation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public int SortOrder { get; set; }
    public string School { get; set; } = "";
    public string? Major { get; set; }
    public string? Degree { get; set; }
    public int? StartYear { get; set; }
    public int? EndYear { get; set; }
}
