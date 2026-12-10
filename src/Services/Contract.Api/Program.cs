using Contract.Api.Consumers;
using Contract.Api.Controllers;
using Contract.Api.Data;
using Contract.Api.Options;
using Contract.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.Messaging;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers().AddJsonOptions(o =>
    o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter())) // enum trả về dạng chữ
    .ConfigureApiBehaviorOptions(OpenCaseValidation.Configure);
builder.Services.AddSwaggerWithJwt();
builder.Services.AddDbContext<ContractDbContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Default")));
builder.Services.AddHealthChecks().AddDbContextCheck<ContractDbContext>();
builder.Services.AddJobPlatformAuth(builder.Configuration);
builder.Services.Configure<ContractPolicyOptions>(builder.Configuration.GetSection(ContractPolicyOptions.Section));
builder.Services.AddHttpClient<ActiveContractAccount>(http =>
{
    http.BaseAddress = new Uri(builder.Configuration["Services:Identity"] ?? "http://localhost:5001/");
    http.Timeout = Timeout.InfiniteTimeSpan;
}).AddStandardResilienceHandler(o =>
{
    o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(9);
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
    o.Retry.MaxRetryAttempts = 2;
    o.Retry.Delay = TimeSpan.FromMilliseconds(250);
});

builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<ContractDbContext>();
builder.Services.AddHostedService<ApplicationAcceptedConsumer>();
builder.Services.AddHostedService<ContractLifecycleService>();
builder.Services.AddScoped<ContractFinancialEvents>();
foreach (var kind in new[] { FundEventKind.EscrowFunded, FundEventKind.DepositHeld, FundEventKind.PaymentCompleted,
    FundEventKind.DepositRefunded, FundEventKind.DepositForfeited, FundEventKind.FinancialCaseConfirmed })
    builder.Services.AddFinancialConsumer<ContractFinancialEvent>("contract", kind.ToString(),
        (evt, sp, ct) => sp.GetRequiredService<ContractFinancialEvents>().ApplyAsync(evt, ct));

var app = builder.Build();

if (app.Configuration.GetValue("Database:AutoMigrate", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ContractDbContext>();
    var log = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    for (var i = 1; i <= 10; i++)
    {
        try { db.Database.Migrate(); break; }
        catch (Exception ex)
        {
            log.LogWarning("Chưa kết nối được CSDL (lần {Try}/10): {Msg}", i, ex.Message);
            if (i == 10) throw;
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
