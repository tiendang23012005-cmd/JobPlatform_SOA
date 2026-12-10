using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;

namespace Shared.Infrastructure.Messaging;

public static class FinancialRouting
{
    private static readonly string[] OutcomeRoutes = Enum.GetNames<FundEventKind>();
    private static readonly Dictionary<string, string> NotificationRoutes = new()
    {
        ["UserRegistered"] = "user-registered",
        ["JobApproved"] = "job-approved",
        ["ApplicationSubmitted"] = "application-submitted",
        ["ApplicationAccepted"] = "application-accepted",
        ["ApplicationRejected"] = "application-rejected",
        ["WalletTopUpCompleted"] = "wallet-topup-completed"
    };

    public static IEnumerable<string> RequiredQueues(string key)
    {
        if (NotificationRoutes.TryGetValue(key, out var queue)) yield return $"notification.{queue}";
        if (key == "ApplicationAccepted") yield return "contract.application-accepted";
        if (key is "MilestoneApproved" or "FinancialCaseRequested" or nameof(FundEventKind.ContractCompleted))
            yield return Queue("payment", key);
        if (OutcomeRoutes.Contains(key) && key is not ("ContractCompleted" or "ContractCancelled" or "DisputeOpened" or "DisputeResolved" or "EscrowRefunded"))
            yield return Queue("contract", key);
        if ((OutcomeRoutes.Contains(key) && key != "FinancialCaseConfirmed") ||
            key is "ContractCreated" or "ContractDraftRevised" or "ContractActivated" or "MilestoneSubmitted" or "MilestoneApproved" or
                "RevisionRequested" or "CancellationProposed")
            yield return Queue("notification", key);
    }

    public static string Queue(string service, string route) => $"{service}.finance.{route.ToLowerInvariant()}";

    public static IServiceCollection AddFinancialConsumer<T>(this IServiceCollection services, string service, string route,
        Func<T, IServiceProvider, CancellationToken, Task> handle) where T : IntegrationEvent
    {
        services.AddSingleton<IHostedService>(sp => new RoutedConsumer<T>(sp.GetRequiredService<RabbitMqConnection>(),
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<ILogger<RoutedConsumer<T>>>(), Queue(service, route), route, handle));
        return services;
    }

    internal static void DeclareQueue(IModel ch, string queue, string route)
    {
        ch.ExchangeDeclare(Topology.Exchange, ExchangeType.Topic, durable: true);
        ch.ExchangeDeclare(Topology.DeadLetterExchange, ExchangeType.Direct, durable: true);
        var dlq = queue + ".dlq";
        ch.QueueDeclare(dlq, durable: true, exclusive: false, autoDelete: false);
        ch.QueueBind(dlq, Topology.DeadLetterExchange, queue);
        ch.QueueDeclare(queue, durable: true, exclusive: false, autoDelete: false, arguments: new Dictionary<string, object>
        {
            ["x-dead-letter-exchange"] = Topology.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = queue
        });
        ch.QueueBind(queue, Topology.Exchange, route);
    }

    private sealed class RoutedConsumer<T>(RabbitMqConnection mq, IServiceScopeFactory scopes, ILogger logger,
        string queue, string route, Func<T, IServiceProvider, CancellationToken, Task> handle) : EventConsumer<T>(mq, scopes, logger)
        where T : IntegrationEvent
    {
        protected override string QueueName => queue;
        protected override string RoutingKey => route;
        protected override Task HandleAsync(T evt, IServiceProvider sp, CancellationToken ct) =>
            evt.EventType == route ? handle(evt, sp, ct) : throw new InvalidOperationException("Loại sự kiện không khớp hàng đợi.");
    }
}
