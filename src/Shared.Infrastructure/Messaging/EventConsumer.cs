using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Contracts.Events;

namespace Shared.Infrastructure.Messaging;

/// <summary>Consumer với xác nhận thủ công, retry và DLQ. Handler xử lý idempotent theo EventId.</summary>
public abstract class EventConsumer<TEvent>(
    RabbitMqConnection mq, IServiceScopeFactory scopes, ILogger logger) : BackgroundService
    where TEvent : IntegrationEvent
{
    private const int MaxAttempts = 3;
    protected abstract string QueueName { get; }
    protected abstract string RoutingKey { get; }
    protected abstract Task HandleAsync(TEvent evt, IServiceProvider services, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var channel = mq.CreateChannel();
                FinancialRouting.DeclareQueue(channel, QueueName, RoutingKey);
                channel.BasicQos(0, 10, false);
                var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                channel.ModelShutdown += (_, _) => stopped.TrySetResult();
                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.Received += (_, delivery) => ReceiveAsync(channel, delivery, ct);
                consumer.ConsumerCancelled += (_, _) => { stopped.TrySetResult(); return Task.CompletedTask; };
                channel.BasicConsume(QueueName, autoAck: false, consumer);
                await stopped.Task.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning("Kết nối consumer RabbitMQ lỗi ({Queue}, {ErrorType}).", QueueName, ex.GetType().Name);
            }
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task ReceiveAsync(IModel channel, BasicDeliverEventArgs delivery, CancellationToken ct)
    {
        var body = delivery.Body.ToArray();
        for (var attempt = 1; attempt <= MaxAttempts && !ct.IsCancellationRequested && channel.IsOpen; attempt++)
        {
            try
            {
                var evt = JsonSerializer.Deserialize<TEvent>(body);
                if (evt is null || evt.EventId == Guid.Empty) throw new JsonException("Thiếu EventId.");
                using var scope = scopes.CreateScope();
                await HandleAsync(evt, scope.ServiceProvider, ct);
                if (channel.IsOpen) channel.BasicAck(delivery.DeliveryTag, false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogError("Xử lý {Queue} lỗi lần {Attempt}/{Max} ({ErrorType}).",
                    QueueName, attempt, MaxAttempts, ex.GetType().Name);
                if (attempt < MaxAttempts)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(1 << (attempt - 1)), ct); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }
        if (!ct.IsCancellationRequested && channel.IsOpen) channel.BasicNack(delivery.DeliveryTag, false, false);
    }
}
