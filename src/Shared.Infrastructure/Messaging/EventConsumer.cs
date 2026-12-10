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
        TEvent evt;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("EventId", out var id) ||
                id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var eventId) || eventId == Guid.Empty ||
                !root.TryGetProperty("EventType", out var type) || type.ValueKind != JsonValueKind.String || type.GetString() != RoutingKey)
                throw new JsonException();
            evt = JsonSerializer.Deserialize<TEvent>(body) ?? throw new JsonException();
            if (evt.EventType != RoutingKey || evt.SchemaVersion < 1) throw new JsonException();
        }
        catch (JsonException)
        {
            logger.LogWarning("Payload không hợp lệ ({Queue}, {EventId}, {EventType}).", QueueName,
                Guid.TryParse(delivery.BasicProperties.MessageId, out var messageId) ? messageId : (Guid?)null, RoutingKey);
            DeadLetter(channel, delivery, body, 1, "InvalidPayload", ct);
            return;
        }

        for (var attempt = 1; attempt <= MaxAttempts && !ct.IsCancellationRequested && channel.IsOpen; attempt++)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await HandleAsync(evt, scope.ServiceProvider, ct);
                if (channel.IsOpen) channel.BasicAck(delivery.DeliveryTag, false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning("Xử lý {Queue} lỗi lần {Attempt}/{Max} ({ErrorType}, {EventType}, {EventId}).",
                    QueueName, attempt, MaxAttempts, ex.GetType().Name, RoutingKey, evt.EventId);
                if (attempt == MaxAttempts)
                {
                    DeadLetter(channel, delivery, body, attempt, ex.GetType().Name, ct);
                    return;
                }
                if (attempt < MaxAttempts)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(1 << (attempt - 1)), ct); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }
    }

    private void DeadLetter(IModel consumer, BasicDeliverEventArgs delivery, byte[] body, int attempts,
        string failureType, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !consumer.IsOpen) return;
        try
        {
            using var publisher = mq.CreateChannel();
            var props = publisher.CreateBasicProperties();
            props.Persistent = true;
            props.MessageId = delivery.BasicProperties.MessageId;
            props.CorrelationId = delivery.BasicProperties.CorrelationId;
            props.ContentType = "application/json";
            props.Type = RoutingKey;
            props.Headers = new Dictionary<string, object> { ["failure-type"] = failureType, ["attempts"] = attempts };
            publisher.ConfirmSelect();
            var returned = false;
            publisher.BasicReturn += (_, _) => returned = true;
            publisher.BasicPublish("", QueueName + ".dlq", mandatory: true, props, body);
            publisher.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
            if (returned) throw new InvalidOperationException();
            if (consumer.IsOpen) consumer.BasicAck(delivery.DeliveryTag, false);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Không gửi được metadata DLQ ({Queue}, {ErrorType}). Dùng định tuyến của broker.", QueueName, ex.GetType().Name);
            if (consumer.IsOpen) consumer.BasicNack(delivery.DeliveryTag, false, false);
        }
    }
}
