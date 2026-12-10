using Shared.Contracts.Payments;

namespace Client.Blazor.Services;

public static class ContractPresentation
{
    public static IReadOnlyList<ContractRow> Filter(IEnumerable<ContractRow> newestFirst, string keyword,
        string status, bool oldestFirst)
    {
        var term = keyword.Trim();
        var matches = newestFirst.Where(row => (term.Length == 0 || row.Title.Contains(term, StringComparison.CurrentCultureIgnoreCase)) &&
            (status.Length == 0 || row.Status == status));
        // API trả danh sách theo CreatedAt giảm dần, nhưng không trả trường CreatedAt.
        return (oldestFirst ? matches.Reverse() : matches).ToArray();
    }

    public static string ListStatus(string status) => status == "Draft" ? "Bản nháp · chờ ký" : ContractApiService.StatusText(status);

    public static string ListHint(string status, bool employer) => status switch
    {
        "Draft" => "Xem điều khoản và chữ ký",
        "Active" when employer => "Theo dõi ký quỹ và nghiệm thu",
        "Active" => "Theo dõi tiền cọc và công việc",
        _ => ""
    };

    public static string ContractTone(string status) => status switch
    {
        "Active" => "positive",
        "Completed" => "info",
        "Draft" => "neutral",
        _ => "muted"
    };

    public static string MilestoneTone(string status) => status switch
    {
        "Submitted" or "RevisionRequested" or "Approved" => "warning",
        "Funded" or "Released" => "positive",
        "InProgress" => "info",
        _ => "neutral"
    };

    public static bool DraftOpen(ContractVm contract, DateTime utcNow) => contract.Status == "Draft" &&
        contract.ExpiresAt != default && UtcInstant(contract.ExpiresAt) > utcNow;

    public static DateTime UtcInstant(DateTime value) => value.Kind == DateTimeKind.Unspecified
        ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();

    public static bool WorkOpen(ContractVm contract, ContractFundSummary? funds) => contract.Status == "Active" &&
        !contract.InDispute && funds?.OnHold != true && funds?.Closed != true;

    public static FundItem? Escrow(ContractFundSummary? funds, Guid milestoneId) =>
        funds?.Funds.FirstOrDefault(row => row.Kind == FundKind.Escrow && row.TargetId == milestoneId);

    public static FundItem? Deposit(ContractFundSummary? funds) => funds?.Funds.FirstOrDefault(row => row.Kind == FundKind.Deposit);

    public static bool CanHoldEscrow(ContractVm contract, ContractFundSummary? funds, MilestoneVm milestone) =>
        funds is not null && WorkOpen(contract, funds) && !milestone.PaymentEscrowConfirmed &&
        milestone.Status is "Pending" or "Funded" && Escrow(funds, milestone.Id) is null;

    public static bool CanHoldDeposit(ContractVm contract, ContractFundSummary? funds) =>
        funds is not null && WorkOpen(contract, funds) && !contract.PaymentDepositConfirmed && Deposit(funds) is null;

    public static bool CanWork(ContractVm contract, ContractFundSummary? funds, MilestoneVm milestone) =>
        WorkOpen(contract, funds) && contract.DepositHeld && contract.PaymentDepositConfirmed &&
        milestone.PaymentEscrowConfirmed && milestone.Status is "Funded" or "InProgress" or "RevisionRequested";

    public static bool CanReview(ContractVm contract, ContractFundSummary? funds, MilestoneVm milestone) =>
        WorkOpen(contract, funds) && contract.PaymentDepositConfirmed && milestone.PaymentEscrowConfirmed && milestone.Status == "Submitted";

    public static bool CanRequestRevision(ContractVm contract, ContractFundSummary? funds, MilestoneVm milestone) =>
        CanReview(contract, funds, milestone) && milestone.RevisionCount < contract.RevisionLimit;

    public static decimal? ReleasedTotal(ContractFundSummary? funds) =>
        funds is null || funds.Funds.Any(row => row.Kind == FundKind.Escrow && row.Status == FundStatus.Settled) ? null
            : funds.Funds.Where(row => row.Kind == FundKind.Escrow).Sum(row => DisputePresentation.ReleasedGross(row) ?? 0);

    public static string EscrowStatus(ContractFundSummary? funds, MilestoneVm milestone)
    {
        if (funds is null) return "Chưa có dữ liệu Payment";
        var escrow = Escrow(funds, milestone.Id);
        if (escrow is null) return "Chưa ký quỹ";
        if (!milestone.PaymentEscrowConfirmed && escrow.Remaining > 0) return "Chờ Contract xác nhận ký quỹ";
        return escrow.Status == FundStatus.Funded ? "Đã ký quỹ" : DisputePresentation.FundText(escrow.Status);
    }

    public static string DepositStatus(ContractVm contract, ContractFundSummary? funds)
    {
        if (funds is null) return "Chưa có dữ liệu Payment";
        var deposit = Deposit(funds);
        if (deposit is null) return "Chưa đặt cọc";
        if (!contract.PaymentDepositConfirmed && deposit.Remaining > 0) return "Chờ Contract xác nhận tiền cọc";
        return deposit.Status switch
        {
            FundStatus.Refunded => "Đã hoàn cọc",
            FundStatus.Settled => "Đã xử lý tiền cọc",
            _ when deposit.Remaining > 0 => "Đang giữ tiền cọc",
            _ => DisputePresentation.FundText(deposit.Status)
        };
    }
}
