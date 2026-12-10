# Hướng dẫn thành viên nhóm — JobPlatform_SOA

Tài liệu dùng cho Windows 11. Docker chạy SQL Server, RabbitMQ, năm API nghiệp vụ và Gateway. Blazor WebAssembly chạy trên Windows, truy cập tại [localhost:5100](http://localhost:5100). Mỗi máy có cấu hình, tài khoản QA và dữ liệu riêng.

Ví dụ dùng nhánh tích hợp `Manh` và Docker Compose project `jobplatform-moi`. Bản hướng dẫn được đối chiếu với `Manh` tại `e53f50a`. Ở thời điểm đối chiếu, `origin/main` tại `6e7aa3a` chưa chứa toàn bộ cấu hình và chức năng Wallet/Notification trong tài liệu. Khi nhóm trưởng chuyển điểm tích hợp sang `main`, dùng nhánh `main` sau khi các thay đổi đã được merge.

## A. Thành viên mới

### A1. Cài công cụ và clone

- Cài Git, **.NET 8 SDK** và Docker Desktop với WSL 2, chọn **Linux containers**. Repo dùng `net8.0` và không khóa bản vá bằng `global.json`. Dockerfile dùng SDK/ASP.NET Runtime `8.0`. Docker Compose cần từ **2.24.4** để dùng `!override`. [Cài Git](https://git-scm.com/install/windows) · [Cài .NET trên Windows](https://learn.microsoft.com/en-us/dotnet/core/install/windows) · [Cài Docker Desktop](https://docs.docker.com/desktop/setup/install/windows-install/) · [Tài liệu Compose override](https://docs.docker.com/reference/compose-file/merge/)
- Mở Docker Desktop và chờ engine chạy. Lần build đầu cần kết nối GitHub, NuGet, Microsoft Container Registry và Docker Hub. Chạy các lệnh sau trong PowerShell tại thư mục bạn muốn lưu project.

~~~powershell
git --version
dotnet --list-sdks
wsl --status
docker context show
docker info --format '{{.OSType}}'
docker compose version

git clone --branch Manh https://github.com/tiendang23012005-cmd/JobPlatform_SOA.git
Set-Location .\JobPlatform_SOA
git status --short --branch
~~~

Kết quả `docker info` phải là `linux`. Nếu repo yêu cầu quyền truy cập, đăng nhập bằng tài khoản GitHub được nhóm cấp quyền.

Kiểm tra `dotnet --version` để biết SDK đang được chọn. Khi đổi SDK trên máy đã build Blazor, chạy `dotnet restore JobPlatform.sln --force` rồi build lại để tạo bộ tài nguyên WebAssembly cho SDK mới.

### A2. Tạo cấu hình riêng

Chạy một lần tại thư mục chứa `JobPlatform.sln`. Đoạn lệnh tạo mật khẩu và khóa riêng bằng bộ sinh ngẫu nhiên, giữ nguyên nếu đã có `.env`. Cấu hình trong ví dụ dùng Mailpit để nhận OTP trên máy local. Có thể mở `.env` bằng trình soạn thảo để xem thông tin Admin local khi cần đăng nhập.

~~~powershell
if (Test-Path -LiteralPath .env) { throw 'Đã có .env. Xem mục B để cập nhật cấu hình hiện có.' }

function New-LocalRandomHex {
    $bytes = [byte[]]::new(32)
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [BitConverter]::ToString($bytes).Replace('-', '')
}

$config = Get-Content -LiteralPath .env.example -Raw -Encoding UTF8
$values = @{
    SA_PASSWORD         = 'A9!' + (New-LocalRandomHex)
    JWT_KEY             = New-LocalRandomHex
    RABBITMQ_PASSWORD   = New-LocalRandomHex
    INTERNAL_API_KEY    = New-LocalRandomHex
    SEED_ADMIN_PASSWORD = 'A9!' + (New-LocalRandomHex)
    SMTP_HOST           = 'mailpit'
    SMTP_PORT           = '1025'
    SMTP_FROM           = 'no-reply@example.test'
    SMTP_ENABLE_SSL     = 'false'
}
foreach ($name in $values.Keys) {
    $config = $config -replace ('(?m)^' + $name + '=[^\r\n]*'), ($name + '=' + $values[$name])
}
[IO.File]::WriteAllText((Join-Path (Get-Location) '.env'), $config, [Text.UTF8Encoding]::new($false))
Remove-Variable config,values
git check-ignore -- .env .local/wallet-qa.compose.yml
~~~

| Biến | Cách dùng |
| --- | --- |
| `SA_PASSWORD` | SQL Server local và chuỗi kết nối của năm API. Với volume đã có, dùng đúng mật khẩu hiện tại của SQL Server. |
| `JWT_KEY` | Một khóa riêng dùng chung cho Identity, Gateway và các API. Đổi khóa làm phiên đăng nhập cũ hết hiệu lực. |
| `RABBITMQ_USER`, `RABBITMQ_PASSWORD` | Thông tin broker local dùng chung cho các publisher/consumer. Volume RabbitMQ đã tồn tại giữ thông tin tài khoản của nó. |
| `INTERNAL_API_KEY` | Khóa riêng dùng chung cho các lời gọi nội bộ đã được cấu hình trong Compose. |
| `SEED_ADMIN_EMAIL`, `SEED_ADMIN_PASSWORD` | Overlay local truyền hai biến này cho Identity. Identity chỉ seed Admin khi `IdentityDb` chưa có Admin. |
| `SMTP_HOST`, `SMTP_PORT`, `SMTP_USER`, `SMTP_PASSWORD`, `SMTP_FROM`, `SMTP_ENABLE_SSL` | Mailpit trong mạng Docker dùng `mailpit:1025`, để trống User/Password, tắt TLS trong sandbox. |
| `CONTRACT_ENVIRONMENT`, `PAYMENT_ENVIRONMENT`, `PAYMENT_SIMULATOR_ENABLED`, `PAYMENT_SIMULATOR_SIGNING_KEY` | Giữ mặc định trong file mẫu. Overlay local mặc định tắt nạp mô phỏng. Cấu hình Wallet QA dùng file riêng, xem mục C. |

Compose ưu tiên biến đã có trong môi trường PowerShell khi nội suy. Dùng cửa sổ mới nếu phiên cũ còn biến cấu hình từ stack khác. Giữ `.env` bên ngoài các channel chia sẻ và tránh in cấu hình đã resolve bằng `docker compose config`. Dùng `config --quiet` hoặc `config --services`.

### A3. Build, chạy Docker và tạo database

~~~powershell
$project = 'jobplatform-moi'
$compose = @('--env-file', '.env', '-p', $project, '-f', 'docker-compose.yml', '-f', 'scripts/docker-compose.local.yml')
docker compose @compose --profile smtp-sandbox config --quiet
if ($LASTEXITCODE) { throw 'Cấu hình Compose chưa hợp lệ.' }
docker compose @compose --profile smtp-sandbox up -d --build
if ($LASTEXITCODE) { throw 'Compose khởi động chưa thành công.' }
docker compose @compose --profile smtp-sandbox ps

dotnet build JobPlatform.sln -c Release
~~~

Trên máy mới, Docker tạo volume `jobplatform-moi_sqldata` và `jobplatform-moi_rabbitmqdata`. Năm API đợi SQL Server và RabbitMQ sẵn sàng. Khi khởi động với cấu hình mặc định, mỗi API dùng EF Core để tạo database riêng và áp dụng migration. Identity seed Admin sau khi chạy migration. Chạy `up` với cùng tên project để tiếp tục dùng các volume đó.

| Service Compose | Project hoặc image | Cổng host | Database / kiểm tra |
| --- | --- | --- | --- |
| `sqlserver` | SQL Server 2022 | 14330 | Volume `sqldata` |
| `rabbitmq` | RabbitMQ 3 Management | 5672, 15672 | Volume `rabbitmqdata`, [trang quản trị](http://localhost:15672) |
| `identity-api` | `src/Services/Identity.Api` | 5001 | `IdentityDb` · `/health` · `/swagger` |
| `job-api` | `src/Services/Job.Api` | 5002 | `JobDb` · `/health` · `/swagger` |
| `contract-api` | `src/Services/Contract.Api` | 5003 | `ContractDb` · `/health` · `/swagger` |
| `payment-api` | `src/Services/Payment.Api` | 5004 | `PaymentDb` · `/health` · `/swagger` |
| `notification-api` | `src/Services/Notification.Api` | 5005 | `NotificationDb` · `/health` · `/health/live` · `/swagger` |
| `gateway` | `src/ApiGateway` | 5000 | YARP gọi tên service Docker tại cổng nội bộ 8080 |
| `mailpit` | Mailpit, profile `smtp-sandbox` | 8025 | [Hộp thư sandbox](http://localhost:8025). SMTP 1025 chỉ trong mạng Docker |
| Blazor | `src/Client.Blazor` | 5100 | Profile `http`. Browser gọi Gateway 5000 |

`src/Shared.Contracts` chứa DTO và sự kiện dùng chung. `src/Shared.Infrastructure` cung cấp xác thực, RabbitMQ và Outbox. Hai project thư viện không có cổng riêng. SQL Server và RabbitMQ có Docker health check. Kiểm tra readiness của từng API bằng HTTP, kể cả khi Compose chỉ ghi `Up`.

### A4. Chạy Blazor và kiểm tra dịch vụ

Mở một PowerShell khác tại repo, giữ cửa sổ này chạy trong lúc sử dụng giao diện.

~~~powershell
dotnet run --project src/Client.Blazor/Client.Blazor.csproj --launch-profile http
~~~

Mở đúng `http://localhost:5100`. `wwwroot/appsettings.json` trả `GatewayUrl=http://localhost:5000` và Gateway cho phép origin `http://localhost:5100`. Dùng đúng hostname và cổng đó để khớp CORS. Các API trong Docker dùng cấu hình định tuyến theo tên service từ `src/ApiGateway/appsettings.json`. Profile Development của Gateway dành cho API chạy trực tiếp trên host.

Chạy trong terminal tại repo sau khi các container đã chạy. Nếu một API đang migrate, chờ rồi kiểm tra lại một lần.

~~~powershell
foreach ($port in 5000..5005) {
    curl.exe -fsS "http://localhost:$port/health"
    if ($LASTEXITCODE) { throw "Chưa sẵn sàng: HTTP cổng $port" }
}
foreach ($route in 'auth','jobs','contracts','wallet','notifications') {
    curl.exe -fsS "http://localhost:5000/api/v1/$route/ping"
    if ($LASTEXITCODE) { throw "Gateway chưa kết nối được $route" }
}
curl.exe -fsS http://localhost:5100/appsettings.json
~~~

### A5. Tạo tài khoản và chạy thử

1. Vào `/login` bằng `SEED_ADMIN_EMAIL` và `SEED_ADMIN_PASSWORD` của máy mình. Kiểm tra `/admin/users`. Với database cũ, dùng Admin đã được seed trước đó. Sửa `SEED_ADMIN_PASSWORD` không đổi mật khẩu tài khoản hiện có.
2. Tạo một Nhà tuyển dụng và một Freelancer qua `/register` bằng email QA khác nhau thuộc `example.test`. Mở Mailpit tại `http://localhost:8025`, lấy OTP của từng tài khoản, nhập tại `/verify` trong 5 phút rồi đăng nhập. Identity quản lý role. Dùng hồ sơ trình duyệt riêng để tránh lẫn phiên đăng nhập.
3. Nhà tuyển dụng đăng tin QA, Admin duyệt. Freelancer mở `/tim-viec`, ứng tuyển. Nhà tuyển dụng chấp nhận đơn và mở `/hop-dong` để lập bản nháp. Freelancer thấy hợp đồng mới và thông báo tại `/notifications`. Database mới sẽ chưa có hợp đồng cho đến khi chạy luồng này.
4. Mở Ví tại `/soon/vi` để kiểm tra số dư và lịch sử của tài khoản local. Nạp mô phỏng mặc định tắt. Mục C hướng dẫn bật cho từng tài khoản QA. Dừng kiểm thử thông thường ở bản nháp và màn hình Ví.

## B. Thành viên đã có source và dữ liệu

1. Xem nhánh và thay đổi hiện tại. Chỉ dùng `pull --ff-only` khi working tree sạch và nhánh đúng với phiên bản nhóm trưởng yêu cầu.

~~~powershell
git status --short --branch
git branch -vv
git diff --stat
git diff --cached --stat

# Khi working tree sạch và nhóm đang dùng nhánh Manh
git switch Manh
git pull --ff-only origin Manh
~~~

Nếu có file sửa hoặc chưa được Git theo dõi, dừng trước khi pull. Xem từng thay đổi, lưu phần cần giữ vào nhánh công việc theo quy trình nhóm. Khi chỉ cần đọc phiên bản mới mà vẫn giữ nguyên thư mục đang làm, có thể tạo worktree ở thư mục bên cạnh.

~~~powershell
git fetch origin
git worktree add --detach ..\JobPlatform_SOA-review origin/Manh
~~~

Nếu `--ff-only` báo hai nhánh đã rẽ lịch sử, giữ commit local và thống nhất với nhóm cách tích hợp. Worktree dùng để đọc hoặc build. Với Docker local, tiếp tục dùng workspace và bộ file Compose đang quản lý đúng stack đó.

2. So sánh các tên biến trong `.env.example` với file hiện có. Mở `.env` để bổ sung những biến thiếu. Giữ mật khẩu SQL, RabbitMQ, khóa JWT và cấu hình SMTP đang sử dụng.

~~~powershell
$keys = { param($path) @(Get-Content -LiteralPath $path | ForEach-Object {
    if ($_ -match '^\s*([A-Z][A-Z0-9_]*)=') { $Matches[1] }
}) }
$existing = & $keys '.env'
(& $keys '.env.example') | Where-Object { $_ -notin $existing }
docker compose ls
~~~

Nếu đã dùng override riêng, xem `CONFIG FILES` trong `docker compose ls` và giữ tên project, volume, binding cùng các thiết lập cần thiết. Chuyển sang overlay mới có thể tạo lại container để cập nhật cổng và biến môi trường. Lập kế hoạch chuyển nếu stack đang được người khác dùng. Giữ bản sao lưu của dữ liệu đang phát triển trước khi nâng cấp schema.

3. Kiểm tra migration trong source và SQL. Dùng PowerShell tại repo và tên project thật. Các lệnh sau chỉ đọc lịch sử đã áp dụng và giữ mật khẩu bên trong container.

~~~powershell
$project = 'jobplatform-moi'
function Invoke-LocalSqlRead {
    param([string]$Database, [string]$Query)
    $payload = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Query))
    $command = 'echo $2 | base64 -d | SQLCMDPASSWORD=$MSSQL_SA_PASSWORD /opt/mssql-tools18/bin/sqlcmd -C -b -W -h -1 -S localhost -U sa -d $1'
    docker compose -p $project exec -T sqlserver sh -c $command _ $Database $payload
    if ($LASTEXITCODE) { throw "Không đọc được $Database." }
}

Invoke-LocalSqlRead master "SET NOCOUNT ON; SELECT name FROM sys.databases WHERE name IN (N'IdentityDb', N'JobDb', N'ContractDb', N'PaymentDb', N'NotificationDb') ORDER BY name;"
foreach ($service in 'Identity','Job','Contract','Payment','Notification') {
    Write-Host "$service migrations trong source:"
    Get-ChildItem "src/Services/$service.Api/Migrations" -Filter '*.Designer.cs' |
        ForEach-Object { $_.Name -replace '\.Designer\.cs$', '' }
    Write-Host "$service migrations da ap dung:"
    Invoke-LocalSqlRead "${service}Db" 'SET NOCOUNT ON; SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId;'
}
~~~

Trước khi cập nhật, xem phương thức `Up` của migration mới. Nếu gặp thao tác làm mất dữ liệu, migration lỗi hoặc SQL đã có ID mà source không còn, dừng cập nhật và trao đổi với nhóm. Có thể tạo SQL idempotent để review ngoại tuyến bằng EF Core 8. Ví dụ cho Payment, chạy trong một cửa sổ PowerShell mới rồi đóng cửa sổ sau khi xem xong.

~~~powershell
dotnet tool install --tool-path obj/ef-tools dotnet-ef --version '8.0.*'
dotnet build JobPlatform.sln -c Release
$env:Database__AutoMigrate = 'false'
$env:Logging__EventLog__LogLevel__Default = 'None'
$env:ConnectionStrings__Default = 'Server=127.0.0.1,1;Database=MigrationPreview;Integrated Security=true;TrustServerCertificate=true'
$env:Jwt__Key = [Guid]::NewGuid().ToString('N') + [Guid]::NewGuid().ToString('N')
$env:RabbitMq__User = 'offline-preview'
$env:RabbitMq__Password = [Guid]::NewGuid().ToString('N')
$env:InternalApi__Key = [Guid]::NewGuid().ToString('N')
.\obj\ef-tools\dotnet-ef.exe migrations script --idempotent --no-build --project src/Services/Payment.Api --configuration Release --output obj/payment-preview.sql
~~~

4. Rebuild các service thực sự đổi, dùng đúng tập file Compose đã chọn ở A3 hoặc C. Ví dụ khi chỉ Notification đổi. Nếu `Shared.Contracts` hoặc `Shared.Infrastructure` thay đổi, rebuild tất cả API/Gateway và build lại Blazor. Khi chỉ cần khởi động lại container với cấu hình hiện có, dùng `restart`. Dùng `up` khi đổi image hoặc biến môi trường.

~~~powershell
docker compose @compose --profile smtp-sandbox up -d --no-deps --build notification-api
docker compose @compose logs --tail 80 notification-api
docker compose @compose --profile smtp-sandbox ps
~~~

Chạy lại kiểm tra ở A4 và truy vấn migration. Dừng Blazor bằng Ctrl+C ở terminal đang chạy rồi chạy lại lệnh `dotnet run`. Nếu danh sách contract hoặc ví trống, xác minh tài khoản và đúng project trước khi kết luận dữ liệu bị mất.

## C. Wallet LocalWalletQa

Dùng trên máy thành viên với tài khoản QA tự tạo và dữ liệu dev của máy đó. Production chặn simulator kể cả khi cờ bật. `LocalWalletQa` yêu cầu allowlist theo UserId, JWT hợp lệ, tài khoản đủ điều kiện và callback HMAC qua loopback trong container Payment. Chỉ cổng localhost được publish cho Gateway và Payment. Dùng chung nút Ví hiện có và cơ chế kiểm tra chủ ví của Payment.

1. Lấy GUID của tài khoản QA đã xác minh từ `GET /api/v1/users/me` khi đăng nhập, hoặc đọc theo đúng email bằng đoạn SELECT sau. Lấy tài khoản đã tạo ở A5. Thêm đúng email nếu tài khoản local có tên khác.

~~~powershell
Invoke-LocalSqlRead IdentityDb "SET NOCOUNT ON; SELECT Id, Email, Role FROM dbo.Users WHERE IsVerified = 1 AND Status = N'Active' AND Email IN (N'employer-qa@example.test', N'freelancer-qa@example.test');"
~~~

2. Nhập từng GUID khi được hỏi. Mỗi lần chạy, truyền **toàn bộ** danh sách được phép trên máy đó. Script tạo HMAC riêng lần đầu và dùng lại khi cập nhật allowlist. File `.local/wallet-qa.compose.yml` chứa khóa local. Script chỉ ghi file trong workspace, Compose chỉ áp dụng khi bạn chạy lệnh tiếp theo.

~~~powershell
$ids = @(
    [Guid](Read-Host 'UserId Employer QA')
    [Guid](Read-Host 'UserId Freelancer QA')
)
.\scripts\Set-WalletQa.ps1 -UserId $ids
~~~

Nếu PowerShell chặn script do chính sách máy, xem nội dung script và đặt `Set-ExecutionPolicy -Scope Process RemoteSigned` khi quy định của máy cho phép. Sau đó chạy lại lệnh trong cửa sổ này.

~~~powershell
$walletQa = $compose + @('-f', '.local/wallet-qa.compose.yml')
docker compose @walletQa --profile smtp-sandbox config --quiet
if ($LASTEXITCODE) { throw 'Cấu hình Wallet QA chưa hợp lệ.' }
docker compose @walletQa --profile smtp-sandbox up -d --no-deps --no-build payment-api
curl.exe -fsS http://localhost:5004/health
~~~

3. Với tài khoản QA trong allowlist, mở `/soon/vi`, kiểm tra có form và `canTopUp: true` trong response `GET /api/v1/wallet/me` ở tab Network. Dùng một tài khoản đã xác minh ngoài allowlist để kiểm tra `canTopUp: false`. Mỗi tài khoản chỉ thao tác với ví cá nhân. Không ghi JWT hoặc response chứa thông tin cá nhân vào log bàn giao.

Sau `restart` thông thường, container giữ cấu hình đã áp dụng. Khi chạy `up`, rebuild hoặc tạo lại Payment, truyền cùng `@walletQa` để giữ chế độ QA. Để trở lại cấu hình Production, dùng hai file Compose ban đầu:

~~~powershell
docker compose @compose --profile smtp-sandbox up -d --no-deps --no-build payment-api
curl.exe -fsS http://localhost:5004/health
~~~

Mở lại Ví và xác nhận `canTopUp: false`. Giữ file local nếu muốn dùng lại đúng HMAC và danh sách cũ. Trước khi dùng Docker ở máy khác, tự tạo khóa, UserId và database của máy đó.

## D. Notification, RabbitMQ và SMTP

- `/health/live` của Notification kiểm tra HTTP. `/health` kiểm tra cả SQL và RabbitMQ. Notification xử lý sự kiện sau khi publisher xác nhận gửi từ Outbox tới exchange `jobplatform.events`. Consumer ghi kết quả In-App cùng Inbox `ProcessedEvents` và chống trùng bằng `EventId`.
- Trong luồng A5, dùng một tài khoản khác để kiểm tra chuông, số chưa đọc, danh sách `/notifications` và liên kết đến đúng tin hoặc hợp đồng. F5 và kiểm tra lại với đúng người nhận.
- Nếu bỏ Mailpit, các thông báo nghiệp vụ In-App vẫn có thể hoạt động. Consumer OTP cần SMTP. Bản hiện tại không có fallback lấy OTP qua log. Mailpit chỉ nhận thư thử nghiệm qua mạng Docker, giao diện được giới hạn tại localhost. SMTP gửi email thật cần cấu hình và kiểm thử riêng. [Mailpit Docker và các cổng mặc định](https://mailpit.axllent.org/docs/install/docker/)

~~~powershell
docker compose @compose exec -T rabbitmq rabbitmq-diagnostics -q ping
docker compose @compose exec -T rabbitmq rabbitmqctl list_queues name messages_ready messages_unacknowledged consumers
docker compose @compose exec -T rabbitmq rabbitmqctl list_bindings source_name destination_name routing_key
curl.exe -fsS http://localhost:5005/health/live
curl.exe -fsS http://localhost:5005/health
curl.exe -fsS -o NUL http://localhost:8025/
~~~

Đối chiếu `EventId` hoặc `CorrelationId` giữa publisher và Notification. Đoạn truy vấn sau dùng hàm đọc SQL ở mục B, tránh in payload sự kiện đăng ký vì payload có OTP. Có thể thay `ContractDb` bằng database của service phát sự kiện đang điều tra.

~~~powershell
Invoke-LocalSqlRead ContractDb 'SET NOCOUNT ON; SELECT EventType, COUNT(*) AS Pending FROM dbo.OutboxMessages WHERE PublishedAt IS NULL GROUP BY EventType;'
Invoke-LocalSqlRead NotificationDb 'SET NOCOUNT ON; SELECT COUNT(*) AS InboxEvents FROM dbo.ProcessedEvents; SELECT EventType, COUNT(*) AS InApp FROM dbo.Notifications GROUP BY EventType;'
~~~

Nếu xử lý lỗi, consumer thử tối đa 3 lần, chờ 1 giây rồi 2 giây. Message lỗi vượt giới hạn hoặc không đọc được có thể vào queue `.dlq`. Admin xem ở `/admin` hoặc API `GET /api/v1/admin/dlq`. Sau khi xác định nguyên nhân và kiểm tra Inbox, Admin có thể xử lý lại message đầu queue Notification đã xác định bằng UI hoặc `POST /api/v1/admin/dlq/{name}/reprocess`. Replay giữ `EventId` để chống trùng, có ghi người thao tác. Để nguyên các message chưa rõ nguồn và các queue tài chính. Xem chi tiết tại [runbook Notification](notification-runbook.md).

Nếu sandbox chạy nhưng OTP chưa tới, kiểm tra địa chỉ email, `SMTP_HOST=mailpit`, `SMTP_PORT=1025` và `SMTP_ENABLE_SSL=false`. Áp dụng cấu hình bằng `up -d --no-deps notification-api` với profile sandbox, sau đó dùng **Gửi lại mã** cho tài khoản QA. Với cụm Identity/Notification hiện có, tránh replay hàng loạt OTP cũ.

## E. Xử lý lỗi nhanh

Các lệnh dùng biến `$compose` ở A3, hoặc `$walletQa` khi quản lý Payment đã bật QA. Đọc log cục bộ, lọc thông tin nhạy cảm trước khi gửi cho nhóm.

| Hiện tượng | Lệnh kiểm tra | Cách xử lý |
| --- | --- | --- |
| Docker không chạy hoặc sai engine | `docker context show`, `docker info --format '{{.OSType}}'`, `wsl --status` | Mở Docker Desktop và chọn Linux containers. Chờ engine rồi chạy lại `docker compose @compose ps`. |
| Cổng đã bị chiếm | `Get-NetTCPConnection -State Listen -LocalPort 5000,5001,5002,5003,5004,5005,5100,5672,15672,14330,8025 -ErrorAction SilentlyContinue`, `docker compose ls` | Xác định tiến trình theo `OwningProcess`. Tắt đúng frontend/container cũ nếu thuộc phiên của mình. Dùng stack hiện có thay vì khởi động stack thứ hai cùng cổng. |
| Gateway trả 502/503 | `curl.exe -i http://localhost:5000/api/v1/contracts/ping`, `curl.exe -i http://localhost:5003/health`, `docker compose @compose logs --tail 80 gateway contract-api identity-api` | Nếu backend không lắng nghe, kiểm tra container và dependency. Nếu API nghiệp vụ trả 503 khi Identity lỗi, khôi phục Identity và chờ `Retry-After` nếu có. |
| Login 401/403 hoặc mở trang bị từ chối | `curl.exe -fsS http://localhost:5000/api/v1/auth/ping`, `docker compose @compose logs --tail 80 identity-api` | Kiểm tra đúng Gateway, mật khẩu, OTP, trạng thái Active và role. Khi đổi JWT key, dùng cùng khóa cho các service và đăng nhập lại. Admin đã có trong database cần dùng thông tin hiện tại. |
| 429 | `curl.exe -i http://localhost:5000/api/v1/auth/ping`, `docker compose @compose logs --tail 80 gateway` | Xem `Retry-After` và request trong Network. Chờ đúng thời gian, dừng request lặp. Mặc định Gateway giới hạn 100 request/60 giây theo UserId có JWT hợp lệ, khách theo IP. |
| SQL Server hoặc migration lỗi | `docker compose @compose ps sqlserver`, `docker compose @compose logs --tail 80 sqlserver payment-api`, truy vấn `__EFMigrationsHistory` ở B | Dùng đúng mật khẩu và volume cũ. Đối chiếu lịch sử với source, xem migration `Up`. Khôi phục từ backup đã kiểm tra chỉ theo quy trình riêng của nhóm. |
| RabbitMQ lỗi | `docker compose @compose exec -T rabbitmq rabbitmq-diagnostics -q ping`, `docker compose @compose logs --tail 80 rabbitmq` | Kiểm tra thông tin broker của volume hiện có, readiness, queue và consumer. Giữ message để điều tra. |
| Blazor không gọi được API | `curl.exe -fsS http://localhost:5100/appsettings.json`, `curl.exe -fsS http://localhost:5000/health` | Dùng `http://localhost:5100`, xem `GatewayUrl` và tab Network. Khởi động lại đúng Blazor nếu đang chạy sai profile. |
| Wallet báo `canTopUp: false` | `docker compose @walletQa port payment-api 8080`, `docker compose @walletQa exec -T payment-api printenv ASPNETCORE_ENVIRONMENT` | Kiểm tra Payment qua `127.0.0.1:5004`, đúng mode và đúng GUID. Áp dụng lại overlay QA nếu vừa tạo lại container bằng cấu hình mặc định. Production bị chặn theo thiết kế. |
| Notification không hiển thị | `curl.exe -i http://localhost:5005/health`, `docker compose @compose logs --tail 80 notification-api`, các lệnh queue và Outbox/Inbox ở D | Kiểm tra đúng người nhận, sự kiện đã phát và consumer có đọc. Xem DLQ khi thấy backlog hoặc không có Inbox. |
| SMTP chưa cấu hình | `docker compose @compose --profile smtp-sandbox ps mailpit`, `curl.exe -fsS -o NUL http://localhost:8025/` | Chạy profile sandbox, đối chiếu `SMTP_*` cục bộ, tạo lại Notification bằng Compose rồi gửi lại OTP. Gửi email thật cần hạ tầng được cấp riêng. |

## F. Trước khi bàn giao thay đổi

- Kiểm tra `git status --short --branch` và `git diff --check`. Chỉ stage file thuộc công việc của mình. Có thể dùng `git diff --cached --name-only` để xem lại danh sách trước khi commit.
- Giữ `.env`, `.local/`, `obj/`, `bin/`, backup SQL, khóa HMAC/JWT, mật khẩu, OTP, token, cookies và file cấu hình cá nhân ngoài Git. Chỉ chia sẻ `.env.example` với giá trị mẫu và dữ liệu đã làm sạch.
- Khi thử với database đã có dữ liệu, dùng health, truy vấn SELECT và xem UI. Các thao tác ghi nghiệp vụ dùng tài khoản và dữ liệu QA trên môi trường local được phép.
