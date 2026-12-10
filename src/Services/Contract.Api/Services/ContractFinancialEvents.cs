using Contract.Api.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Outbox;

namespace Contract.Api.Services;

public sealed class ContractFinancialEvents(ContractDbContext db)
{
    public async Task ApplyAsync(ContractFinancialEvent evt, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockContractAsync(evt.ContractId, ct);
        if (await db.FinancialReceipts.FindAsync([evt.EventId], ct) != null) return;
        var c = await db.Contracts.Include(x => x.Milestones).SingleAsync(x => x.Id == evt.ContractId, ct);
        if (c.EmployerId != evt.EmployerId || c.FreelancerId != evt.FreelancerId)
            throw new InvalidOperationException("Sự kiện tài chính không khớp hai bên hợp đồng.");
        switch (evt.Kind)
        {
            case FundEventKind.EscrowFunded:
                var funded = c.Milestones.Single(m => m.Id == evt.TargetId && m.Amount == evt.Amount);
                funded.PaymentEscrowConfirmed = true;
                if (c.Status == ContractStatus.Active) ContractDomain.MarkMilestoneFunded(funded);
                break;
            case FundEventKind.DepositHeld:
                if (c.Status == ContractStatus.Active && c.DepositAmount == evt.Amount)
                {
                    c.PaymentDepositConfirmed = true;
                    c.DepositHeld = true;
                }
                break;
            case FundEventKind.PaymentCompleted:
                var paid = c.Milestones.Single(m => m.Id == evt.TargetId);
                if (paid.Status == MilestoneStatus.Approved && evt.Amount == paid.Amount)
                    paid.Status = MilestoneStatus.Released;
                break;
            case FundEventKind.DepositRefunded:
            case FundEventKind.DepositForfeited:
                if (c.Status is ContractStatus.Completed or ContractStatus.Cancelled) c.DepositHeld = false;
                break;
            case FundEventKind.FinancialCaseConfirmed:
                await ConfirmCaseAsync(c, evt, ct);
                break;
            default: throw new InvalidOperationException("Sự kiện tài chính không được cấu hình cho Contract.");
        }
        if (c.Status == ContractStatus.Active && !c.InDispute && c.Milestones.Count > 0 &&
            c.Milestones.All(x => x.Status == MilestoneStatus.Released))
        {
            c.Status = ContractStatus.Completed;
            db.AddOutbox(new ContractFinancialEvent(FundEventKind.ContractCompleted, c.Id, c.EmployerId, c.FreelancerId)
                { CorrelationId = evt.CorrelationId });
        }
        db.FinancialReceipts.Add(new ContractFinancialReceipt { EventId = evt.EventId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task ConfirmCaseAsync(ContractEntity c, ContractFinancialEvent evt, CancellationToken ct)
    {
        var item = await db.Cases.Include(x => x.Entries).SingleOrDefaultAsync(x => x.Id == evt.CaseId && x.ContractId == c.Id, ct);
        if (item is null || !item.IsOpen || evt.CommandId is null || item.PendingCommandId != evt.CommandId) return;
        item.PendingCommandId = null;
        if (!evt.Applied)
        {
            item.PaymentError = evt.Reason;
            ContractCases.Audit(item, null, "PaymentRejected", evt.Reason ?? "Payment từ chối yêu cầu.");
            if (evt.Action is FinancialCaseAction.RefundUnstarted or FinancialCaseAction.Hold)
            { item.Phase = CasePhase.Rejected; item.IsOpen = false; c.InDispute = false; }
            else if (item.Kind == CaseKind.Dispute) item.Phase = CasePhase.UnderReview;
            else if (evt.Action == FinancialCaseAction.Settle)
            {
                // Giữ hồ sơ ở trạng thái an toàn cho tới khi Payment xác nhận đã mở khóa.
                ContractCases.Send(db, item, FinancialCaseAction.Resume, evt.CorrelationId);
            }
            return;
        }

        ContractCases.Audit(item, null, "PaymentConfirmed", evt.Action?.ToString() ?? "");
        if (evt.Action == FinancialCaseAction.Hold)
        {
            if (item.Kind == CaseKind.Cancellation && item.AcceptedBy != null)
                ContractCases.Send(db, item, FinancialCaseAction.Settle, evt.CorrelationId);
            else item.Phase = CasePhase.UnderReview;
            return;
        }
        item.IsOpen = false;
        item.Phase = evt.Action == FinancialCaseAction.Resume && item.Kind == CaseKind.Cancellation ? CasePhase.Rejected : CasePhase.Resolved;
        c.InDispute = false;
        if (evt.Action == FinancialCaseAction.PayAndResume &&
            JsonSerializer.Deserialize<SettlementPlan>(item.PlanJson!) is { } plan)
        {
            foreach (var line in plan.Milestones)
            {
                var milestone = c.Milestones.Single(m => m.Id == line.MilestoneId);
                milestone.ApprovedAt = DateTime.UtcNow;
                milestone.Status = MilestoneStatus.Released;
            }
        }
        if (evt.Action is FinancialCaseAction.Settle or FinancialCaseAction.RefundUnstarted)
        {
            c.Status = ContractStatus.Cancelled;
            c.DepositHeld = false;
            ContractCases.Publish(db, item, FundEventKind.ContractCancelled, evt.CorrelationId);
        }
        if (item.Kind == CaseKind.Dispute) ContractCases.Publish(db, item, FundEventKind.DisputeResolved, evt.CorrelationId);
    }
}
