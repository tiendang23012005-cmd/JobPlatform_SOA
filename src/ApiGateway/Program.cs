using System.Globalization;
using System.Threading.RateLimiting;
using Shared.Infrastructure.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));
builder.Services.AddJobPlatformAuth(builder.Configuration);

builder.Services.AddCors(o => o.AddPolicy("blazor", p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
    .AllowAnyHeader()
    .AllowAnyMethod()
    .WithExposedHeaders("Retry-After")));

// BR-19: người dùng có JWT hợp lệ được giới hạn theo tài khoản, khách theo IP kết nối.
var permitLimit = Math.Max(1, builder.Configuration.GetValue("RateLimiting:PermitLimit", 100));
var windowSeconds = Math.Max(1, builder.Configuration.GetValue("RateLimiting:WindowSeconds", 60));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("api", context => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: context.User.Identity?.IsAuthenticated == true &&
            Guid.TryParse(context.User.FindFirst("sub")?.Value, out var userId) && userId != Guid.Empty
                ? $"user:{userId:D}" : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromSeconds(windowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.OnRejected = async (context, ct) =>
    {
        var http = context.HttpContext;
        var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry)
            ? Math.Max(1, (int)Math.Ceiling(retry.TotalSeconds)) : windowSeconds;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ApiGateway.RateLimit")
            .LogInformation("Từ chối yêu cầu theo giới hạn lưu lượng ({Route}, chờ {RetryAfterSeconds} giây).",
                http.GetEndpoint()?.DisplayName, seconds);
        await http.Response.WriteAsJsonAsync(new { error = "Thao tác quá nhanh, vui lòng thử lại sau." }, ct);
    };
});

var app = builder.Build();

app.UseCors("blazor");
app.UseAuthentication();
app.UseRateLimiter();
app.MapGet("/health", () => Results.Ok("gateway ok"));
app.MapReverseProxy().RequireRateLimiting("api");
app.Run();
