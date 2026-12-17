using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;

namespace Shared.Infrastructure.Ai;

public sealed class AiOptions
{
    public string Provider { get; set; } = "Mock";
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "gemini-3.5-flash-lite";
    public int TimeoutSeconds { get; set; } = 15;
    public bool UseGemini => string.Equals(Provider, "Gemini", StringComparison.OrdinalIgnoreCase)
                             && !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>AI lỗi / hết hạn mức / mạch hở: nơi gọi bắt lỗi này và cho người dùng tiếp tục làm tay.</summary>
public sealed class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IAiClient
{
    /// <param name="kind">Loại tác vụ, ví dụ "cv-extract" (MockAiClient dùng để chọn JSON mẫu).</param>
    /// <returns>Chuỗi JSON do AI trả về.</returns>
    Task<string> GenerateJsonAsync(string kind, string systemInstruction, string userContent, CancellationToken ct = default);
}

public sealed class MockAiClient : IAiClient
{
    public async Task<string> GenerateJsonAsync(string kind, string systemInstruction, string userContent, CancellationToken ct = default)
    {
        if (kind == "cv-extract") return CvSample;
        if (kind == "cv-mock-invalid") return "{";
        if (kind == "cv-mock-timeout")
        {
            await Task.Delay(350, ct);
            throw new AiUnavailableException("Hết thời gian chờ phản hồi Mock.");
        }
        if (kind is not ("cv-review" or "cv-chat")) return "{}";

        using var input = JsonDocument.Parse(userContent);
        var context = input.RootElement;
        var preferred = context.GetProperty("preferred").EnumerateArray().Select(x => x.GetString()!).ToArray();
        if (kind == "cv-review") return JsonSerializer.Serialize(new { actions = preferred.Take(3) });

        var question = context.GetProperty("question").GetString()!;
        var previous = context.GetProperty("history").EnumerateArray()
            .Where(turn => turn.GetProperty("Role").GetString() == "user")
            .Select(turn => turn.GetProperty("Text").GetString()!).Reverse();
        var action = ChatTopic(question);
        if (action is null && new[] { "ví dụ", "nữa", "tiếp", "thêm", "cụ thể", "ngắn", "chi tiết" }
            .Any(word => question.Contains(word, StringComparison.OrdinalIgnoreCase)))
            action = previous.Select(ChatTopic).FirstOrDefault(topic => topic is not null);

        if (question.Contains("ví dụ", StringComparison.OrdinalIgnoreCase) && action is "intro" or "experience")
            action += "-example";
        if (action is not null) return JsonSerializer.Serialize(new { actions = new[] { action } });
        return question.Contains("CV", StringComparison.OrdinalIgnoreCase) || question.Contains("hồ sơ", StringComparison.OrdinalIgnoreCase)
            ? JsonSerializer.Serialize(new { actions = preferred.Take(2) })
            : JsonSerializer.Serialize(new { actions = new[] { "scope" } });
    }

    private static string? ChatTopic(string text)
    {
        if (text.Contains("giới thiệu", StringComparison.OrdinalIgnoreCase)) return "intro";
        if (text.Contains("kỹ năng", StringComparison.OrdinalIgnoreCase)) return "skills";
        if (text.Contains("kết quả", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("thành tích", StringComparison.OrdinalIgnoreCase)) return "results";
        if (text.Contains("kinh nghiệm", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("dự án", StringComparison.OrdinalIgnoreCase)) return "experience";
        if (text.Contains("học vấn", StringComparison.OrdinalIgnoreCase)) return "education";
        return null;
    }

    private const string CvSample = """
    {"fullName":"Nguyễn Văn Mẫu","phone":"0901234567",
     "bio":"Lập trình viên .NET có 2 năm kinh nghiệm xây dựng ứng dụng web và API, quan tâm kiểm thử tự động và kiến trúc microservices.",
     "skills":["C#","ASP.NET Core","SQL Server","Blazor","Docker"],
     "experiences":[{"company":"Công ty ABC","position":"Lập trình viên .NET","startDate":"2023-01","endDate":null,"isCurrent":true,"description":"Phát triển REST API và giao diện Blazor cho hệ thống quản lý."}],
     "education":[{"school":"Đại học Quy Nhơn","major":"Công nghệ thông tin","degree":"Kỹ sư","startYear":2019,"endYear":2023}]}
    """;
}

/// <summary>Gọi Google Gemini REST (generateContent) với responseMimeType = application/json. Không log nội dung gửi/nhận.</summary>
public sealed class GeminiAiClient(
    HttpClient http, IOptions<AiOptions> options, IHttpContextAccessor accessor, ILogger<GeminiAiClient> log) : IAiClient
{
    public async Task<string> GenerateJsonAsync(string kind, string systemInstruction, string userContent, CancellationToken ct = default)
    {
        var o = options.Value;
        var correlationId = accessor.HttpContext?.TraceIdentifier ?? Activity.Current?.Id ?? Guid.NewGuid().ToString("N");
        var sw = Stopwatch.StartNew();
        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = systemInstruction } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = userContent } } } },
            generationConfig = new { responseMimeType = "application/json", temperature = 0.1 }
        };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"v1beta/models/{Uri.EscapeDataString(o.Model)}:generateContent") { Content = JsonContent.Create(body) };
            req.Headers.Add("x-goog-api-key", o.ApiKey);
            using var res = await http.SendAsync(req, ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("AI {Kind} lỗi HTTP {Status} sau {Ms}ms [CorrelationId={Cid}]", kind, (int)res.StatusCode, sw.ElapsedMilliseconds, correlationId);
                throw new AiUnavailableException($"AI trả về mã {(int)res.StatusCode}.");
            }
            var node = await res.Content.ReadFromJsonAsync<JsonNode>(cancellationToken: ct);
            var text = node?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(text))
                throw new AiUnavailableException("AI không trả về nội dung.");
            log.LogInformation("AI {Kind} OK model={Model} {Ms}ms outLen={Len} [CorrelationId={Cid}]", kind, o.Model, sw.ElapsedMilliseconds, text.Length, correlationId);
            return text;
        }
        catch (Exception ex) when (ex is HttpRequestException or ExecutionRejectedException or JsonException or InvalidOperationException)
        {
            log.LogWarning("AI {Kind} không khả dụng ({Type}) sau {Ms}ms [CorrelationId={Cid}]", kind, ex.GetType().Name, sw.ElapsedMilliseconds, correlationId);
            throw new AiUnavailableException("AI tạm thời không khả dụng.", ex);
        }
    }
}

public static class AiExtensions
{
    /// <summary>Đăng ký IAiClient. AI__Provider=Gemini + AI__ApiKey có giá trị thì dùng Gemini, ngược lại tự dùng Mock.</summary>
    public static IServiceCollection AddAiClient(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<AiOptions>(config.GetSection("AI"));
        services.AddHttpContextAccessor();
        var opt = config.GetSection("AI").Get<AiOptions>() ?? new AiOptions();
        if (!opt.UseGemini)
        {
            services.AddSingleton<IAiClient, MockAiClient>();
            return services;
        }
        var timeout = TimeSpan.FromSeconds(Math.Max(1, opt.TimeoutSeconds));
        services.AddHttpClient<IAiClient, GeminiAiClient>(c =>
        {
            c.BaseAddress = new Uri("https://generativelanguage.googleapis.com/");
            c.Timeout = Timeout.InfiniteTimeSpan; // timeout do pipeline Polly quản lý
        }).RedactLoggedHeaders(["x-goog-api-key"]).AddResilienceHandler("gemini", b =>
        {
            b.AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.FromMilliseconds(500), BackoffType = DelayBackoffType.Constant });
            b.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                SamplingDuration = TimeSpan.FromSeconds(30), MinimumThroughput = 3, FailureRatio = 0.5,
                BreakDuration = TimeSpan.FromSeconds(30)
            });
            b.AddTimeout(timeout);
        });
        return services;
    }
}
