namespace Shared.Contracts.Payments;

public record FundingTerms(Guid ContractId, int Version, Guid EmployerId, Guid FreelancerId, decimal FeeRate,
    decimal DepositAmount, bool CanFund, IReadOnlyList<FundingMilestone> Milestones);
public record FundingMilestone(Guid Id, decimal Amount, bool CanFund);
public enum FundKind { Escrow, Deposit }
public enum FundStatus { Funded, Held, Released, Refunded, Settled }
public record FundItem(Guid Id, Guid TargetId, FundKind Kind, decimal Amount, decimal Remaining, FundStatus Status);
public record ContractFundSummary(bool OnHold, bool Closed, IReadOnlyList<FundItem> Funds);
public enum FinancialCaseAction { Hold, Resume, RefundUnstarted, Settle, PayAndResume }
public record MilestoneAllocation(Guid MilestoneId, decimal Payout);
public record SettlementPlan(IReadOnlyList<MilestoneAllocation> Milestones, decimal DepositForfeit);
public enum FundEventKind
{
    EscrowFunded, DepositHeld, PaymentCompleted, DepositRefunded, DepositForfeited,
    ContractCompleted, ContractCancelled, DisputeOpened, DisputeResolved, FinancialCaseConfirmed, EscrowRefunded
}

public static class ContractMoney
{
    public const decimal Maximum = 999_999_999_999_999_999m;
    public static bool IsWhole(decimal amount) => amount >= 0 && amount <= Maximum && amount == decimal.Truncate(amount);
    public static bool ValidFee(decimal rate) => rate is >= .05m and <= .10m;
    public static decimal Fee(decimal amount, decimal rate) => decimal.Round(amount * rate, 0, MidpointRounding.AwayFromZero);
    public static decimal Deposit(decimal total, decimal rate, decimal cap) =>
        Math.Min(decimal.Round(total * rate, 0, MidpointRounding.AwayFromZero), Math.Min(cap, 2_000_000m));
}
