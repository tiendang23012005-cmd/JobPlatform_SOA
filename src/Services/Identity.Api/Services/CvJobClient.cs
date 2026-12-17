using System.Net;
using System.Net.Http.Headers;
using Polly;

namespace Identity.Api.Services;

public sealed record CvJobSummary(Guid Id, string Title, IReadOnlyList<string> Skills, string Description);

public sealed class CvJobUnavailableException : Exception;

public sealed class CvJobClient(HttpClient http)
{
    public async Task<CvJobSummary?> GetAsync(Guid id, string accessToken, CancellationToken ct)
    {
        if (http.BaseAddress is null) throw new CvJobUnavailableException();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/v1/jobs/{id:D}/summary");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
            if (!response.IsSuccessStatusCode) throw new CvJobUnavailableException();
            var summary = await response.Content.ReadFromJsonAsync<CvJobSummary>(cancellationToken: ct);
            if (summary is null || summary.Id != id || string.IsNullOrWhiteSpace(summary.Title) ||
                summary.Skills is null || summary.Skills.Any(string.IsNullOrWhiteSpace) || summary.Description is null)
                throw new CvJobUnavailableException();
            return summary;
        }
        catch (Exception ex) when (ex is HttpRequestException or ExecutionRejectedException or System.Text.Json.JsonException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new CvJobUnavailableException();
        }
    }
}
