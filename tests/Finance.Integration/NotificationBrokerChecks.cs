using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Shared.Contracts.Events;
using Shared.Infrastructure.Messaging;

internal static class NotificationBrokerChecks
{
    public static async Task RunAsync()
    {
        var queue = "notification.qa." + Guid.NewGuid().ToString("N");
        var options = Options.Create(new RabbitMqOptions
        {
            Host = "127.0.0.1",
            User = RequiredEnvironment("NOTIFICATION_QA_BROKER_USER"),
            Password = RequiredEnvironment("NOTIFICATION_QA_BROKER_PASSWORD")
        });
        using var consumerConnection = new RabbitMqConnection(options);
        using var publisherConnection = new RabbitMqConnection(options);
        using var services = new ServiceCollection().BuildServiceProvider();
        using var probe = new ProbeConsumer(consumerConnection, services.GetRequiredService<IServiceScopeFactory>(), queue);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await probe.StartAsync(timeout.Token);
        try
        {
            await WaitForConsumer();
            var transient = new ProbeEvent("transient");
            Send(transient);
            await Wait(() => probe.Succeeded.ContainsKey(transient.EventId));
            Check(probe.Attempts[transient.EventId] == 3, "Lỗi tạm thời phục hồi sau đúng ba lần xử lý trên RabbitMQ.");

            var permanent = new ProbeEvent("permanent");
            Send(permanent);
            await CheckDeadLetter(permanent.EventId, attempts: 3, failure: nameof(InvalidOperationException));

            var malformed = Guid.NewGuid();
            SendRaw(malformed, "{}");
            await CheckDeadLetter(malformed, attempts: 1, failure: "InvalidPayload");

            // Chỉ đóng kết nối AMQP của probe. Broker và các kết nối của MAIN tiếp tục chạy.
            consumerConnection.Connection.Close();
            await WaitForConsumer();
            var recovered = new ProbeEvent("healthy");
            Send(recovered);
            await Wait(() => probe.Succeeded.ContainsKey(recovered.EventId));
            Check(probe.Attempts[recovered.EventId] == 1, "Consumer QA tự kết nối lại sau khi đóng kết nối của fixture.");
        }
        finally
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await probe.StopAsync(stop.Token);
            foreach (var name in new[] { queue, queue + ".dlq" })
            {
                using var cleanup = publisherConnection.CreateChannel();
                try { cleanup.QueueDelete(name, ifUnused: true, ifEmpty: true); }
                catch (OperationInterruptedException) { Console.WriteLine($"Queue QA chưa trống hoặc không còn tồn tại: {name}."); }
            }
        }

        async Task WaitForConsumer() => await Wait(() =>
        {
            using var ch = publisherConnection.CreateChannel();
            try { return ch.QueueDeclarePassive(queue).ConsumerCount == 1; }
            catch (OperationInterruptedException) { return false; }
        });

        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(100, timeout.Token);
        }

        void Send(ProbeEvent evt) => SendRaw(evt.EventId, JsonSerializer.Serialize(evt));

        void SendRaw(Guid id, string payload)
        {
            using var ch = publisherConnection.CreateChannel();
            var props = ch.CreateBasicProperties();
            props.MessageId = id.ToString();
            props.Persistent = true;
            ch.ConfirmSelect();
            ch.BasicPublish("", queue, mandatory: true, props, Encoding.UTF8.GetBytes(payload));
            ch.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
        }

        async Task CheckDeadLetter(Guid id, int attempts, string failure)
        {
            using var ch = publisherConnection.CreateChannel();
            BasicGetResult? message = null;
            await Wait(() => (message = ch.BasicGet(queue + ".dlq", autoAck: false)) is not null);
            var props = message!.BasicProperties;
            Check(props.MessageId == id.ToString() && props.Type == ProbeEvent.Type &&
                props.Headers["attempts"] is int count && count == attempts &&
                props.Headers["failure-type"] is byte[] bytes && Encoding.UTF8.GetString(bytes) == failure,
                $"DLQ nhận đúng EventId và metadata {failure}, {attempts} lần xử lý.");
            ch.BasicAck(message.DeliveryTag, false);
        }
    }

    private static string RequiredEnvironment(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"Thiếu cấu hình QA {name}.");

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {message}");
    }

    private sealed record ProbeEvent(string Mode) : IntegrationEvent
    {
        public const string Type = "NotificationQaProbe";
        public override string EventType => Type;
    }

    private sealed class ProbeConsumer(RabbitMqConnection mq, IServiceScopeFactory scopes, string queue)
        : EventConsumer<ProbeEvent>(mq, scopes, NullLogger.Instance)
    {
        public ConcurrentDictionary<Guid, int> Attempts { get; } = new();
        public ConcurrentDictionary<Guid, bool> Succeeded { get; } = new();
        protected override string QueueName => queue;
        protected override string RoutingKey => ProbeEvent.Type;

        protected override Task HandleAsync(ProbeEvent evt, IServiceProvider services, CancellationToken ct)
        {
            var attempt = Attempts.AddOrUpdate(evt.EventId, 1, (_, n) => n + 1);
            if (evt.Mode == "permanent" || evt.Mode == "transient" && attempt < 3) throw new InvalidOperationException();
            Succeeded[evt.EventId] = true;
            return Task.CompletedTask;
        }
    }
}
