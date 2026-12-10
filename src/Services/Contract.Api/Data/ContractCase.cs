namespace Contract.Api.Data;

public enum CaseKind { Cancellation, Dispute }
public enum CasePhase { Proposed, HoldPending, UnderReview, AwaitingEvidence, SettlementPending, Resolved, Rejected }

public class ContractCase
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContractId { get; set; }
    public ContractEntity Contract { get; set; } = null!;
    public Guid? MilestoneId { get; set; }
    public Guid OpenedBy { get; set; }
    public CaseKind Kind { get; set; }
    public CasePhase Phase { get; set; }
    public bool IsOpen { get; set; } = true;
    public string Category { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Description { get; set; } = "";
    public int Version { get; set; } = 1;
    public Guid? ProposedBy { get; set; }
    public Guid? AcceptedBy { get; set; }
    public string? PlanJson { get; set; }
    public Guid? PendingCommandId { get; set; }
    public string? PaymentError { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EvidenceDueAt { get; set; }
    public List<ContractCaseEntry> Entries { get; set; } = [];
}

public class ContractCaseEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CaseId { get; set; }
    public Guid? ActorId { get; set; }
    public int Version { get; set; }
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? EvidenceUrl { get; set; }
    public string? PlanJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class ContractFinancialReceipt
{
    public Guid EventId { get; set; }
}
