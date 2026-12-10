namespace Client.Blazor.Services;

public sealed class ContractCaseVm
{
    public Guid Id { get; set; }
    public Guid ContractId { get; set; }
    public Guid? MilestoneId { get; set; }
    public Guid? ProposedBy { get; set; }
    public Guid OpenedBy { get; set; }
    public Guid EmployerId { get; set; }
    public Guid FreelancerId { get; set; }
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Phase { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Description { get; set; } = "";
    public string? PlanJson { get; set; }
    public string? SignedTerms { get; set; }
    public string? PaymentError { get; set; }
    public bool IsOpen { get; set; }
    public int Version { get; set; }
    public int CurrentVersion { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal DepositAmount { get; set; }
    public decimal FeeRate { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EvidenceDueAt { get; set; }
    public List<MilestoneVm> Milestones { get; set; } = [];
    public List<ContractCaseEntryVm> Entries { get; set; } = [];

    public static string PhaseText(string phase) => phase switch
    {
        "Proposed" => "Chờ phản hồi", "HoldPending" => "Chờ giữ tiền", "UnderReview" => "Đang xem xét",
        "AwaitingEvidence" => "Chờ bổ sung chứng cứ", "SettlementPending" => "Chờ Payment xử lý",
        "Resolved" => "Đã giải quyết", "Rejected" => "Đã từ chối", _ => phase
    };

    public static string PhaseStyle(string phase) => phase switch
    {
        "Proposed" or "HoldPending" or "SettlementPending" => "waiting",
        "UnderReview" => "review",
        "AwaitingEvidence" => "evidence",
        "Resolved" => "resolved",
        "Rejected" => "rejected",
        _ => "neutral"
    };

    public static string KindText(string kind) => kind switch
    {
        "Dispute" => "Tranh chấp",
        "Cancellation" => "Hủy hợp đồng",
        _ => "Chưa xác định"
    };
}

public sealed class ContractCaseEntryVm
{
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? EvidenceUrl { get; set; }
    public Guid? ActorId { get; set; }
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string Label => Action switch
    {
        "Opened" => "Mở hồ sơ", "Proposed" => "Sửa phương án", "Accepted" => "Đồng ý", "Rejected" => "Từ chối",
        "EvidenceAdded" => "Bổ sung chứng cứ", "EvidenceRequested" => "Yêu cầu chứng cứ",
        "AdminDecision" => "Quyết định của Admin", "PaymentConfirmed" => "Payment xác nhận",
        "PaymentRejected" => "Payment từ chối", _ => Action
    };
}
