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
        services.AddFinancialConsumer<ContractCreatedEvent>("notification", "ContractCreated",
            (e, sp, ct) => Save(e, [e.FreelancerId], "Nhà tuyển dụng đã tạo hợp đồng. Mời bạn xem điều khoản và xác nhận.",
                ContractLink(e.ContractId), sp, ct, email: true));
        services.AddFinancialConsumer<ContractDraftRevisedEvent>("notification", "ContractDraftRevised",
            (e, sp, ct) => Save(e, [e.FreelancerId], $"Điều khoản hợp đồng đã cập nhật lên phiên bản {e.Version}. Mời bạn xem lại.",
                ContractLink(e.ContractId), sp, ct));
        services.AddFinancialConsumer<ContractActivatedEvent>("notification", "ContractActivated",
            (e, sp, ct) => Save(e, [e.EmployerId, e.FreelancerId], "Hai bên đã ký và hợp đồng có hiệu lực.", ContractLink(e.ContractId), sp, ct));
        services.AddFinancialConsumer<MilestoneSubmittedEvent>("notification", "MilestoneSubmitted",
            (e, sp, ct) => Save(e, [e.EmployerId], "Bạn có sản phẩm mới cần nghiệm thu.", ContractLink(e.ContractId, e.MilestoneId), sp, ct));
        services.AddFinancialConsumer<MilestoneApprovedEvent>("notification", "MilestoneApproved",
            (e, sp, ct) => Save(e, [e.FreelancerId], "Milestone đã được nghiệm thu và đang chờ giải ngân.", ContractLink(e.ContractId, e.MilestoneId), sp, ct));
        services.AddFinancialConsumer<RevisionRequestedEvent>("notification", "RevisionRequested",
            (e, sp, ct) => Save(e, [e.FreelancerId], "Nhà tuyển dụng yêu cầu chỉnh sửa sản phẩm.", ContractLink(e.ContractId, e.MilestoneId), sp, ct));
        services.AddFinancialConsumer<CancellationProposedEvent>("notification", "CancellationProposed",
            (e, sp, ct) => Save(e, [e.RecipientId], "Bạn có đề nghị hủy hợp đồng cần phản hồi.", CaseLink(e.CaseId), sp, ct));
        foreach (var kind in Enum.GetValues<FundEventKind>().Where(x => x != FundEventKind.FinancialCaseConfirmed))
            services.AddFinancialConsumer<ContractFinancialEvent>("notification", kind.ToString(), HandleAsync);
    }

    private static async Task HandleAsync(ContractFinancialEvent evt, IServiceProvider sp, CancellationToken ct)
    {
        List<Guid> recipients = evt.Kind switch
        {
            FundEventKind.EscrowFunded or FundEventKind.PaymentCompleted or FundEventKind.DepositRefunded => [evt.FreelancerId],
            FundEventKind.DepositHeld or FundEventKind.EscrowRefunded => [evt.EmployerId],
            _ => [evt.EmployerId, evt.FreelancerId]
        };
        if (evt.Kind == FundEventKind.DisputeOpened)
            recipients.AddRange(await sp.GetRequiredService<IIdentityEmailClient>().GetAdminIdsAsync(ct));
        var message = evt.Kind switch
        {
            FundEventKind.EscrowFunded => "Milestone đã được ký quỹ.",
            FundEventKind.DepositHeld => "Freelancer đã đặt cọc cho hợp đồng.",
            FundEventKind.PaymentCompleted => $"Bạn đã nhận giải ngân {evt.Amount - evt.Fee:N0} VNĐ sau khi trừ phí nền tảng.",
            FundEventKind.EscrowRefunded => $"Đã hoàn {evt.Amount:N0} VNĐ ký quỹ vào ví nhà tuyển dụng.",
            FundEventKind.DepositRefunded => $"Đã hoàn {evt.Amount:N0} VNĐ tiền cọc vào ví Freelancer.",
            FundEventKind.DepositForfeited => $"Đã chuyển {evt.Amount:N0} VNĐ tiền cọc theo phương án được xác nhận.",
            FundEventKind.ContractCompleted => "Hợp đồng đã hoàn thành.",
            FundEventKind.ContractCancelled => "Hợp đồng đã được hủy và quyết toán.",
            FundEventKind.DisputeOpened => "Hợp đồng có hồ sơ tranh chấp mới.",
            FundEventKind.DisputeResolved => "Hồ sơ tranh chấp đã được giải quyết.",
            _ => throw new InvalidOperationException("Sự kiện chưa có mẫu thông báo.")
        };
        var link = evt.CaseId is Guid caseId ? CaseLink(caseId) : evt.Kind switch
        {
            FundEventKind.PaymentCompleted or FundEventKind.EscrowRefunded or FundEventKind.DepositRefunded => "/soon/vi",
            FundEventKind.EscrowFunded => ContractLink(evt.ContractId, evt.TargetId),
            _ => ContractLink(evt.ContractId)
        };
        await Save(evt, recipients, message, link, sp, ct, email: evt.Kind is FundEventKind.PaymentCompleted or
            FundEventKind.DisputeOpened or FundEventKind.DisputeResolved);
    }

    private static string ContractLink(Guid id, Guid? milestone = null) =>
        milestone is null ? $"/hop-dong/{id:D}" : $"/hop-dong/{id:D}?milestoneId={milestone:D}";

    private static string CaseLink(Guid id) => $"/tranh-chap/{id:D}";

    private static Task Save(IntegrationEvent evt, IEnumerable<Guid> users, string message, string link,
        IServiceProvider sp, CancellationToken ct, bool email = false) =>
        NotificationHelper.SaveForAsync(evt, users, message, sp, ct, link,
            sendEmail: email && !string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<SmtpOptions>>().Value.Host));
}
