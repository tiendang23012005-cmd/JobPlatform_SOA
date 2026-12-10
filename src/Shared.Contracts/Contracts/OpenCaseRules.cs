namespace Shared.Contracts.Contracts;

public static class OpenCaseRules
{
    public const int MaxCategoryLength = 80;
    public const int MaxReasonLength = 1000;
    public const int MaxDescriptionLength = 4000;
    public const int MaxEvidenceUrlLength = 2000;

    public static string? CategoryError(string? value) => string.IsNullOrWhiteSpace(value)
        ? "Vui lòng chọn nhóm vấn đề."
        : value.Length > MaxCategoryLength ? $"Nhóm vấn đề tối đa {MaxCategoryLength} ký tự." : null;

    public static string? ReasonError(string? value) => string.IsNullOrWhiteSpace(value)
        ? "Vui lòng nhập lý do."
        : value.Length > MaxReasonLength ? $"Lý do tối đa {MaxReasonLength} ký tự." : null;

    public static string? DescriptionError(string? value) => value?.Length > MaxDescriptionLength
        ? $"Mô tả tối đa {MaxDescriptionLength} ký tự." : null;

    public static string? EvidenceUrlError(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var url = value.Trim();
        if (url.Length > MaxEvidenceUrlLength)
            return $"Đường dẫn bằng chứng tối đa {MaxEvidenceUrlLength} ký tự.";
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme is "http" or "https") && uri.Host.Length > 0 && uri.IsWellFormedOriginalString()
            ? null : "Đường dẫn bằng chứng phải là URL hợp lệ bắt đầu bằng http:// hoặc https://.";
    }
}
