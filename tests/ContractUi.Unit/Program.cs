using Client.Blazor.Services;
using Shared.Contracts.Payments;
using static Client.Blazor.Services.ContractPresentation;

var rows = new[]
{
    new ContractRow { Title = "Thiết kế mới", Status = "Active" },
    new ContractRow { Title = "Lập trình", Status = "Draft" },
    new ContractRow { Title = "Thiết kế cũ", Status = "Active" }
};
Check(Filter(rows, " thiết kế ", "Active", true).Select(row => row.Title).SequenceEqual(["Thiết kế cũ", "Thiết kế mới"]),
    "Lọc trong danh sách tài khoản và đảo đúng thứ tự API khi chọn cũ nhất.");
var deadline = new DateTime(2026, 12, 11, 9, 0, 0);
var draft = new ContractVm { Status = "Draft", ExpiresAt = deadline };
Check(DraftOpen(draft, UtcInstant(deadline).AddMinutes(-1)) && !DraftOpen(draft, UtcInstant(deadline)),
    "Hạn ký dùng UTC của backend, kể cả datetime không kèm offset.");

var active = new ContractVm { Status = "Active", RevisionLimit = 2 };
var milestone = new MilestoneVm { Id = Guid.NewGuid(), Status = "Pending", Amount = 10_000 };
var escrow = new FundItem(Guid.NewGuid(), milestone.Id, FundKind.Escrow, 10_000, 10_000, FundStatus.Funded);
var deposit = new FundItem(Guid.NewGuid(), Guid.NewGuid(), FundKind.Deposit, 1000, 1000, FundStatus.Held);
var empty = new ContractFundSummary(false, false, []);
Check(CanHoldEscrow(active, empty, milestone) && CanHoldDeposit(active, empty) &&
    !CanHoldEscrow(active, null, milestone) && !CanHoldDeposit(active, null), "Hành động giữ tiền cần dữ liệu Payment đáng tin cậy.");
var payment = empty with { Funds = [escrow, deposit] };
Check(!CanHoldEscrow(active, payment, milestone) && !CanHoldDeposit(active, payment) &&
    EscrowStatus(payment, milestone).StartsWith("Chờ Contract") && DepositStatus(active, payment).StartsWith("Chờ Contract"),
    "Có bản ghi giữ tiền nhưng chưa xác nhận giữ trạng thái chờ, không yêu cầu giữ lần nữa.");
milestone.Status = "Funded";
milestone.PaymentEscrowConfirmed = true;
active.PaymentDepositConfirmed = true;
Check(!CanWork(active, payment, milestone), "Freelancer chưa làm việc nếu Contract chưa ghi nhận cọc đang giữ.");
active.DepositHeld = true;
Check(CanWork(active, payment, milestone) && !CanWork(active, payment with { OnHold = true }, milestone),
    "Milestone đủ hai xác nhận mới làm việc và vẫn khóa khi có hồ sơ giữ tiền.");
milestone.Status = "Submitted";
Check(CanReview(active, payment, milestone) && CanRequestRevision(active, payment, milestone) && !CanWork(active, payment, milestone),
    "Bản nộp chuyển sang luồng nghiệm thu và chỉnh sửa.");
milestone.RevisionCount = 2;
Check(CanReview(active, payment, milestone) && !CanRequestRevision(active, payment, milestone), "Hết lượt chỉnh sửa vẫn cho nghiệm thu.");
active.InDispute = true;
Check(!CanReview(active, payment, milestone) && !CanHoldDeposit(active, empty), "Tranh chấp khóa các thao tác nghiệp vụ.");
var refunded = deposit with { Remaining = 0, Status = FundStatus.Refunded };
Check(ReleasedTotal(payment with { Funds = [escrow with { Remaining = 0, Status = FundStatus.Released }, refunded] }) == 10_000 &&
    ReleasedTotal(payment with { Funds = [escrow with { Remaining = 0, Status = FundStatus.Settled }] }) is null &&
    DepositStatus(active, empty with { Funds = [refunded] }) == "Đã hoàn cọc", "Không lẫn cọc hoàn lại và tiền giải ngân, không đoán số quyết toán hỗn hợp.");

static void Check(bool condition, string label)
{
    if (!condition) throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {label}");
}
