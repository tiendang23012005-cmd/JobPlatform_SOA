using Shared.Contracts.Payments;

namespace Shared.Contracts.Events;

public record CancellationProposedEvent(Guid ContractId, Guid CaseId, Guid RecipientId) : IntegrationEvent
{
    public override string EventType => "CancellationProposed";
}

public record FinancialCaseRequestedEvent(Guid ContractId, Guid CaseId, Guid EmployerId, Guid FreelancerId,
    FinancialCaseAction Action, SettlementPlan? Plan = null) : IntegrationEvent
{
    public override string EventType => "FinancialCaseRequested";
}

public record ContractFinancialEvent(FundEventKind Kind, Guid ContractId, Guid EmployerId, Guid FreelancerId,
    Guid? TargetId = null, decimal Amount = 0, decimal Fee = 0, Guid? CaseId = null,
    FinancialCaseAction? Action = null, bool Applied = true, string? Reason = null, Guid? CommandId = null) : IntegrationEvent
{
    public override string EventType => Kind.ToString();
}
