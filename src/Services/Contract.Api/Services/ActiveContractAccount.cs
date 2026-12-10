using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Polly;

namespace Contract.Api.Services;

public sealed class ActiveContractAccount(HttpClient identity, IConfiguration configuration) : IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (!Guid.TryParse(http.User.FindFirstValue("sub"), out var actor) ||
            !AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization, out var bearer))
        {
            context.Result = new UnauthorizedResult();
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/users/me");
        request.Headers.Authorization = bearer;
        try
        {
            if (!await IsActiveAsync(request, actor, http.User.FindFirstValue("role"), http.RequestAborted))
            {
                context.Result = new ObjectResult(new { error = "Tài khoản chưa xác minh hoặc không còn hoạt động." })
                    { StatusCode = StatusCodes.Status403Forbidden };
                return;
            }
        }
        catch (Exception ex) when (Unavailable(ex, http.RequestAborted))
        {
            context.Result = Retry(http.Response);
            return;
        }
        await next();
    }

    public async Task<bool> CheckPartyAsync(Guid partyId, string role, CancellationToken ct)
    {
        var key = configuration["InternalApi:Key"];
        if (string.IsNullOrWhiteSpace(key)) throw new HttpRequestException("Thiếu cấu hình xác thực nội bộ.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/users/internal/{partyId}/status");
        request.Headers.Add("X-Internal-Api-Key", key);
        return await IsActiveAsync(request, partyId, role, ct, internalRequest: true);
    }

    private async Task<bool> IsActiveAsync(HttpRequestMessage request, Guid actor, string? role, CancellationToken ct,
        bool internalRequest = false)
    {
        using var response = await identity.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound ||
            !internalRequest && response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            return false;
        response.EnsureSuccessStatusCode();
        var account = await response.Content.ReadFromJsonAsync<Account>(ct) ?? throw new JsonException();
        return account.Id == actor && account.Role == role && account.Status == "Active" && account.IsVerified;
    }

    public static bool Unavailable(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException or ExecutionRejectedException ||
        ex is OperationCanceledException && !ct.IsCancellationRequested;

    public static ObjectResult Retry(HttpResponse response)
    {
        response.Headers.RetryAfter = "10";
        return new ObjectResult(new { error = "Chưa kiểm tra được tài khoản. Vui lòng thử lại sau." })
            { StatusCode = StatusCodes.Status503ServiceUnavailable };
    }

    private record Account(Guid Id, string Role, string Status, bool IsVerified);
}
