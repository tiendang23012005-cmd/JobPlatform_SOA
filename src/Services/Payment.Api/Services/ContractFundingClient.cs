using System.Net;
using System.Net.Http.Headers;
using Shared.Contracts.Payments;

namespace Payment.Api.Services;

public sealed class ContractFundingClient(HttpClient http)
{
    public async Task<FundingTerms?> ReadAsync(Guid id, string authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/contracts/{id:D}/funding-terms");
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<FundingTerms>(ct)
            ?? throw new System.Text.Json.JsonException("Thiếu điều khoản ký quỹ.");
    }
}
