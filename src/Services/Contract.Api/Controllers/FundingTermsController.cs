using System.Security.Claims;
using Contract.Api.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts.Constants;
using Shared.Contracts.Payments;

namespace Contract.Api.Controllers;

[ApiController, Authorize, Route("api/v1/contracts/{id:guid}/funding-terms")]
public sealed class FundingTermsController(ContractDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<FundingTerms>> Get(Guid id, CancellationToken ct)
    {
        if (!Guid.TryParse(User.FindFirstValue("sub"), out var user)) return Unauthorized();
        var c = await db.Contracts.AsNoTracking().Include(x => x.Versions).Include(x => x.Milestones)
            .SingleOrDefaultAsync(x => x.Id == id, ct);
        if (c is null || (user != c.EmployerId && user != c.FreelancerId && !User.IsInRole(Roles.Admin))) return NotFound();
        var signed = c.Versions.Any(x => x.Version == c.CurrentVersion && x.EmployerConfirmedAt != null && x.FreelancerConfirmedAt != null);
        return new FundingTerms(id, c.CurrentVersion, c.EmployerId, c.FreelancerId, c.FeeRate, c.DepositAmount,
            signed && c.Status == ContractStatus.Active && !c.InDispute,
            c.Milestones.Select(m => new FundingMilestone(m.Id, m.Amount,
                m.Status == MilestoneStatus.Pending || m.Status == MilestoneStatus.Funded && !m.PaymentEscrowConfirmed)).ToList());
    }
}
