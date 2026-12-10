using Contract.Api.Data;
using Contract.Api.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
namespace Contract.Api.Services;

public class ContractLifecycleService(IServiceScopeFactory scopes, IOptionsMonitor<ContractPolicyOptions> opt,
    ILogger<ContractLifecycleService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await ScanAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { log.LogWarning("Quét hợp đồng lỗi (sẽ thử lại): {Msg}", ex.Message); } // BR-20: không làm sập service
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, opt.CurrentValue.ScanIntervalSeconds)), ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    public async Task ScanAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContractDbContext>();
        var now = DateTime.UtcNow;

        var limit = now.AddDays(-opt.CurrentValue.AutoApproveDays);
        var candidates = await db.Contracts
            .Where(c => c.Status == ContractStatus.Draft && c.ExpiresAt <= now ||
                c.Status == ContractStatus.Active && !c.InDispute && c.PaymentDepositConfirmed &&
                c.Milestones.Any(m => m.Status == MilestoneStatus.Submitted && m.PaymentEscrowConfirmed && m.SubmittedAt <= limit))
            .Select(c => c.Id).ToListAsync(ct);
        foreach (var id in candidates)
        {
            using var work = scopes.CreateScope();
            var current = work.ServiceProvider.GetRequiredService<ContractDbContext>();
            await using var tx = await current.Database.BeginTransactionAsync(ct);
            await current.LockContractAsync(id, ct);
            var c = await current.Contracts.Include(x => x.Milestones).SingleAsync(x => x.Id == id, ct);
            if (c.Status == ContractStatus.Draft && c.ExpiresAt <= now) c.Status = ContractStatus.Expired;
            if (c.Status == ContractStatus.Active && !c.InDispute && c.PaymentDepositConfirmed)
                foreach (var m in c.Milestones.Where(m => m.Status == MilestoneStatus.Submitted &&
                    m.PaymentEscrowConfirmed && m.SubmittedAt <= limit))
                    ContractDomain.Approve(current, m, c, auto: true);
            await current.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
    }
}
