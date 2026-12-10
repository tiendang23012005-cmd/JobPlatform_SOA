
using System.Text;
using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Shared.Infrastructure.Messaging;
using Shared.Infrastructure.Extensions;
using Shared.Contracts.Payments;

namespace Notification.Api.Controllers;

[ApiController]
[Route("api/v1/admin/dlq")]
[Authorize(Policy = Policies.AdminOnly)]
public class DeadLetterController(RabbitMqConnection rabbit, ILogger<DeadLetterController> logger) : ControllerBase
{
    private static readonly Dictionary<string, string> Queues = BuildQueues();

    private static Dictionary<string, string> BuildQueues()
    {
        var queues = new Dictionary<string, string>();
        foreach (var name in new[] { "user-registered", "job-approved", "application-submitted",
            "application-accepted", "application-rejected", "wallet-topup-completed" })
            queues[name] = "notification." + name;
        foreach (var topic in Enum.GetNames<FundEventKind>().Concat(
            ["MilestoneApproved", "FinancialCaseRequested", "ContractActivated", "ContractCreated", "MilestoneSubmitted",
             "ContractDraftRevised", "RevisionRequested", "CancellationProposed"]))
            foreach (var queue in FinancialRouting.RequiredQueues(topic))
                queues[queue] = queue;
        return queues;
    }

    // Xem các queue DLQ và số message đang chờ
    [HttpGet]
    public IActionResult GetQueues()
    {
        // Mỗi queue dùng một channel riêng: QueueDeclarePassive ném lỗi và đóng
        // channel nếu DLQ chưa tồn tại (consumer chưa khởi động), nên không để
        // một queue thiếu làm hỏng cả danh sách.
        var result = Queues.Select(item =>
        {
            var dlq = item.Value + ".dlq";
            uint count = 0;
            var exists = true;

            try
            {
                using var channel = rabbit.CreateChannel();
                count = channel.QueueDeclarePassive(dlq).MessageCount;
            }
            catch (OperationInterruptedException)
            {
                exists = false;
            }

            return new
            {
                name = item.Key,
                queue = item.Value,
                deadLetterQueue = dlq,
                messageCount = count,
                exists,
                canReplay = item.Value.StartsWith("notification.", StringComparison.Ordinal)
            };
        }).ToList();

        return Ok(result);
    }

    // Xem tối đa 20 message lỗi trong một DLQ
    [HttpGet("{name}")]
    public IActionResult GetMessages(string name)
    {
        if (!Queues.TryGetValue(name, out var queue))
            return NotFound(new { message = "DLQ không tồn tại." });

        using var channel = rabbit.CreateChannel();

        var dlq = queue + ".dlq";
        var messages = new List<object>();
        var deliveryTags = new List<ulong>();

        for (var i = 0; i < 20; i++)
        {
            var message = channel.BasicGet(dlq, autoAck: false);

            if (message is null)
                break;

            messages.Add(Metadata(message));

            deliveryTags.Add(message.DeliveryTag);
        }

        // Keep fetched deliveries unacked until reading is complete so BasicGet
        // advances to distinct messages. Requeue all of them after inspection.
        foreach (var deliveryTag in deliveryTags)
            channel.BasicNack(deliveryTag, false, true);

        return Ok(new
        {
            queue = dlq,
            messages
        });
    }

    private static object Metadata(BasicGetResult message)
    {
        var props = message.BasicProperties;
        var eventId = Guid.TryParse(props.MessageId, out var id) ? id : (Guid?)null;
        var eventType = props.Type;
        try
        {
            using var payload = JsonDocument.Parse(message.Body);
            if (payload.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (eventId is null && payload.RootElement.TryGetProperty("EventId", out var idValue) &&
                    idValue.ValueKind == JsonValueKind.String && idValue.TryGetGuid(out var fromPayload)) eventId = fromPayload;
                if (eventType is null && payload.RootElement.TryGetProperty("EventType", out var typeValue) &&
                    typeValue.ValueKind == JsonValueKind.String) eventType = typeValue.GetString();
            }
        }
        catch (JsonException) { }
        var failure = ReadHeader(props, "failure-type");
        return new
        {
            messageId = eventId,
            eventType = SafeLabel(eventType),
            attempts = props.Headers?.TryGetValue("attempts", out var raw) == true && raw is int count ? count : (int?)null,
            failure = SafeLabel(failure),
            routingKey = message.RoutingKey
        };
    }

    private static string? SafeLabel(string? text) => text is { Length: > 0 and <= 100 } &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? text : null;

    private static string? ReadHeader(IBasicProperties props, string key) =>
        props.Headers?.TryGetValue(key, out var value) == true && value is byte[] bytes && bytes.Length <= 100
            ? Encoding.UTF8.GetString(bytes) : null;

    // Đưa message lỗi trở lại queue xử lý chính
    [HttpPost("{name}/reprocess")]
    public IActionResult Reprocess(string name)
    {
        if (!Queues.TryGetValue(name, out var queue))
            return NotFound(new { message = "DLQ không tồn tại." });
        if (!queue.StartsWith("notification.", StringComparison.Ordinal))
            return StatusCode(403, new { message = "Chỉ có thể xử lý lại thông báo từ dịch vụ này." });

        using var channel = rabbit.CreateChannel();

        var dlq = queue + ".dlq";
        var message = channel.BasicGet(dlq, autoAck: false);

        if (message is null)
            return NotFound(new { message = "DLQ không còn message." });
        if (ReadHeader(message.BasicProperties, "failure-type") == "InvalidPayload")
        {
            channel.BasicNack(message.DeliveryTag, false, true);
            return Conflict(new { message = "Payload không hợp lệ. Hãy kiểm tra nguồn phát sự kiện." });
        }

        try
        {
            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = message.BasicProperties.ContentType;
            properties.MessageId = message.BasicProperties.MessageId;
            properties.CorrelationId = message.BasicProperties.CorrelationId;
            properties.Type = message.BasicProperties.Type;

            channel.QueueDeclarePassive(queue);
            var returned = false;
            channel.BasicReturn += (_, _) => returned = true;
            channel.ConfirmSelect();
            channel.BasicPublish("", queue, mandatory: true, properties, message.Body);
            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
            if (returned)
            {
                channel.BasicNack(message.DeliveryTag, false, true);
                return StatusCode(503, new { message = "Hàng đợi đang không khả dụng." });
            }

            // Chỉ xóa message khỏi DLQ sau khi publish thành công
            channel.BasicAck(message.DeliveryTag, false);
            logger.LogInformation("Admin {AdminId} xử lý lại DLQ {Queue} cho {EventId}.",
                Guid.TryParse(User.FindFirstValue("sub"), out var adminId) ? adminId : (Guid?)null, queue,
                Guid.TryParse(properties.MessageId, out var eventId) ? eventId : (Guid?)null);

            return Ok(new { message = "Đã gửi message về hàng đợi xử lý lại." });
        }
        catch (Exception ex)
        {
            // Nếu gửi thất bại, giữ lại message trong DLQ
            if (channel.IsOpen) channel.BasicNack(message.DeliveryTag, false, true);
            logger.LogWarning("Không xử lý lại được DLQ {Queue} ({ErrorType}).", queue, ex.GetType().Name);
            return StatusCode(503, new { message = "Chưa xử lý lại được thông báo. Vui lòng thử lại sau." });
        }
    }
}
