namespace Shared.Contracts.Profiles;

public static class ChecklistStatus
{
    public const string Ok = "Ok";
    public const string Missing = "Missing";   // Thiếu
    public const string Vague = "Vague";       // Mơ hồ
}

/// <param name="FieldKey">Khóa ô nhập trên UI (id = "f-" + FieldKey) để cuộn và focus.</param>
public sealed record ChecklistItem(string FieldKey, string Label, string Status, string Message);

public sealed record ChecklistResult(int CompletionPercent, IReadOnlyList<ChecklistItem> Items);

/// <summary>Luật rà soát hồ sơ dùng chung cho Identity (API) và Blazor (xem trực tiếp khi đang sửa).</summary>
public static class ProfileChecklist
{
    public static ChecklistResult Build(string? fullName, string? phone, string? bio, string? skills,
        IReadOnlyList<ExperienceDto> experiences, IReadOnlyList<EducationDto> educations)
    {
        var items = new List<ChecklistItem>();
        void Add(string key, string label, string status, string msg) => items.Add(new(key, label, status, msg));

        var name = (fullName ?? "").Trim();
        if (name.Length == 0) Add("fullName", "Họ và tên", ChecklistStatus.Missing, "Chưa có họ tên.");
        else if (name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            Add("fullName", "Họ và tên", ChecklistStatus.Vague, "Nên ghi đầy đủ họ và tên.");
        else Add("fullName", "Họ và tên", ChecklistStatus.Ok, "Đã có.");

        var digits = new string((phone ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length == 0) Add("phone", "Số điện thoại", ChecklistStatus.Missing, "Chưa có số điện thoại.");
        else if (digits.Length is < 9 or > 12)
            Add("phone", "Số điện thoại", ChecklistStatus.Vague, "Số điện thoại có vẻ chưa đúng độ dài.");
        else Add("phone", "Số điện thoại", ChecklistStatus.Ok, "Đã có.");

        var skillCount = SplitSkills(skills).Count;
        if (skillCount == 0) Add("skills", "Kỹ năng", ChecklistStatus.Missing, "Chưa có kỹ năng nào.");
        else if (skillCount < 3) Add("skills", "Kỹ năng", ChecklistStatus.Vague, $"Mới có {skillCount} kỹ năng, nên bổ sung thêm (≥ 3).");
        else Add("skills", "Kỹ năng", ChecklistStatus.Ok, $"{skillCount} kỹ năng.");

        var bioLen = (bio ?? "").Trim().Length;
        if (bioLen == 0) Add("bio", "Giới thiệu bản thân", ChecklistStatus.Missing, "Chưa có phần giới thiệu.");
        else if (bioLen < 50) Add("bio", "Giới thiệu bản thân", ChecklistStatus.Vague, $"Quá ngắn ({bioLen}/50 ký tự tối thiểu).");
        else Add("bio", "Giới thiệu bản thân", ChecklistStatus.Ok, "Đã có.");

        if (experiences.Count == 0)
            Add("exp-add", "Kinh nghiệm làm việc", ChecklistStatus.Missing, "Chưa có kinh nghiệm nào.");
        else
        {
            string? badKey = null; string? badMsg = null;
            for (var i = 0; i < experiences.Count && badKey is null; i++)
            {
                var e = experiences[i];
                if (string.IsNullOrWhiteSpace(e.StartDate)) { badKey = $"exp-{i}-start"; badMsg = $"Kinh nghiệm #{i + 1} thiếu ngày bắt đầu."; }
                else if (!e.IsCurrent && string.IsNullOrWhiteSpace(e.EndDate)) { badKey = $"exp-{i}-end"; badMsg = $"Kinh nghiệm #{i + 1} thiếu ngày kết thúc (hoặc chọn \"Đang làm\")."; }
                else if (string.IsNullOrWhiteSpace(e.Company) || string.IsNullOrWhiteSpace(e.Position))
                { badKey = $"exp-{i}-company"; badMsg = $"Kinh nghiệm #{i + 1} thiếu công ty hoặc vị trí."; }
            }
            if (badKey is null) Add("exp-0-company", "Kinh nghiệm làm việc", ChecklistStatus.Ok, $"{experiences.Count} mục.");
            else Add(badKey, "Kinh nghiệm làm việc", ChecklistStatus.Vague, badMsg!);
        }

        if (educations.Count == 0)
            Add("edu-add", "Học vấn", ChecklistStatus.Missing, "Chưa có học vấn nào.");
        else
        {
            var bad = educations.Select((e, i) => (e, i)).FirstOrDefault(x => string.IsNullOrWhiteSpace(x.e.School) || x.e.EndYear is null);
            if (bad.e is null) Add("edu-0-school", "Học vấn", ChecklistStatus.Ok, $"{educations.Count} mục.");
            else if (string.IsNullOrWhiteSpace(bad.e.School)) Add($"edu-{bad.i}-school", "Học vấn", ChecklistStatus.Vague, $"Học vấn #{bad.i + 1} thiếu tên trường.");
            else Add($"edu-{bad.i}-endYear", "Học vấn", ChecklistStatus.Vague, $"Học vấn #{bad.i + 1} thiếu năm kết thúc.");
        }

        var score = items.Sum(x => x.Status == ChecklistStatus.Ok ? 1.0 : x.Status == ChecklistStatus.Vague ? 0.5 : 0);
        return new ChecklistResult((int)Math.Round(score * 100 / items.Count), items);
    }

    public static List<string> SplitSkills(string? skills) =>
        (skills ?? "").Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.Length > 100 ? s[..100] : s)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(50).ToList();

    /// <summary>Tổng số năm kinh nghiệm, gộp các khoảng thời gian chồng nhau.</summary>
    public static double TotalExperienceYears(IEnumerable<ExperienceDto> experiences, DateTime now)
    {
        static int? Month(string? s) =>
            s is { Length: 7 } && int.TryParse(s[..4], out var y) && int.TryParse(s[5..], out var m) ? y * 12 + m : null;
        var nowM = now.Year * 12 + now.Month;
        var ranges = experiences
            .Select(e => (s: Month(e.StartDate), e: e.IsCurrent ? nowM : Month(e.EndDate)))
            .Where(r => r.s is not null && r.e is not null && r.e >= r.s)
            .Select(r => (s: r.s!.Value, e: r.e!.Value)).OrderBy(r => r.s).ToList();
        int total = 0, curS = 0, curE = -1; var open = false;
        foreach (var (s, e) in ranges)
        {
            if (!open) { curS = s; curE = e; open = true; }
            else if (s <= curE) curE = Math.Max(curE, e);
            else { total += curE - curS; curS = s; curE = e; }
        }
        if (open) total += curE - curS;
        return Math.Round(total / 12.0, 1);
    }
}
