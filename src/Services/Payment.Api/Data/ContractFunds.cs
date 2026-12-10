using Shared.Contracts.Payments;

namespace Payment.Api.Data;

public class ContractFund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContractId { get; set; }
    public Guid TargetId { get; set; }
    public FundKind Kind { get; set; }
    public Guid WalletId { get; set; }
    public Wallet Wallet { get; set; } = null!;
    public Guid EmployerId { get; set; }
    public Guid FreelancerId { get; set; }
    public int Version { get; set; }
    public decimal FeeRate { get; set; }
    public decimal Amount { get; set; }
    public decimal Remaining { get; set; }
    public FundStatus Status { get; set; }
}

public class ContractPaymentState
{
    public Guid ContractId { get; set; }
    public Guid? HoldCaseId { get; set; }
    public bool Closed { get; set; }
    public bool Cancelled { get; set; }
}

public class FundingRequest
{
    public Guid UserId { get; set; }
    public string Key { get; set; } = "";
    public Guid FundId { get; set; }
}

public class FinancialReceipt
{
    public Guid EventId { get; set; }
}

public class DeferredPayout
{
    public Guid MilestoneId { get; set; }
    public Guid ContractId { get; set; }
    public string CorrelationId { get; set; } = "";
}
