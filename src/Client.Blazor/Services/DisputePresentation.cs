using System.Globalization;
using System.Text.Json;
using Shared.Contracts.Payments;

namespace Client.Blazor.Services;

public static class DisputePresentation
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static bool SafeEvidence(string? value) => value is { Length: <= 2000 } &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0;

    public static string ShortId(Guid id) => id.ToString("N")[..8].ToUpperInvariant();

    public static string Party(ContractCaseVm item, Guid id) => id == Guid.Empty ? "Chưa có thông tin" :
        id == item.EmployerId ? $"Nhà tuyển dụng · {ShortId(id)}" :
        id == item.FreelancerId ? $"Freelancer · {ShortId(id)}" : $"Tài khoản · {ShortId(id)}";

    public static string Actor(ContractCaseVm item, ContractCaseEntryVm entry) => entry.Action switch
    {
        "PaymentConfirmed" or "PaymentRejected" => "Dịch vụ Payment",
        "AdminDecision" or "EvidenceRequested" => "Quản trị viên",
        _ => entry.ActorId is Guid actor ? Party(item, actor) : "Hệ thống"
    };

    public static string EntryDetail(ContractCaseEntryVm entry) => entry.Action == "PaymentConfirmed" ? entry.Reason switch
    {
        "Hold" => "Đã xác nhận giữ các khoản tiền của hồ sơ.",
        "Resume" => "Đã gỡ trạng thái giữ do tranh chấp. Các khoản ký quỹ và cọc vẫn theo hợp đồng.",
        "Settle" => "Đã thực hiện phân bổ và hoàn các khoản còn lại theo phương án.",
        "PayAndResume" => "Đã giải ngân milestone được chọn và gỡ trạng thái giữ do tranh chấp.",
        "RefundUnstarted" => "Đã xử lý hủy trước khi có khoản giữ tiền.",
        _ => entry.Reason
    } : entry.Reason;

    public static string FundText(FundStatus status) => status switch
    {
        FundStatus.Funded => "Đang ký quỹ",
        FundStatus.Held => "Đang giữ",
        FundStatus.Released => "Đã giải ngân",
        FundStatus.Refunded => "Đã hoàn",
        FundStatus.Settled => "Đã quyết toán một phần",
        _ => "Chưa xác định"
    };

    public static T? ReadJson<T>(string? value) where T : class
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return JsonSerializer.Deserialize<T>(value, JsonOptions); }
        catch (JsonException) { return null; }
    }

    public static bool AllowsReview(ContractCaseVm item) => item.IsOpen && item.Kind == "Dispute" &&
        item.Phase is "UnderReview" or "AwaitingEvidence";

    public static bool AllowsDecision(ContractCaseVm item, DateTimeOffset now) => AllowsReview(item) &&
        (item.Phase == "UnderReview" || item.EvidenceDueAt <= now);

    public static bool TryWholeAmount(string? input, decimal maximum, out decimal amount) =>
        decimal.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out amount) &&
        ContractMoney.IsWhole(amount) && amount <= maximum;

    public static decimal? ReleasedGross(FundItem? fund) => fund?.Status switch
    {
        FundStatus.Released => fund.Amount,
        FundStatus.Settled => null,
        _ => 0m
    };

    public static SettlementPreview Preview(ContractFundSummary funds, SettlementPlan plan, decimal feeRate)
    {
        var escrow = funds.Funds.Where(x => x.Kind == FundKind.Escrow).Sum(x => x.Remaining);
        var deposit = funds.Funds.Where(x => x.Kind == FundKind.Deposit).Sum(x => x.Remaining);
        var gross = plan.Milestones.Sum(x => x.Payout);
        // Cùng cách làm tròn cho từng milestone với Payment.
        var fee = plan.Milestones.Sum(x => ContractMoney.Fee(x.Payout, feeRate));
        return new(escrow, gross, fee, gross - fee, escrow - gross, deposit, plan.DepositForfeit, deposit - plan.DepositForfeit);
    }
}

public sealed record SettlementPreview(decimal Escrow, decimal Gross, decimal Fee, decimal Net, decimal EmployerRefund,
    decimal Deposit, decimal DepositToEmployer, decimal FreelancerRefund);

public sealed record SignedDisputeTerms(string? Scope, string? Deliverables, string? AcceptanceCriteria,
    DateTime? StartDate, DateTime? EndDate, int? RevisionLimit, int? ProgressIntervalDays);
