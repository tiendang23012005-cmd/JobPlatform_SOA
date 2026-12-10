using Client.Blazor.Services;
using Shared.Contracts.Payments;
using static Client.Blazor.Services.DisputePresentation;

var now = DateTimeOffset.UtcNow;
var @case = new ContractCaseVm { Kind = "Dispute", IsOpen = true, Phase = "AwaitingEvidence", EvidenceDueAt = now.AddDays(1) };
Check(AllowsReview(@case) && !AllowsDecision(@case, now), "Chờ bổ sung chỉ hiện thao tác yêu cầu chứng cứ.");
@case.EvidenceDueAt = now.AddMinutes(-1);
Check(AllowsDecision(@case, now), "Cho quyết định sau hạn chứng cứ.");
@case.Phase = "SettlementPending";
Check(!AllowsReview(@case), "Ẩn hành động khi Payment đang xử lý.");
@case.Phase = "Resolved";
@case.IsOpen = false;
Check(!AllowsReview(@case) && !AllowsDecision(@case, now), "Hồ sơ đã giải quyết chỉ đọc.");

Check(SafeEvidence("https://example.test/qa?q=1") && !SafeEvidence("javascript:alert(1)") &&
    !SafeEvidence("https://user@example.test/qa") && !SafeEvidence("//example.test/qa"), "Liên kết chỉ chấp nhận HTTP(S) có host và không có userinfo.");
Check(TryWholeAmount("10", 10, out var amount) && amount == 10 && !TryWholeAmount("11", 10, out _) &&
    !TryWholeAmount("1.5", 10, out _) && !TryWholeAmount("-1", 10, out _) && !TryWholeAmount("", 10, out _),
    "Chặn số dư vượt trần, số lẻ, số âm và giá trị rỗng.");

var first = Guid.NewGuid();
var second = Guid.NewGuid();
var funds = new ContractFundSummary(true, false,
[
    new(Guid.NewGuid(), first, FundKind.Escrow, 100, 100, FundStatus.Held),
    new(Guid.NewGuid(), second, FundKind.Escrow, 100, 100, FundStatus.Held),
    new(Guid.NewGuid(), Guid.NewGuid(), FundKind.Deposit, 50, 50, FundStatus.Held)
]);
var preview = Preview(funds, new([new(first, 10), new(second, 10)], 5), 0.05m);
Check(preview == new SettlementPreview(200, 20, 2, 18, 180, 50, 5, 45),
    "Phí làm tròn theo từng milestone và tiền hoàn tách theo chủ ví.");
var fund = funds.Funds[0];
Check(ReleasedGross(fund) == 0 && ReleasedGross(fund with { Status = FundStatus.Released, Remaining = 0 }) == 100 &&
    ReleasedGross(fund with { Status = FundStatus.Settled, Remaining = 0 }) is null, "Phân biệt đang giữ, giải ngân đủ và quyết toán hỗn hợp.");
Check(ReadJson<SignedDisputeTerms>("{\"Scope\":\"QA\"}")?.Scope == "QA" && ReadJson<SignedDisputeTerms>("[") is null,
    "Đọc snapshot điều khoản cũ và xử lý JSON lỗi an toàn.");

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}
