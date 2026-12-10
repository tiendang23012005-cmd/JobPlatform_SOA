# Vận hành Notification trên JobPlatform

## Khởi động và kiểm tra

Mở Docker Desktop. Dùng đúng project `jobplatform-moi`. Nếu workspace đã có cấu hình MAIN local QA, dùng cả file Compose gốc và file override đã được xác minh. Khởi động Blazor theo cách của workspace rồi mở `http://localhost:5100/notifications`. Blazor MAIN gọi Gateway ở `http://localhost:5000`.

```powershell
docker compose -p jobplatform-moi ps
curl.exe -fsS http://localhost:5005/health/live
curl.exe -fsS http://localhost:5005/health
docker compose -p jobplatform-moi logs --tail 100 notification-api
```

`/health/live` kiểm tra tiến trình HTTP. `/health` kiểm tra SQL Server và RabbitMQ. Sai thông tin cấu hình hoặc trạng thái phụ thuộc có thể làm `/health` trả `503` trong khi tiến trình vẫn chạy.

## Luồng sự kiện và người nhận

Identity, Job, Contract và Payment ghi sự kiện vào Outbox cùng transaction nghiệp vụ. Publisher gửi message persistent tới topic exchange `jobplatform.events`, chờ confirm rồi ghi `PublishedAt`. Notification xử lý và ghi Inbox `ProcessedEvents` cùng các dòng In-App trong một lần lưu. Chỉ ACK sau khi xử lý thành công. Broker có thể giao lại message sau khi kết nối gián đoạn. Inbox khóa theo `EventId` để tránh bản sao In-App. Tra cứu lần phát theo `EventId` và `CorrelationId` tại Outbox, Notification hoặc log consumer.

| Sự kiện | Người nhận | Mở trong Blazor |
| --- | --- | --- |
| `ContractCreated` | Freelancer | Chi tiết hợp đồng |
| `ContractDraftRevised` | Freelancer | Bản nháp mới cần xem lại và xác nhận |
| `ContractActivated` | Employer, Freelancer | Chi tiết hợp đồng |
| `EscrowFunded` | Freelancer | Milestone đã ký quỹ |
| `DepositHeld` | Employer | Chi tiết hợp đồng |
| `MilestoneSubmitted` | Employer | Milestone cần nghiệm thu |
| `RevisionRequested`, `MilestoneApproved` | Freelancer | Milestone liên quan. Nghiệm thu báo chờ giải ngân |
| `PaymentCompleted` | Freelancer | Ví, sau khi Payment commit |
| `CancellationProposed` | Bên cần phản hồi | Hồ sơ hủy hợp đồng |
| `DisputeOpened` | Hai bên, Admin Active | Hồ sơ tranh chấp |
| `DisputeResolved` | Hai bên | Kết quả hồ sơ sau khi xử lý |
| `WalletTopUpCompleted` | Chủ ví | Ví, sau khi Payment commit |

Các bản ghi tạo trước migration metadata vẫn hiển thị nội dung cũ. Chúng có thể thiếu `EventId`, `CorrelationId` và liên kết. Backend của trang đích tự kiểm tra quyền sau khi điều hướng.

## Hàng đợi, retry và DLQ

```powershell
docker compose -p jobplatform-moi exec -T rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
docker compose -p jobplatform-moi exec -T rabbitmq rabbitmqctl list_bindings source_name destination_name routing_key
```

Hàng đợi tài chính của Notification có dạng `notification.finance.<event-viết-thường>`. Sự kiện Job, đăng ký và Wallet hiện có giữ tên queue riêng `notification.*`. Mỗi queue có queue lỗi đuôi `.dlq`. Exchange `jobplatform.dlx` tiếp nhận trường hợp broker phải dead-letter khi ứng dụng không ghi được metadata. Consumer tự kết nối lại sau khoảng 3 giây. Lỗi xử lý thử tối đa 3 lần với khoảng chờ 1 giây và 2 giây. Payload không đọc được đi thẳng đến DLQ. DLQ mới có loại lỗi và số lần thử khi publish metadata thành công. Bản cũ có thể thiếu metadata.

Admin dùng trang `/admin` hoặc API `GET /api/v1/admin/dlq` và `GET /api/v1/admin/dlq/{name}` để xem số lượng và metadata. Sau khi sửa nguyên nhân, đối chiếu `EventId`, mục đích của queue và trạng thái Inbox, rồi dùng `POST /api/v1/admin/dlq/{name}/reprocess` cho message đầu queue Notification. Message giữ nguyên `EventId`. API replay từ chối queue Contract và Payment, từ chối payload đã đánh dấu không hợp lệ, ghi AdminId và chỉ ACK bản cũ sau khi publish được xác nhận. Nếu DLQ có nhiều message, phối hợp một người thao tác và đối chiếu lại danh sách trước từng lần replay.

### Message cũ trong `notification.finance.disputeresolved.dlq`

Message có `MessageId` đuôi `e5d72c5f`, payload không đọc được thành JSON và thiếu `EventId`, `EventType` cùng thời điểm tạo. Header `x-death` ghi broker chuyển message vì `rejected` lúc 09:02:01 ngày 10/12/2026, giờ Việt Nam. Số lần dead-letter do broker ghi là 1. Header cũ thiếu số lần handler xử lý và loại lỗi đã làm sạch. Kiểm tra MessageId trong Outbox của Identity, Job, Contract, Payment và Inbox Notification đều không thấy bản ghi khớp. Giữ message trong DLQ để điều tra nguồn phát. Khi có log mới, đối chiếu thời điểm và queue với publisher trước khi quyết định cách xử lý.

## Outbox, Inbox và email

Chạy qua công cụ SQL đã cấp quyền đọc. Dùng câu đầu trong từng database phát sự kiện như `ContractDb` hoặc `PaymentDb`. Dùng hai câu sau trong `NotificationDb`.

```sql
SELECT EventType, COUNT(*) AS Pending, MIN(CreatedAt) AS Oldest
FROM dbo.OutboxMessages WHERE PublishedAt IS NULL GROUP BY EventType;

SELECT EventType, COUNT(*) AS Total, SUM(CASE WHEN IsRead = 0 THEN 1 ELSE 0 END) AS Unread
FROM dbo.Notifications GROUP BY EventType;

SELECT EmailStatus, COUNT(*) AS Total, MIN(EmailNextAttemptAt) AS OldestRetry
FROM dbo.Notifications WHERE EmailStatus IN ('Pending', 'Sent', 'Failed') GROUP BY EmailStatus;
```

SMTP đọc `SMTP_HOST`, `SMTP_PORT`, `SMTP_USER`, `SMTP_PASSWORD`, `SMTP_FROM` và `SMTP_ENABLE_SSL` từ môi trường Compose. Chỉ cấu hình hệ thống SMTP đã được phép. Sandbox dùng miền địa chỉ QA và máy chủ thu thư cục bộ. Nếu `SMTP_HOST` trống, thông báo nghiệp vụ vẫn xuất hiện trong ứng dụng. Worker gửi email nghiệp vụ bên ngoài transaction tài chính, thử tối đa 5 lần và ghi `Failed` khi quá giới hạn. Email OTP dùng consumer riêng, có thể cần gửi lại OTP nếu SMTP gián đoạn. Khi email provider nhận thư rồi kết nối bị ngắt trước lúc ghi `Sent`, email có thể được gửi lại; In-App vẫn chống trùng.

## Khôi phục khi Notification không xuất hiện

1. Kiểm tra người nhận, link và số chưa đọc tại `/notifications`. Đối chiếu `EventId` trong Outbox với Notification/Inbox.
2. Kiểm tra readiness, số consumer, queue pending và DLQ. Giữ nguyên message nếu chưa rõ nguyên nhân.
3. Kiểm tra cấu hình Identity nội bộ và SMTP nếu lỗi chỉ liên quan Admin hoặc email.
4. Khi có thể khởi động lại Notification, chạy `docker compose -p jobplatform-moi restart notification-api`. Nếu cần cập nhật image hoặc cấu hình, chỉ chạy `up -d --no-deps --build notification-api` với đúng các file Compose đang dùng. Kiểm tra migration dự kiến trước khi tạo lại container.
5. So sánh backlog, số bản ghi Notification/Inbox và DLQ trước và sau. Chỉ replay queue Notification sau khi kiểm tra nguyên nhân. Dùng fixture QA hoặc harness cô lập khi cần mô phỏng lỗi SQL/RabbitMQ, giữ dịch vụ hạ tầng MAIN tiếp tục chạy.

## Kiểm tra từ thao tác nghiệp vụ trên MAIN

Dùng riêng hai tài khoản QA, đặt tên tin và hợp đồng bắt đầu bằng `[QA NOTIFICATION]`. Theo dõi Outbox từ thao tác đăng tin và duyệt đơn đến lập hợp đồng, sửa bản nháp và ký. Sau khi ký, kiểm tra thông báo ký quỹ, đặt cọc, đề nghị hủy và tranh chấp khi hợp đồng còn Active. Kiểm tra thông báo quyết định Admin sau khi Payment xác nhận. Sau đó nộp, nghiệm thu và đối chiếu `PaymentCompleted` với số thực nhận trong ví QA.

Đối chiếu từng `EventId` trong Outbox, Inbox và các bản ghi Notification. Mỗi sự kiện có một Inbox và một thông báo cho mỗi người nhận dự kiến. Mở liên kết trên Chrome ở đúng vai trò và ghi nhận `CorrelationId`. So sánh dấu vân tay ví và hợp đồng ngoài fixture trước và sau. Nếu browser gián đoạn sau khi thao tác, kiểm tra Outbox và sổ giao dịch rồi tiếp tục từ checkpoint đã commit.
