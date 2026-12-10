using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Contract.Api.Data;
using Contract.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Constants;
using Shared.Contracts.Contracts;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.Outbox;

namespace Contract.Api.Controllers;

public record OpenCaseRequest(Guid ContractId, CaseKind? Kind, Guid? MilestoneId,
    string? Category, string? Reason, string? Description, string? EvidenceUrl, bool Unilateral, SettlementPlan? Plan);
public record CaseProposalRequest([Required, StringLength(1000)] string Reason, int Version, SettlementPlan Plan);
public record CaseResponseRequest(int Version, bool Accept, [Required, StringLength(1000)] string Reason);
public record CaseEvidenceRequest([Required, StringLength(4000)] string Description, [Required] string Url);
public record EvidenceRequest([Required, StringLength(1000)] string Reason, [Range(1, 30)] int Days);
public record CaseDecisionRequest([Required, StringLength(1000)] string Reason, bool Continue, SettlementPlan? Plan);

[ApiController, Authorize(Policy = Policies.VerifiedUser), ServiceFilter(typeof(ActiveContractAccount)), Route("api/v1/disputes")]
public sealed class DisputesController(ContractDbContext db) : ControllerBase
{
    private Guid Actor => Guid.Parse(User.FindFirstValue("sub")!);
    private bool IsAdmin => User.IsInRole(Roles.Admin);
    private string Correlation => HttpContext.TraceIdentifier;

    [HttpGet]
    public async Task<IActionResult> List(Guid? contractId, bool openOnly = false, CancellationToken ct = default)
    {
        var actor = Actor;
        var admin = IsAdmin;
        return Ok(await db.Cases.AsNoTracking()
            .Where(x => (admin || x.Contract.EmployerId == actor || x.Contract.FreelancerId == actor) &&
                (contractId == null || x.ContractId == contractId) && (!openOnly || x.IsOpen))
            .OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new
            {
                x.Id, x.ContractId, x.Contract.Title, x.Kind, x.Category, x.Phase, x.Version, x.CreatedAt, x.PaymentError
            }).ToListAsync(ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var item = await db.Cases.AsNoTracking().Include(x => x.Contract).ThenInclude(c => c.Versions)
            .Include(x => x.Contract).ThenInclude(c => c.Milestones).ThenInclude(m => m.Updates)
            .Include(x => x.Contract).ThenInclude(c => c.Milestones).ThenInclude(m => m.Submissions)
            .Include(x => x.Entries).AsSplitQuery().SingleOrDefaultAsync(x => x.Id == id, ct);
        return item is null || !IsAdmin && !IsParticipant(item.Contract) ? NotFound() : Ok(View(item));
    }

    [HttpPost, Authorize(Roles = Roles.Employer + "," + Roles.Freelancer)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Open(OpenCaseRequest r, CancellationToken ct)
    {
        if (r.ContractId == Guid.Empty) ModelState.AddModelError("contractId", OpenCaseValidation.ContractId);
        if (r.Kind is null || !Enum.IsDefined(r.Kind.Value)) ModelState.AddModelError("kind", OpenCaseValidation.Kind);
        if (r.MilestoneId == Guid.Empty) ModelState.AddModelError("milestoneId", OpenCaseValidation.MilestoneId);
        AddInputError("category", OpenCaseRules.CategoryError(r.Category));
        AddInputError("reason", OpenCaseRules.ReasonError(r.Reason));
        AddInputError("description", OpenCaseRules.DescriptionError(r.Description));
        AddInputError("evidenceUrl", OpenCaseRules.EvidenceUrlError(r.EvidenceUrl));
        if (!ModelState.IsValid) return ValidationProblem(title: OpenCaseValidation.Title, modelStateDictionary: ModelState);

        var kind = r.Kind!.Value;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockContractAsync(r.ContractId, ct);
        var c = await db.Contracts.Include(x => x.Milestones).SingleOrDefaultAsync(x => x.Id == r.ContractId, ct);
        if (c is null || !IsParticipant(c)) return NotFound(new { error = "Không tìm thấy hợp đồng." });
        if (r.MilestoneId is Guid milestoneId && !c.Milestones.Any(x => x.Id == milestoneId))
        {
            ModelState.AddModelError("milestoneId", "Milestone đã chọn không thuộc hợp đồng này.");
            return ValidationProblem(title: OpenCaseValidation.Title, modelStateDictionary: ModelState);
        }
        if (c.Status != ContractStatus.Active)
            return Conflict(new { error = "Chỉ mở hồ sơ khi hợp đồng đang hiệu lực." });
        if (c.InDispute || await db.Cases.AnyAsync(x => x.ContractId == c.Id && x.IsOpen, ct))
            return Conflict(new { error = "Hợp đồng đã có hồ sơ đang xử lý. Vui lòng mở hồ sơ hiện có." });
        if (kind == CaseKind.Cancellation && (r.Unilateral
                ? c.DepositHeld || c.Milestones.Any(m => m.Status != MilestoneStatus.Pending)
                : !ContractCases.ValidPlan(c, r.Plan)))
            return Conflict(new { error = "Cần thỏa thuận hợp lệ hoặc mở tranh chấp khi hợp đồng đã giữ tiền hay bắt đầu." });
        var item = new ContractCase { Contract = c, ContractId = c.Id, MilestoneId = r.MilestoneId, OpenedBy = Actor,
            Kind = kind, Category = r.Category!.Trim(), Reason = r.Reason!.Trim(), Description = r.Description?.Trim() ?? "",
            PlanJson = kind == CaseKind.Cancellation && !r.Unilateral ? JsonSerializer.Serialize(r.Plan) : null,
            ProposedBy = Actor, Phase = CasePhase.Proposed };
        db.Cases.Add(item);
        var evidenceUrl = string.IsNullOrWhiteSpace(r.EvidenceUrl) ? null : r.EvidenceUrl.Trim();
        ContractCases.Audit(item, Actor, "Opened", item.Reason, evidenceUrl);
        if (kind == CaseKind.Dispute)
        {
            ContractCases.Send(db, item, FinancialCaseAction.Hold, Correlation);
            ContractCases.Publish(db, item, FundEventKind.DisputeOpened, Correlation);
        }
        else if (r.Unilateral) ContractCases.Send(db, item, FinancialCaseAction.RefundUnstarted, Correlation);
        else NotifyCancellationProposal(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return CreatedAtAction(nameof(Detail), new { id = item.Id }, View(item));
    }

    private void AddInputError(string field, string? error)
    {
        if (error is not null) ModelState.AddModelError(field, error);
    }

    [HttpPut("{id:guid}/proposal")]
    public Task<IActionResult> Propose(Guid id, CaseProposalRequest r, CancellationToken ct) => Change(id, false, item =>
    {
        if (item.Kind != CaseKind.Cancellation || item.Phase != CasePhase.Proposed || r.Version != item.Version ||
            !ContractCases.ValidPlan(item.Contract, r.Plan)) return Conflict();
        item.Version++;
        item.ProposedBy = Actor;
        item.AcceptedBy = null;
        item.PlanJson = JsonSerializer.Serialize(r.Plan);
        ContractCases.Audit(item, Actor, "Proposed", r.Reason);
        NotifyCancellationProposal(item);
        return null;
    }, ct);

    private void NotifyCancellationProposal(ContractCase item)
    {
        var recipient = item.Contract.EmployerId == Actor ? item.Contract.FreelancerId : item.Contract.EmployerId;
        db.AddOutbox(new CancellationProposedEvent(item.ContractId, item.Id, recipient) { CorrelationId = Correlation });
    }

    [HttpPost("{id:guid}/respond")]
    public Task<IActionResult> Respond(Guid id, CaseResponseRequest r, CancellationToken ct) => Change(id, false, item =>
    {
        if (item.Kind != CaseKind.Cancellation || item.Phase != CasePhase.Proposed || r.Version != item.Version ||
            item.ProposedBy == Actor || item.PlanJson is null) return Conflict();
        if (r.Accept)
        {
            item.AcceptedBy = Actor;
            ContractCases.Send(db, item, FinancialCaseAction.Hold, Correlation);
        }
        else { item.IsOpen = false; item.Phase = CasePhase.Rejected; }
        ContractCases.Audit(item, Actor, r.Accept ? "Accepted" : "Rejected", r.Reason);
        return null;
    }, ct);

    [HttpPost("{id:guid}/evidence")]
    public Task<IActionResult> AddEvidence(Guid id, CaseEvidenceRequest r, CancellationToken ct) => Change(id, false, item =>
    {
        if (item.Kind != CaseKind.Dispute || item.Phase is not (CasePhase.UnderReview or CasePhase.AwaitingEvidence) ||
            item.EvidenceDueAt < DateTimeOffset.UtcNow || !ContractCases.ValidEvidence(r.Url)) return BadRequest();
        ContractCases.Audit(item, Actor, "EvidenceAdded", r.Description, r.Url);
        item.Phase = CasePhase.UnderReview;
        return null;
    }, ct);

    [HttpPost("{id:guid}/request-evidence"), Authorize(Policy = Policies.AdminOnly)]
    public Task<IActionResult> RequestEvidence(Guid id, EvidenceRequest r, CancellationToken ct) => Change(id, true, item =>
    {
        if (item.Kind != CaseKind.Dispute || item.Phase is not (CasePhase.UnderReview or CasePhase.AwaitingEvidence)) return Conflict();
        item.EvidenceDueAt = DateTimeOffset.UtcNow.AddDays(r.Days);
        item.Phase = CasePhase.AwaitingEvidence;
        ContractCases.Audit(item, Actor, "EvidenceRequested", r.Reason);
        return null;
    }, ct);

    [HttpPost("{id:guid}/decision"), Authorize(Policy = Policies.AdminOnly)]
    public Task<IActionResult> Decide(Guid id, CaseDecisionRequest r, CancellationToken ct) => Change(id, true, item =>
    {
        var canDecide = item.Phase == CasePhase.UnderReview ||
            item.Phase == CasePhase.AwaitingEvidence && item.EvidenceDueAt <= DateTimeOffset.UtcNow;
        var approveAndResume = r.Continue && r.Plan is not null;
        if (item.Kind != CaseKind.Dispute || !canDecide ||
            !r.Continue && !ContractCases.ValidPlan(item.Contract, r.Plan) ||
            approveAndResume && !CanApprove(item.Contract, r.Plan!))
            return Conflict(new { error = "Chưa thể quyết định hoặc phương án phân bổ không hợp lệ." });
        item.Version++;
        item.PlanJson = r.Plan is null ? null : JsonSerializer.Serialize(r.Plan);
        ContractCases.Audit(item, Actor, "AdminDecision", r.Reason);
        var action = approveAndResume ? FinancialCaseAction.PayAndResume
            : r.Continue ? FinancialCaseAction.Resume : FinancialCaseAction.Settle;
        ContractCases.Send(db, item, action, Correlation);
        return null;
    }, ct);

    private static bool CanApprove(ContractEntity contract, SettlementPlan plan) =>
        contract.PaymentDepositConfirmed && plan.DepositForfeit == 0 && plan.Milestones is { Count: > 0 } &&
        plan.Milestones.All(x => x is not null) &&
        plan.Milestones.Select(x => x.MilestoneId).Distinct().Count() == plan.Milestones.Count &&
        plan.Milestones.All(x => contract.Milestones.Any(m => m.Id == x.MilestoneId &&
            m.Status == MilestoneStatus.Submitted && m.PaymentEscrowConfirmed && m.Amount == x.Payout));

    private async Task<IActionResult> Change(Guid id, bool admin, Func<ContractCase, IActionResult?> change, CancellationToken ct)
    {
        var contractId = await db.Cases.Where(x => x.Id == id).Select(x => (Guid?)x.ContractId).SingleOrDefaultAsync(ct);
        if (contractId is null) return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.LockContractAsync(contractId.Value, ct);
        var item = await db.Cases.Include(x => x.Contract).ThenInclude(x => x.Milestones).Include(x => x.Entries)
            .SingleAsync(x => x.Id == id, ct);
        if (admin ? !IsAdmin : !IsParticipant(item.Contract)) return NotFound();
        if (!item.IsOpen) return Conflict();
        var err = change(item);
        if (err != null) return err;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Ok(View(item));
    }

    private bool IsParticipant(ContractEntity c) => c.EmployerId == Actor || c.FreelancerId == Actor;

    private static object View(ContractCase x) => new
    {
        x.Id, x.ContractId, x.MilestoneId, x.OpenedBy, x.Kind, x.Category, x.Reason, x.Description, x.Phase,
        x.IsOpen, x.Version, x.ProposedBy, x.AcceptedBy, x.PlanJson, x.PaymentError, x.CreatedAt, x.EvidenceDueAt,
        Entries = x.Entries.OrderBy(e => e.CreatedAt).Select(e => new
            { e.ActorId, e.Action, e.Reason, e.EvidenceUrl, e.Version, e.PlanJson, e.CreatedAt }),
        x.Contract.Title, x.Contract.EmployerId, x.Contract.FreelancerId, x.Contract.DepositAmount, x.Contract.CurrentVersion,
        x.Contract.FeeRate, x.Contract.TotalAmount,
        SignedTerms = x.Contract.Versions.FirstOrDefault(v => v.Version == x.Contract.CurrentVersion &&
            v.EmployerConfirmedAt != null && v.FreelancerConfirmedAt != null)?.Snapshot,
        Milestones = x.Contract.Milestones.Select(m => new { m.Id, m.Title, m.Status, m.Amount, m.Updates, m.Submissions })
    };
}
