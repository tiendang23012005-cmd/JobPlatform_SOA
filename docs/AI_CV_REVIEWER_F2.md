# F2 — Trợ lý CV AI

Freelancer dùng F2 để rà soát hồ sơ đã lưu, hỏi cách cải thiện CV và đối chiếu kỹ năng với một tin tuyển dụng. Profile, tìm việc và ứng tuyển tiếp tục dùng các API nghiệp vụ hiện có.

## Kiến trúc và API

Blazor gửi JWT qua API Gateway tới Identity API. Identity kiểm tra tài khoản đang hoạt động, đã xác minh và có role Freelancer. Mã người dùng lấy từ claim `sub`. DTO từ chối các trường ngoài hợp đồng, kể cả `userId`.

| API | Request | Response thành công |
| --- | --- | --- |
| `POST /api/v1/cv/review` | `{}` hoặc `{"jobId":"GUID"}` | Điểm tổng và bốn điểm thành phần, điểm mạnh, mục cần cải thiện, mục còn thiếu, gợi ý, `jobComparison` nếu có, `mode` và `remaining` |
| `POST /api/v1/cv/chat` | `{"question":"CV còn thiếu gì?","history":[]}` | `answer`, `mode`, `remaining` |

`history` chứa các cặp `{"role":"user","text":"…"}` và `{"role":"assistant","text":"…"}` luân phiên. Câu hỏi tối đa 500 ký tự, tối đa 6 tin gần nhất, mỗi tin tối đa 1.000 ký tự và cả lịch sử tối đa 4.000 ký tự. Hai API giới hạn request 48 KiB. Chat ở bộ nhớ của component Blazor và có thể xóa bất cứ lúc nào sau khi yêu cầu hiện tại kết thúc.

Identity đọc `Profiles.Bio`, `Profiles.Skills` và dùng `ProfileData.LoadAsync` của F1 để lấy kinh nghiệm, học vấn theo người gọi. Đánh giá dùng dữ liệu đã lưu. File CV và bản nháp được parse trong F1 chỉ tham gia khi thành viên chủ động lưu nội dung vào hồ sơ. Giao diện cho sao chép gợi ý để người dùng tự chọn chỉnh sửa.

Khi có `jobId`, Identity dùng typed HttpClient tới `Services:Job` và `GET /api/v1/jobs/{id}/summary`. Route hiện kiểm tra JWT, quyền chủ tin và trạng thái công khai. Identity chuyển tiếp Bearer của người dùng cho Job và giữ nguyên quy tắc truy cập. `X-Internal-Api-Key` trong F1 được dùng cho các endpoint hồ sơ nội bộ khác. Job Summary có timeout 2 giây mỗi lần thử, tối đa một lần thử lại cho lỗi tạm thời và circuit breaker. `jobComparison` trả `jobId`, `jobTitle`, `matchedSkills`, `missingSkills`, `relevantStrengths`, `improvementSuggestions` và `overallAssessment`. Kỹ năng được so khớp theo văn bản chuẩn hóa Unicode, khoảng trắng và chữ hoa thường.

## Điểm số và AI

Điểm tổng là tổng có trọng số của bốn tiêu chí, làm tròn trên thang 100. Kết quả phản ánh hồ sơ đang lưu.

| Tiêu chí | Trọng số | Cách tính |
| --- | --- | --- |
| Đầy đủ | 30% | Mỗi mục giới thiệu, kỹ năng, kinh nghiệm/dự án, học vấn đóng góp 25 điểm. |
| Rõ ràng | 25% | Độ dài giới thiệu hợp lý tối đa 60 điểm, mô tả kinh nghiệm đủ chi tiết 20 điểm, mốc thời gian đầy đủ 20 điểm. |
| Kỹ năng | 25% | Tối đa 60 điểm theo số kỹ năng lưu, thêm tối đa 40 điểm khi kỹ năng có xuất hiện trong mô tả kinh nghiệm. |
| Thành tích | 20% | Mô tả và chi tiết đóng góp tối đa 50 điểm. Thêm 50 điểm khi có chỉ số với đơn vị nhận diện được trong mô tả. |

Điểm rõ ràng dùng dấu hiệu về cấu trúc và độ dài. Gợi ý đọc soát câu văn, ngữ pháp và bố cục được đưa vào danh mục hành động. Số liệu do người dùng khai phải tự kiểm chứng.

F2 dùng cùng `IAiClient` của F1. `Mock` chọn gợi ý theo dữ liệu và chủ đề câu hỏi. `Gemini` chọn tối đa ba mã từ danh mục gợi ý phù hợp. Identity xác minh cấu trúc JSON và từng mã, rồi tự dựng câu trả lời bằng nội dung đã kiểm soát. Điểm số và danh sách kỹ năng được tính ở backend. Họ tên, email, điện thoại và văn bản CV thô không nằm trong payload AI. Nội dung chat do người dùng nhập và lịch sử ngắn được gửi như dữ liệu. Blazor hiển thị bằng văn bản, không thực thi HTML từ LLM.

Khi `AI__Provider=Gemini` và có khóa, cấu hình F1 dùng Gemini. Khi thiếu khóa thì dùng Mock và giao diện ghi rõ. Nếu Gemini được chọn và trả lỗi, F2 báo lỗi tạm thời. Mock và Gemini dùng cùng quy tắc validation.

## Hạn mức, lỗi và sự kiện

Gateway giữ hạn mức F1 cho `/api/v1/cv/*`. Identity cấp riêng 5 lượt Review và 15 lượt Chat mỗi ngày UTC theo UserId, có thể đổi bằng `AI__CvReview__ReviewsPerDay` và `AI__CvReview__ChatsPerDay`. Quota tính khi lượt gọi AI được nhận, kể cả trường hợp AI trả lỗi. Yêu cầu cùng loại đang xử lý trả `409`. Hết lượt trả `429` kèm `Retry-After`, cấp lại vào 07:00 giờ Việt Nam. Logout/login giữ quota trong tiến trình hiện tại. Khởi động lại Identity sẽ đặt lại quota. Nhiều replica cần quota chia sẻ trước khi áp giới hạn chi phí chung.

`401` khi thiếu phiên hợp lệ, `403` khi sai quyền hoặc tài khoản không còn hợp lệ, `400` khi dữ liệu sai, `404` khi tin không khả dụng và `503` khi AI hoặc Job Summary lỗi. UI chỉ gửi lại khi người dùng chủ động. Không lưu prompt hoặc lịch sử chat vào SQL hoặc log.

Review thành công ghi `CvReviewed` qua Outbox Identity đã có. Payload gồm `EventId`, `EventType`, `CorrelationId`, `SchemaVersion=1`, `OccurredAt`, `UserId`, `JobId` tùy chọn và `Mode`. Identity chỉ trả thành công sau khi ghi Outbox. Chat và Review lỗi không phát sự kiện Review thành công. Publisher gửi theo cơ chế at-least-once. Consumer tương lai cần chống trùng theo `EventId`. F2 dùng schema hiện có và không bổ sung migration.

## Chạy local và demo

Dùng cấu hình trong [TEAM_SETUP.md](TEAM_SETUP.md). Docker Compose đặt `Services__Job=http://job-api:8080/` và mặc định `AI__Provider=Mock`. Nếu chạy Identity trên host, đặt `Services__Job` tới URL Job local, dùng cùng cấu hình JWT với Gateway và Job. Bật Gemini bằng khóa local riêng nếu được cấp.

1. Đăng nhập Freelancer đã xác minh, mở `/profile`, bấm **Đánh giá CV**. Kiểm tra điểm và gợi ý theo hồ sơ đã lưu.
2. Mở **Trợ lý CV AI**, hỏi cách cải thiện phần giới thiệu rồi hỏi tiếp. Dùng **Xóa cuộc trò chuyện** để xóa trạng thái trên trang.
3. Mở `/tim-viec`, chọn **Xem chi tiết** trên một tin có sẵn rồi bấm **Đánh giá CV của tôi cho tin này**.
4. Có thể cấu hình `AI__CvReview__MockFaultUserId` trực tiếp trên tiến trình Identity Mock với GUID Freelancer QA cụ thể. Hai câu `qa-f2:timeout` và `qa-f2:invalid-json` chỉ kích hoạt fixture cho tài khoản đó. Bỏ cấu hình này sau kiểm thử.

~~~powershell
dotnet build JobPlatform.sln -c Release
dotnet run --project tests/Finance.Integration/Finance.Integration.csproj -c Release -- --cv-reviewer
~~~

Bộ kiểm thử F2 dùng SQLite in-memory và dữ liệu tổng hợp để kiểm tra điểm, lựa chọn gợi ý, quota đồng thời, JSON lỗi, quyền truy cập dữ liệu và Outbox.

## Kết quả kiểm thử ngày 16/12/2026

- Build Release thành công với 0 lỗi và 0 cảnh báo. Kiểm thử F2 đạt 12/12, Wallet 26/26, Finance 21/21 và Notification 23/23.
- Chrome tại `localhost:5100` đi qua Gateway MAIN và Identity Mock. Đánh giá CV, chat hai lượt, so sánh với Job Summary có sẵn, phân quyền, lỗi AI, nhấn lặp và quota sau đăng nhập lại đều đạt. Đã kiểm tra giao diện ở 320, 375, 768, 1024 và 1440 px.
- Gemini thật chưa kiểm thử vì môi trường local không có API key. Khi cần nghiệm thu với Gemini, dùng tài khoản QA và số lượt giới hạn.
- SQL MAIN ghi nhận 5 event `CvReviewed` từ các lần kiểm thử, tất cả có metadata hợp lệ và đã publish. Dấu vân tay hồ sơ, ví, giao dịch, hợp đồng và Job khớp trước/sau.
- MAIN đã chạy migration `20261212150000_CvProfileExpansion` có sẵn từ F1 sau khi sao lưu và kiểm tra `IdentityDb`. Job API và Gateway được dựng lại vì image cũ còn thiếu route F1. Sau kiểm thử Identity trở về cấu hình Mock mặc định với quota 5 Review và 15 Chat.

## Bàn giao

F3 có thể tái sử dụng Profile Summary, Job Summary và AI client của F1. Điểm CV ở F2 đo chất lượng trình bày của một hồ sơ. Điểm này và kết quả đối chiếu một tin không phải điểm xếp hạng ứng viên hay danh sách công việc. Nhánh bàn giao là `Manh` qua Pull Request vào `main`.
