# JobPlatform_SOA

Nền tảng kết nối việc làm bán thời gian và tự do. Blazor WebAssembly gọi API Gateway. Identity, Job, Contract, Payment và Notification là các API ASP.NET Core .NET 8.

## Hướng dẫn thành viên nhóm

Đọc [Hướng dẫn setup Windows 11](docs/TEAM_SETUP.md) để chọn đúng nhánh, tạo `.env`, khởi tạo database, tạo tài khoản qua OTP, bật Wallet LocalWalletQa và xử lý lỗi thường gặp.

## Quick Start

1. Cài Git, .NET 8 SDK và Docker Desktop với Linux containers. Clone hoặc pull nhánh tích hợp theo [mục A1 hoặc B](docs/TEAM_SETUP.md).
2. Tạo `.env` theo [mục A2](docs/TEAM_SETUP.md#a2-tạo-cấu-hình-riêng). Bước này cấu hình Mailpit local để nhận OTP.
3. Mở Docker Desktop. Tại thư mục chứa `JobPlatform.sln`, chạy:

~~~powershell
$compose = @('--env-file', '.env', '-p', 'jobplatform-moi', '-f', 'docker-compose.yml', '-f', 'scripts/docker-compose.local.yml')
docker compose @compose --profile smtp-sandbox config --quiet
if ($LASTEXITCODE) { throw 'Cấu hình Compose chưa hợp lệ.' }
docker compose @compose --profile smtp-sandbox up -d --build
if ($LASTEXITCODE) { throw 'Compose khởi động chưa thành công.' }
dotnet run --project src/Client.Blazor/Client.Blazor.csproj --launch-profile http
~~~

4. Mở [Blazor](http://localhost:5100), [Gateway health](http://localhost:5000/health) và [Mailpit](http://localhost:8025). Các API tự chạy migration khi khởi động. Xem [các bước kiểm tra dịch vụ và tạo tài khoản](docs/TEAM_SETUP.md#a4-chạy-blazor-và-kiểm-tra-dịch-vụ).

Nếu đã có stack local hoặc database, xem [mục B](docs/TEAM_SETUP.md#b-thành-viên-đã-có-source-và-dữ-liệu) trước khi đổi file Compose. Chi tiết vận hành thông báo có ở [runbook Notification](docs/notification-runbook.md).
