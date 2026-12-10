
using System.Net;
using System.Net.Http.Json;

namespace Notification.Api.Services;

public interface IIdentityEmailClient
{
    Task<string?> GetEmailAsync(Guid userId, CancellationToken ct);
    Task<Guid[]> GetAdminIdsAsync(CancellationToken ct);
}

public class IdentityEmailClient(
    HttpClient httpClient,
    IConfiguration configuration) : IIdentityEmailClient
{
    public async Task<string?> GetEmailAsync(
        Guid userId,
        CancellationToken ct)
    {
        var key = configuration["InternalApi:Key"];

        if (string.IsNullOrWhiteSpace(key))
        {
            throw new InvalidOperationException(
                "Chưa cấu hình InternalApi:Key.");
        }

        using var request = Request($"api/v1/users/internal/{userId}/email", key);
        using var response = await httpClient.SendAsync(request, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<EmailResponse>(
            cancellationToken: ct);

        return result?.Email;
    }

    public async Task<Guid[]> GetAdminIdsAsync(CancellationToken ct)
    {
        using var request = Request("api/v1/users/internal/notification-admins", configuration["InternalApi:Key"]);
        using var response = await httpClient.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Guid[]>(cancellationToken: ct) ?? [];
    }

    private static HttpRequestMessage Request(string path, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Chưa cấu hình InternalApi:Key.");
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Internal-Api-Key", key);
        return request;
    }

    private sealed class EmailResponse
    {
        public string? Email { get; set; }
    }
}
