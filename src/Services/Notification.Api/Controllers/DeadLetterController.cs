
using System.Text;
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
public class DeadLetterController(RabbitMqConnection rabbit) : ControllerBase
{
    private static readonly Dictionary<string, string> Queues = BuildQueues();

    private static Dictionary<string, string> BuildQueues()
    {
        var queues = new Dictionary<string, string>();
        foreach (var name in new[] { "user-registered", "job-approved", "application-submitted",
            "application-accepted", "application-rejected", "wallet-topup-completed" })
            queues[name] = "notification." + name;
        foreach (var topic in Enum.GetNames<FundEventKind>().Concat(
            ["MilestoneApproved", "FinancialCaseRequested", "ContractActivated", "MilestoneSubmitted"]))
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
                exists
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

            messages.Add(new
            {
                messageId = message.BasicProperties.MessageId,
                routingKey = message.RoutingKey,
                body = name == "user-registered" ? null : Encoding.UTF8.GetString(message.Body.ToArray())
            });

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

    // Đưa message lỗi trở lại queue xử lý chính
    [HttpPost("{name}/reprocess")]
    public IActionResult Reprocess(string name)
    {
        if (!Queues.TryGetValue(name, out var queue))
            return NotFound(new { message = "DLQ không tồn tại." });

        using var channel = rabbit.CreateChannel();

        var dlq = queue + ".dlq";
        var message = channel.BasicGet(dlq, autoAck: false);

        if (message is null)
            return NotFound(new { message = "DLQ không còn message." });

        try
        {
            var properties = channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.ContentType = message.BasicProperties.ContentType;
            properties.MessageId = message.BasicProperties.MessageId;
            properties.CorrelationId = message.BasicProperties.CorrelationId;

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

            return Ok(new { message = "Đã gửi message về hàng đợi xử lý lại." });
        }
        catch
        {
            // Nếu gửi thất bại, giữ lại message trong DLQ
            if (channel.IsOpen) channel.BasicNack(message.DeliveryTag, false, true);
            throw;
        }
    }
}
