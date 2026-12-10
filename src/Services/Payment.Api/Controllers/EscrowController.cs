using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Payment.Api.Services;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Extensions;

namespace Payment.Api.Controllers;

[ApiController, Route("api/v1/escrow"), Authorize(Policy = Policies.VerifiedUser)]
[ServiceFilter(typeof(WalletAccountFilter))]
public sealed class EscrowController(ContractFundingClient contracts, ContractFundsService funds) : ControllerBase
{
    [HttpGet("{contractId:guid}")]
    public Task<IActionResult> Summary(Guid contractId, CancellationToken ct) =>
        WithTerms(contractId, async _ => Ok(await funds.SummaryAsync(contractId, ct)), ct);

    [HttpPost("{contractId:guid}/milestones/{milestoneId:guid}"), Authorize(Policy = Policies.EmployerOnly)]
    public Task<IActionResult> Fund(Guid contractId, Guid milestoneId, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        Hold(contractId, milestoneId, key, FundKind.Escrow, ct);

    [HttpPost("{contractId:guid}/deposit"), Authorize(Policy = Policies.FreelancerOnly)]
    public Task<IActionResult> Deposit(Guid contractId, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken ct) =>
        Hold(contractId, contractId, key, FundKind.Deposit, ct);

    private Task<IActionResult> Hold(Guid contractId, Guid target, string? key, FundKind kind, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > TopUpRequest.MaxKeyLength || key.Trim() != key)
            return Task.FromResult<IActionResult>(BadRequest(new { error = "Cần Idempotency-Key hợp lệ." }));
        return WithTerms(contractId, async terms =>
        {
            var user = Guid.Parse(User.FindFirstValue("sub")!);
            if (user != (kind == FundKind.Escrow ? terms.EmployerId : terms.FreelancerId)) return Forbid();
            try { return Ok(await funds.FundAsync(terms, user, kind, target, key, HttpContext.TraceIdentifier, ct)); }
            catch (FundingConflict ex) { return Conflict(new { error = ex.Message }); }
        }, ct);
    }

    private async Task<IActionResult> WithTerms(Guid contractId, Func<FundingTerms, Task<IActionResult>> action, CancellationToken ct)
    {
        FundingTerms? terms;
        try { terms = await contracts.ReadAsync(contractId, Request.Headers.Authorization.ToString(), ct); }
        catch (Exception ex) when (ex is HttpRequestException or Polly.ExecutionRejectedException or System.Text.Json.JsonException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Response.Headers.RetryAfter = "5";
            return StatusCode(503, new { error = "Chưa lấy được điều khoản hợp đồng. Hãy thử lại sau." });
        }
        return terms is null || terms.ContractId != contractId ? NotFound() : await action(terms);
    }
}
