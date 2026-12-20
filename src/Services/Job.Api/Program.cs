
using Job.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using Job.Api.Data;
using Shared.Infrastructure.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Controllers và Swagger JWT
builder.Services.AddControllers();
builder.Services.AddSwaggerWithJwt();

// SQL Server
builder.Services.AddDbContext<JobDbContext>(o =>
    o.UseSqlServer(
        builder.Configuration.GetConnectionString("Default")));

// Health check
builder.Services.AddHealthChecks()
    .AddDbContextCheck<JobDbContext>();

// JWT Authentication và Authorization
builder.Services.AddJobPlatformAuth(builder.Configuration);

// RabbitMQ và Outbox
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<JobDbContext>();

// Identity API HTTP Client with Polly resilience
builder.Services
    .AddHttpClient<IdentityClient>(client =>
    {
        client.BaseAddress = new Uri(
            builder.Configuration["Services:Identity"]
            ?? "http://localhost:5001/");

        // Timeout được quản lý bởi Polly.
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddStandardResilienceHandler(options =>
    {
        // Retry
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(200);
        options.Retry.BackoffType = DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;

        // Timeout cho mỗi lần gọi
        options.AttemptTimeout.Timeout =
            TimeSpan.FromSeconds(3);

        // Tổng timeout cho toàn bộ request
        options.TotalRequestTimeout.Timeout =
            TimeSpan.FromSeconds(8);

        // Circuit breaker
        options.CircuitBreaker.FailureRatio = 0.5;
        options.CircuitBreaker.MinimumThroughput = 5;
        options.CircuitBreaker.SamplingDuration =
            TimeSpan.FromSeconds(30);
        options.CircuitBreaker.BreakDuration =
            TimeSpan.FromSeconds(15);
    });

var app = builder.Build();

// Automatically apply migrations
if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider
        .GetRequiredService<JobDbContext>();

    var log = scope.ServiceProvider
        .GetRequiredService<ILogger<Program>>();

    for (var i = 1; i <= 10; i++)
    {
        try
        {
            db.Database.Migrate();
            break;
        }
        catch (Exception ex)
        {
            log.LogWarning(
                "Database connection attempt {Try}/10 failed: {Msg}",
                i, ex.Message);

            if (i == 10)
                throw;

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
