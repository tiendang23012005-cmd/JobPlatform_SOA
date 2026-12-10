using Microsoft.EntityFrameworkCore;
using Payment.Api.Data;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Outbox;

namespace Payment.Api.Services;

public sealed class FundingConflict(string message) : Exception(message);

public sealed class ContractFundsService(PaymentDbContext db)
{
    private static readonly Guid PlatformAccount = new("8996de54-3862-44a7-bd89-1f13a7cdfc9c");

    public async Task<ContractFundSummary> SummaryAsync(Guid contractId, CancellationToken ct)
    {
        var state = await db.ContractPaymentStates.AsNoTracking().SingleOrDefaultAsync(x => x.ContractId == contractId, ct);
        var funds = await Query(contractId).AsNoTracking().Select(x => new FundItem(x.Id, x.TargetId, x.Kind,
            x.Amount, x.Remaining, x.Status)).ToListAsync(ct);
        return new(state?.HoldCaseId != null, state?.Closed == true, funds);
    }

    public async Task<FundItem> FundAsync(FundingTerms terms, Guid user, FundKind kind, Guid target, string key,
        string correlation, CancellationToken ct)
    {
        if (user != (kind == FundKind.Escrow ? terms.EmployerId : terms.FreelancerId))
            throw new FundingConflict("Tài khoản không có quyền giữ khoản tiền này.");
        var milestone = kind == FundKind.Escrow ? terms.Milestones.SingleOrDefault(x => x.Id == target) : null;
        if (kind == FundKind.Escrow && milestone == null || kind == FundKind.Deposit && target != terms.ContractId)
            throw new FundingConflict("Khoản giữ tiền không thuộc hợp đồng.");
        var amount = milestone?.Amount ?? terms.DepositAmount;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockContractAsync(terms.ContractId, ct);
        await db.LockWalletAsync(user, ct);
        var priorKey = await db.FundingRequests.FindAsync([user, key], ct);
        var existing = await Query(terms.ContractId).SingleOrDefaultAsync(x => x.Kind == kind && x.TargetId == target, ct);
        if (priorKey is not null && priorKey.FundId != existing?.Id)
            throw new FundingConflict("Mã yêu cầu đã dùng cho khoản giữ tiền khác.");
        if (existing is not null)
        {
            if (priorKey is null)
            {
                db.FundingRequests.Add(new FundingRequest { UserId = user, Key = key, FundId = existing.Id });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            return Item(existing);
        }

        var state = await db.ContractPaymentStates.FindAsync([terms.ContractId], ct);
        if (!terms.CanFund || milestone?.CanFund == false || state?.Closed == true || state?.HoldCaseId != null)
            throw new FundingConflict("Hợp đồng hoặc milestone đang không cho phép giữ tiền.");
        if (!ContractMoney.IsWhole(amount) || amount <= 0 || !ContractMoney.ValidFee(terms.FeeRate) ||
            kind == FundKind.Deposit && amount > 2_000_000m)
            throw new FundingConflict("Số tiền hoặc mức phí của điều khoản đã ký không hợp lệ.");

        var wallet = await db.Wallets.SingleOrDefaultAsync(x => x.UserId == user, ct);
        if (wallet is null || wallet.Balance < amount) throw new FundingConflict("Số dư khả dụng không đủ.");
        var fund = new ContractFund
        {
            ContractId = terms.ContractId, TargetId = target, Kind = kind, Wallet = wallet,
            EmployerId = terms.EmployerId, FreelancerId = terms.FreelancerId, Version = terms.Version,
            FeeRate = terms.FeeRate, Amount = amount, Remaining = amount,
            Status = kind == FundKind.Escrow ? FundStatus.Funded : FundStatus.Held
        };
        db.ContractFunds.Add(fund);
        db.FundingRequests.Add(new FundingRequest { UserId = user, Key = key, FundId = fund.Id });
        Post(wallet, kind == FundKind.Escrow ? "EscrowFunded" : "DepositHeld", fund.Id, -amount, amount);
        Publish(fund, kind == FundKind.Escrow ? FundEventKind.EscrowFunded : FundEventKind.DepositHeld, amount, 0, correlation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Item(fund);
    }

    public Task ReleaseAsync(MilestoneApprovedEvent evt, CancellationToken ct) =>
        HandleAsync(evt.ContractId, evt.EventId, async state =>
        {
            if (state.Closed) return;
            var fund = await Query(evt.ContractId).SingleOrDefaultAsync(x => x.Kind == FundKind.Escrow && x.TargetId == evt.MilestoneId, ct);
            if (fund is null || fund.EmployerId != evt.EmployerId || fund.FreelancerId != evt.FreelancerId ||
                fund.Amount != evt.Amount || fund.FeeRate != evt.FeeRate)
                throw new InvalidOperationException("Sự kiện nghiệm thu không khớp khoản ký quỹ.");
            if (fund.Remaining == 0) return;
            if (state.HoldCaseId != null)
            {
                if (await db.DeferredPayouts.FindAsync([evt.MilestoneId], ct) is null)
                    db.DeferredPayouts.Add(new DeferredPayout { MilestoneId = evt.MilestoneId, ContractId = evt.ContractId, CorrelationId = evt.CorrelationId });
                return;
            }
            var wallets = await LockWalletsAsync(evt.EmployerId, evt.FreelancerId, ct);
            Release(fund, wallets, fund.Remaining, evt.CorrelationId);
        }, ct);

    public Task CompleteAsync(ContractFinancialEvent evt, CancellationToken ct) =>
        HandleAsync(evt.ContractId, evt.EventId, async state =>
        {
            if (state.Closed) return;
            if (state.HoldCaseId != null || await Query(evt.ContractId).AnyAsync(x => x.Kind == FundKind.Escrow && x.Remaining != 0, ct))
                throw new InvalidOperationException("Chưa thể hoàn cọc khi khoản ký quỹ hoặc tranh chấp còn mở.");
            var deposit = await Query(evt.ContractId).SingleOrDefaultAsync(x => x.Kind == FundKind.Deposit, ct);
            if (deposit is not null && deposit.Remaining > 0)
            {
                var wallets = await LockWalletsAsync(deposit.EmployerId, deposit.FreelancerId, ct);
                SettleDeposit(deposit, wallets, 0, evt.CorrelationId);
            }
            state.Closed = true;
        }, ct);

    public Task ApplyCaseAsync(FinancialCaseRequestedEvent evt, CancellationToken ct) =>
        HandleAsync(evt.ContractId, evt.EventId, async state =>
        {
            var funds = await Query(evt.ContractId).ToListAsync(ct);
            var error = CheckCase(state, funds, evt);
            if (error is null)
            {
                if (evt.Action == FinancialCaseAction.Hold) state.HoldCaseId = evt.CaseId;
                else if (evt.Action is FinancialCaseAction.Resume or FinancialCaseAction.PayAndResume)
                {
                    state.HoldCaseId = null;
                    var pending = await db.DeferredPayouts.Where(x => x.ContractId == evt.ContractId).ToListAsync(ct);
                    var allocations = evt.Plan?.Milestones ?? [];
                    if (pending.Count != 0 || allocations.Count != 0)
                    {
                        var wallets = await LockWalletsAsync(evt.EmployerId, evt.FreelancerId, ct);
                        foreach (var allocation in allocations)
                        {
                            var fund = funds.Single(x => x.Kind == FundKind.Escrow && x.TargetId == allocation.MilestoneId);
                            Release(fund, wallets, allocation.Payout, evt.CorrelationId);
                        }
                        foreach (var payout in pending)
                        {
                            var fund = funds.Single(x => x.Kind == FundKind.Escrow && x.TargetId == payout.MilestoneId);
                            if (fund.Remaining > 0) Release(fund, wallets, fund.Remaining, payout.CorrelationId);
                        }
                        db.DeferredPayouts.RemoveRange(pending);
                    }
                }
                else
                {
                    var held = funds.Where(x => x.Remaining > 0).ToArray();
                    var plan = evt.Plan;
                    if (held.Length != 0)
                    {
                        var wallets = await LockWalletsAsync(evt.EmployerId, evt.FreelancerId, ct);
                        foreach (var fund in held)
                        {
                            if (fund.Kind == FundKind.Deposit) SettleDeposit(fund, wallets, plan?.DepositForfeit ?? 0, evt.CorrelationId);
                            else
                            {
                                var payout = plan?.Milestones.FirstOrDefault(x => x.MilestoneId == fund.TargetId)?.Payout ?? 0;
                                if (payout > 0) Release(fund, wallets, payout, evt.CorrelationId);
                                if (fund.Remaining > 0) Refund(fund, wallets[fund.EmployerId], payout > 0, evt.CorrelationId);
                            }
                        }
                    }
                    db.DeferredPayouts.RemoveRange(await db.DeferredPayouts.Where(x => x.ContractId == evt.ContractId).ToListAsync(ct));
                    state.Closed = state.Cancelled = true;
                    state.HoldCaseId = null;
                }
            }
            db.AddOutbox(new ContractFinancialEvent(FundEventKind.FinancialCaseConfirmed,
                evt.ContractId, evt.EmployerId, evt.FreelancerId, CaseId: evt.CaseId, Action: evt.Action,
                Applied: error is null, Reason: error, CommandId: evt.EventId) { CorrelationId = evt.CorrelationId });
        }, ct);

    private static string? CheckCase(ContractPaymentState state, List<ContractFund> funds, FinancialCaseRequestedEvent evt)
    {
        if (state.Closed) return "Hợp đồng đã quyết toán.";
        if (funds.Any(x => x.EmployerId != evt.EmployerId || x.FreelancerId != evt.FreelancerId))
            return "Khoản giữ tiền không khớp hai bên hợp đồng.";
        if (evt.Action == FinancialCaseAction.RefundUnstarted)
            return state.HoldCaseId != null || funds.Count != 0 ? "Đã phát sinh giữ tiền, cần thỏa thuận hoặc quyết định." : null;
        if (evt.Action == FinancialCaseAction.Hold)
            return state.HoldCaseId != null && state.HoldCaseId != evt.CaseId ? "Hợp đồng đang giữ tiền cho hồ sơ khác." : null;
        if (state.HoldCaseId != evt.CaseId) return "Chưa xác nhận giữ tiền cho hồ sơ này.";
        if (evt.Action == FinancialCaseAction.Resume) return null;
        if (evt.Action is not (FinancialCaseAction.Settle or FinancialCaseAction.PayAndResume) ||
            evt.Plan is not { } plan || plan.Milestones is null || plan.Milestones.Any(x => x is null))
            return "Thiếu phương án quyết toán.";
        if (!ContractMoney.IsWhole(plan.DepositForfeit) || plan.DepositForfeit > (funds.SingleOrDefault(x => x.Kind == FundKind.Deposit)?.Remaining ?? 0) ||
            plan.Milestones.Select(x => x.MilestoneId).Distinct().Count() != plan.Milestones.Count ||
            plan.Milestones.Any(x => !ContractMoney.IsWhole(x.Payout) || x.Payout >
                (funds.SingleOrDefault(f => f.Kind == FundKind.Escrow && f.TargetId == x.MilestoneId)?.Remaining ?? 0)))
            return "Phương án vượt số tiền còn giữ hoặc có milestone trùng.";
        if (evt.Action == FinancialCaseAction.PayAndResume &&
            (plan.DepositForfeit != 0 || plan.Milestones.Count == 0 ||
             plan.Milestones.Any(x => !funds.Any(f => f.Kind == FundKind.Escrow && f.TargetId == x.MilestoneId &&
                 x.Payout > 0 && x.Payout == f.Remaining && x.Payout == f.Amount))))
            return "Cần nghiệm thu toàn bộ một milestone đã ký quỹ và không khấu trừ tiền cọc.";
        return null;
    }

    private async Task HandleAsync(Guid contractId, Guid eventId, Func<ContractPaymentState, Task> action, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockContractAsync(contractId, ct);
        if (await db.FinancialReceipts.FindAsync([eventId], ct) is not null) return;
        var state = await db.ContractPaymentStates.FindAsync([contractId], ct);
        if (state is null)
        {
            state = new ContractPaymentState { ContractId = contractId };
            db.ContractPaymentStates.Add(state);
        }
        await action(state);
        db.FinancialReceipts.Add(new FinancialReceipt { EventId = eventId });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private async Task<Dictionary<Guid, Wallet>> LockWalletsAsync(Guid employer, Guid freelancer, CancellationToken ct)
    {
        var ids = new[] { employer, freelancer, PlatformAccount }.Distinct().Order().ToArray();
        foreach (var id in ids) await db.LockWalletAsync(id, ct);
        var wallets = await db.Wallets.Where(x => ids.Contains(x.UserId)).ToDictionaryAsync(x => x.UserId, ct);
        foreach (var id in ids.Where(id => !wallets.ContainsKey(id)))
        {
            var wallet = new Wallet { UserId = id };
            db.Wallets.Add(wallet);
            wallets[id] = wallet;
        }
        return wallets;
    }

    private void Release(ContractFund fund, Dictionary<Guid, Wallet> wallets, decimal amount, string correlation)
    {
        var fee = ContractMoney.Fee(amount, fund.FeeRate);
        Post(wallets[fund.EmployerId], "EscrowReleased", fund.Id, 0, -amount);
        if (amount > fee) Post(wallets[fund.FreelancerId], "MilestonePayout", fund.Id, amount - fee, 0);
        if (fee > 0) Post(wallets[PlatformAccount], "PlatformFee", fund.Id, fee, 0);
        fund.Remaining -= amount;
        if (fund.Remaining == 0) fund.Status = FundStatus.Released;
        Publish(fund, FundEventKind.PaymentCompleted, amount, fee, correlation);
    }

    private void Refund(ContractFund fund, Wallet wallet, bool partialRelease, string correlation)
    {
        var amount = fund.Remaining;
        Post(wallet, "EscrowRefunded", fund.Id, amount, -amount);
        fund.Remaining = 0;
        fund.Status = partialRelease ? FundStatus.Settled : FundStatus.Refunded;
        Publish(fund, FundEventKind.EscrowRefunded, amount, 0, correlation);
    }

    private void SettleDeposit(ContractFund fund, Dictionary<Guid, Wallet> wallets, decimal forfeit, string correlation)
    {
        var refund = fund.Remaining - forfeit;
        if (refund > 0)
        {
            Post(wallets[fund.FreelancerId], "DepositRefunded", fund.Id, refund, -refund);
            Publish(fund, FundEventKind.DepositRefunded, refund, 0, correlation);
        }
        if (forfeit > 0)
        {
            Post(wallets[fund.FreelancerId], "DepositForfeited", fund.Id, 0, -forfeit);
            Post(wallets[fund.EmployerId], "DepositAwarded", fund.Id, forfeit, 0);
            Publish(fund, FundEventKind.DepositForfeited, forfeit, 0, correlation);
        }
        fund.Remaining = 0;
        fund.Status = forfeit == 0 ? FundStatus.Refunded : FundStatus.Settled;
    }

    private void Post(Wallet wallet, string type, Guid id, decimal available, decimal locked)
    {
        if (!ContractMoney.IsWhole(wallet.Balance + available) || !ContractMoney.IsWhole(wallet.LockedBalance + locked))
            throw new InvalidOperationException("Bút toán vượt số dư hoặc giới hạn ví.");
        wallet.Balance += available;
        wallet.LockedBalance += locked;
        db.Transactions.Add(new WalletTransaction { Wallet = wallet, Type = type, RefId = id,
            Amount = Math.Max(Math.Abs(available), Math.Abs(locked)), AvailableDelta = available, LockedDelta = locked,
            IdempotencyKey = $"fund:{id:D}:{type}" });
    }

    private void Publish(ContractFund fund, FundEventKind kind, decimal amount, decimal fee, string correlation) =>
        db.AddOutbox(new ContractFinancialEvent(kind, fund.ContractId, fund.EmployerId, fund.FreelancerId,
            fund.TargetId, amount, fee) { CorrelationId = correlation });

    private IQueryable<ContractFund> Query(Guid id) => db.ContractFunds.Where(x => x.ContractId == id);
    private static FundItem Item(ContractFund x) => new(x.Id, x.TargetId, x.Kind, x.Amount, x.Remaining, x.Status);
}
