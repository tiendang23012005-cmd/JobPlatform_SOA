using System.Text.Json;
using Contract.Api.Data;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Outbox;

namespace Contract.Api.Services;

internal static class ContractCases
{
    public static void Send(ContractDbContext db, ContractCase item, FinancialCaseAction action, string correlation)
    {
        var c = item.Contract;
        var plan = (action is FinancialCaseAction.Settle or FinancialCaseAction.PayAndResume) && item.PlanJson != null
            ? JsonSerializer.Deserialize<SettlementPlan>(item.PlanJson) : null;
        var evt = new FinancialCaseRequestedEvent(c.Id, item.Id, c.EmployerId, c.FreelancerId, action, plan)
        { CorrelationId = correlation };
        item.PendingCommandId = evt.EventId;
        item.PaymentError = null;
        item.Phase = action == FinancialCaseAction.Hold ? CasePhase.HoldPending : CasePhase.SettlementPending;
        c.InDispute = true;
        db.AddOutbox(evt);
    }

    public static void Audit(ContractCase item, Guid? actor, string action, string reason, string? evidence = null) =>
        item.Entries.Add(new ContractCaseEntry { CaseId = item.Id, Version = item.Version, ActorId = actor,
            Action = action, Reason = reason, EvidenceUrl = evidence, PlanJson = item.PlanJson });

    public static bool ValidPlan(ContractEntity c, SettlementPlan? plan) => plan is not null &&
        plan.Milestones is not null && plan.Milestones.All(x => x is not null) &&
        ContractMoney.IsWhole(plan.DepositForfeit) && plan.DepositForfeit <= c.DepositAmount &&
        plan.Milestones.Select(x => x.MilestoneId).Distinct().Count() == plan.Milestones.Count &&
        plan.Milestones.All(x => ContractMoney.IsWhole(x.Payout) && c.Milestones.Any(m => m.Id == x.MilestoneId && x.Payout <= m.Amount)) &&
        c.Milestones.Where(m => m.Status == MilestoneStatus.Approved)
            .All(m => plan.Milestones.Any(x => x.MilestoneId == m.Id && x.Payout == m.Amount));

    public static bool ValidEvidence(string? url) => url is null || url.Length <= 2000 &&
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    public static void Publish(ContractDbContext db, ContractCase item, FundEventKind kind, string correlation) =>
        db.AddOutbox(new ContractFinancialEvent(kind, item.ContractId, item.Contract.EmployerId,
            item.Contract.FreelancerId, item.MilestoneId, CaseId: item.Id) { CorrelationId = correlation });
}
