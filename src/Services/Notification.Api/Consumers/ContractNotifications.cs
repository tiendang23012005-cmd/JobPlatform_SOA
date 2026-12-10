using Microsoft.Extensions.Options;
using Notification.Api.Services;
using Shared.Contracts.Events;
using Shared.Contracts.Payments;
using Shared.Infrastructure.Messaging;

namespace Notification.Api.Consumers;

internal static class ContractNotifications
{
    public static void Register(IServiceCollection services)
    {
        services.AddFinancialConsumer<ContractActivatedEvent>("notification", "ContractActivated",
            (e, sp, ct) => Save(e, [e.EmployerId, e.FreelancerId], "Hai bên đã ký và hợp đồng có hiệu lực.", sp, ct));
        services.AddFinancialConsumer<MilestoneSubmittedEvent>("notification", "MilestoneSubmitted",
            (e, sp, ct) => Save(e, [e.EmployerId], "Bạn có sản phẩm mới cần nghiệm thu.", sp, ct));
        services.AddFinancialConsumer<MilestoneApprovedEvent>("notification", "MilestoneApproved",
            (e, sp, ct) => Save(e, [e.FreelancerId], "Milestone đã được nghiệm thu và đang chờ giải ngân.", sp, ct));
        foreach (var kind in Enum.GetValues<FundEventKind>().Where(x => x != FundEventKind.FinancialCaseConfirmed))
            services.AddFinancialConsumer<ContractFinancialEvent>("notification", kind.ToString(), HandleAsync);
    }

    private static async Task HandleAsync(ContractFinancialEvent evt, IServiceProvider sp, CancellationToken ct)
    {
        List<Guid> recipients = [evt.EmployerId, evt.FreelancerId];
        if (evt.Kind == FundEventKind.DisputeOpened)
            recipients.AddRange(await sp.GetRequiredService<IIdentityEmailClient>().GetAdminIdsAsync(ct));
        var message = evt.Kind switch
        {
            FundEventKind.EscrowFunded => "Milestone đã được ký quỹ.",
            FundEventKind.DepositHeld => "Freelancer đã đặt cọc cho hợp đồng.",
            FundEventKind.PaymentCompleted => $"Đã quyết toán {evt.Amount:N0} VNĐ, phí nền tảng {evt.Fee:N0} VNĐ.",
            FundEventKind.EscrowRefunded => $"Đã hoàn {evt.Amount:N0} VNĐ ký quỹ vào ví nhà tuyển dụng.",
            FundEventKind.DepositRefunded => $"Đã hoàn {evt.Amount:N0} VNĐ tiền cọc vào ví Freelancer.",
            FundEventKind.DepositForfeited => $"Đã chuyển {evt.Amount:N0} VNĐ tiền cọc theo phương án được xác nhận.",
            FundEventKind.ContractCompleted => "Hợp đồng đã hoàn thành.",
            FundEventKind.ContractCancelled => "Hợp đồng đã được hủy và quyết toán.",
            FundEventKind.DisputeOpened => "Hợp đồng có hồ sơ tranh chấp mới.",
            FundEventKind.DisputeResolved => "Hồ sơ tranh chấp đã được giải quyết.",
            _ => throw new InvalidOperationException("Sự kiện chưa có mẫu thông báo.")
        };
        await Save(evt, recipients, message, sp, ct);
    }

    private static Task Save(IntegrationEvent evt, IEnumerable<Guid> users, string message,
        IServiceProvider sp, CancellationToken ct) =>
        NotificationHelper.SaveForAsync(evt.EventId, users, evt.EventType, message, sp, ct,
            sendEmail: !string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<SmtpOptions>>().Value.Host));
}
