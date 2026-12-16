using Identity.Api.Data;
using Identity.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Shared.Contracts.Constants;
using Shared.Infrastructure.Ai;
using Shared.Infrastructure.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddSwaggerWithJwt();
builder.Services.AddDbContext<IdentityDbContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddHealthChecks().AddDbContextCheck<IdentityDbContext>();

builder.Services.AddJobPlatformAuth(builder.Configuration);
builder.Services.AddSingleton<JwtTokenService>();
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddAiClient(builder.Configuration);
builder.Services.AddOptions<CvAiOptions>().BindConfiguration("AI:CvReview")
    .Validate(o => o.ReviewsPerDay is >= 1 and <= 100 && o.ChatsPerDay is >= 1 and <= 100, "Hạn mức CV phải từ 1 đến 100 lượt.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<CvAiQuota>();
builder.Services.AddScoped<CvFeedback>();
builder.Services.AddHttpClient<CvJobClient>(http =>
{
    var address = builder.Configuration["Services:Job"];
    if (Uri.TryCreate(address, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
        http.BaseAddress = url;
    http.Timeout = TimeSpan.FromSeconds(6);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
.RedactLoggedHeaders(["Authorization"])
.AddResilienceHandler("cv-job-summary", pipeline =>
{
    pipeline.AddRetry(new HttpRetryStrategyOptions { MaxRetryAttempts = 1, Delay = TimeSpan.FromMilliseconds(200) });
    pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
    {
        MinimumThroughput = 4, SamplingDuration = TimeSpan.FromSeconds(20),
        BreakDuration = TimeSpan.FromSeconds(15), FailureRatio = 0.5
    });
    pipeline.AddTimeout(TimeSpan.FromSeconds(2));
});
builder.Services.AddOutboxPublisher<IdentityDbContext>();

var app = builder.Build();

// Áp dụng migration và tạo tài khoản Admin mặc định. Tắt khi chạy "dotnet ef" bằng Database__AutoMigrate=false.
if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
    var log = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    for (var i = 1; i <= 10; i++)
    {
        try
        {
            db.Database.Migrate();
            if (!db.Users.Any(u => u.Role == Roles.Admin))
            {
                db.Users.Add(new User
                {
                    Email = app.Configuration["Seed:AdminEmail"]!.ToLowerInvariant(),
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(app.Configuration["Seed:AdminPassword"]!),
                    Role = Roles.Admin, IsVerified = true, Status = UserStatus.Active,
                    Profile = new Profile { FullName = "Quản trị viên" }
                });
                db.SaveChanges();
            }
            break;
        }
        catch (Exception ex)
        {
            log.LogWarning("Chưa khởi tạo được CSDL (lần {Try}/10): {Msg}", i, ex.Message);
            Thread.Sleep(3000);
        }
    }
}

app.UseSwagger();
app.UseSwaggerUI();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/health");
app.Run();
