# SCDC — Nền tảng giao tiếp trên web

SCDC là ứng dụng giao tiếp trên web dành cho nhóm bạn và cộng đồng. Mỗi cộng đồng có một không gian riêng, gọi là server. Các phòng trong server giúp tổ chức trao đổi theo chủ đề.

## Mục lục

- [Bản phát hành](#bản-phát-hành): mục tiêu v1 và nền MVP.
- [Tính năng](#tính-năng): các chức năng trong phạm vi v1.
- [Thành phần chính](#thành-phần-chính): mã nguồn, dữ liệu và công cụ.
- [Khởi chạy](#khởi-chạy): chuẩn bị môi trường phát triển.
- [Tài liệu dự án](docs/README.md): yêu cầu, thiết kế, kế hoạch và vận hành.

## Bản phát hành

- **[v1](docs/releases/v1.md)** là bản hoàn thiện đầu tiên, đang được phát triển. Bản này gồm các tính năng bên dưới.
- **[MVP](docs/releases/mvp.md)** là mốc phát triển nội bộ. Nền này đã tích hợp tài khoản, cộng đồng và nhắn tin riêng.

Trạng thái triển khai chi tiết nằm trong tài liệu của từng nhóm tính năng.

## Tính năng

Phạm vi v1 gồm:

| Nhóm | Chức năng |
|---|---|
| [Tài khoản](docs/features/accounts/README.md) | Đăng ký, xác minh email, đăng nhập và quản lý hồ sơ, mật khẩu, phiên đăng nhập. |
| [Cộng đồng](docs/features/community/README.md) | Tạo và tham gia server. Quản lý thành viên, phòng và quyền truy cập. |
| [Nhắn tin](docs/features/messaging/README.md) | Gửi văn bản và ảnh trong chat riêng, nhóm và phòng cộng đồng. Xem lịch sử, sửa tin văn bản và xóa tin nhắn. |
| [Thoại và video](docs/features/media/README.md) | Gọi riêng hoặc tham gia phòng thoại. Sử dụng micro, camera và chia sẻ màn hình. |

## Phân công và phần bổ sung

Phân công hiện hành nằm tại [kế hoạch](docs/project/planning.md#team). Mỗi người làm xuyên suốt phần mình, gồm UI/UX, tự quản lý nhiệm vụ Trello; nhóm họp hằng tuần theo [quy trình](docs/project/workflow.md#weekly-meeting).

[Mobile](docs/experience/mobile.md), [thông báo](docs/features/notifications/README.md) và [gửi file](docs/features/files/README.md) đã được bổ sung vào kế hoạch dự án; chi tiết và đợt bàn giao còn đang xác định theo [phạm vi](docs/project/overview.md#extensions).

## Thành phần chính

| Thành phần | Vai trò |
|---|---|
| [clients/WebClient](clients/WebClient) | Giao diện web, dùng React và Vite. |
| [services](services) | API và xử lý nghiệp vụ dùng .NET. Kiểm duyệt AI dùng Python. |
| [services/Sample](services/Sample) | Service mẫu S1-03 theo cấu trúc bốn project v1; bật bằng `SAMPLE=1` để demo qua Nginx. |
| [database/postgres](database/postgres) | Script SQL khởi tạo, cập nhật cấu trúc và tạo dữ liệu mẫu cho PostgreSQL. |
| [compose.yaml](compose.yaml) | Các thành phần chạy thường trực; [compose.dev.yaml](compose.dev.yaml) bổ sung build/debug local. |
| [tests/compose](tests/compose) | Stack kiểm thử backend, gateway, DM và giám sát với dữ liệu thử riêng. |
| [ops](ops/README.md#service-configuration) | Tra cứu cấu hình API, gateway, PostgreSQL, Redis, telemetry và cách áp dụng thay đổi. |
| [Makefile](Makefile) | Dựng, chạy, kiểm tra và dừng môi trường phát triển. |
| [CI](.github/workflows/ci.yml) | Build và chạy test backend, frontend trên mỗi pull request; [hướng dẫn](docs/guides/continuous-integration.md). |
| [docs](docs/README.md) | Tài liệu sản phẩm, thiết kế hệ thống và hướng dẫn làm việc. |

Đồ án duy trì hai môi trường. **Development** dùng để lập trình và demo với dữ liệu lưu trên máy. **Testing** dùng cho kiểm thử và CI với dữ liệu riêng. Identity, Community và Messaging là ba API chính. Messaging dùng database `scdc_messaging`, nguồn `scdc_chat/messaging` giữ dữ liệu cũ phục vụ chuyển đổi. Xem [kiến trúc hiện tại](docs/system/architecture.md#current).

## Khởi chạy

Dùng Git, Python 3, OpenSSL, curl và Docker với Compose hoặc Podman với Compose provider. Chạy từ gốc repo. Không cần cài .NET SDK khi chạy qua container.

| Thao tác | Linux, macOS, WSL với Make | Windows PowerShell |
|---|---|---|
| Chọn Docker cho terminal hiện tại | `export ENGINE=docker` | `$env:ENGINE = "docker"` |
| Kiểm tra máy | `make doctor` | `python ops/compose.py doctor` |
| Lần đầu | `make setup` | `python ops/compose.py setup` |
| Chạy lại | `make up` | `python ops/compose.py up` |
| Kiểm tra dịch vụ | `make check` | `python ops/compose.py check` |
| Dừng và giữ dữ liệu | `make down` | `python ops/compose.py down` |

Podman là mặc định. Cả hai cách gọi `setup` đều tự khởi tạo file và khóa còn thiếu, build, chuẩn bị database, khởi động rồi kiểm tra dịch vụ. `doctor` chỉ kiểm tra công cụ và cấu hình. Xem [lệnh hằng ngày và cách build riêng một dịch vụ](docs/guides/development.md#short-commands).

Mở gateway tại [localhost:3000](http://localhost:3000). Khi sửa giao diện, chạy thêm `npm --prefix clients/WebClient run dev` sau khi cài các gói. Vite dùng cổng 5173 và chuyển API, SignalR qua gateway. Dùng Make hoặc Python để nạp cấu hình Development và chạy các bước kiểm tra trước khi bật ứng dụng.

Lần đầu, `init` tạo `.env` ở gốc theo [`.env.example`](.env.example). Chỉ cần sửa `.env` khi muốn lưu tùy chọn demo cho các lần chạy sau. Make và Python đều đọc file này. Giá trị trên dòng lệnh hoặc trong terminal được ưu tiên. `test` dùng cấu hình riêng.

Mặc định chạy chín dịch vụ, tắt [Moderation](services/Moderation/README.md), Media, SMTP và token thử. Bật `SCDC_MODERATION=1` khi cần kiểm duyệt và gửi ảnh. Lần đầu có thể cần tải mô hình. Khi demo đăng ký không dùng email thật, chạy `make up ENGINE=docker SCDC_DEV_TOKENS=true` trước khi tạo tài khoản. Xem [các tùy chọn demo](ops/README.md#service-configuration).

### Windows với Docker Desktop

Chọn Linux containers trong Docker Desktop. Cài Python 3 và kiểm tra bằng `Get-Command docker, python, openssl, curl.exe` trong PowerShell. Nếu thiếu lệnh, mở lại terminal sau khi cài đặt hoặc thêm thư mục chứa file thực thi vào `PATH`. Với Docker Desktop cài riêng cho tài khoản, kiểm tra `$env:LOCALAPPDATA\Programs\DockerDesktop\resources\bin`. Với OpenSSL của Git for Windows, kiểm tra `usr\bin` hoặc `mingw64\bin` tại nơi cài Git.

```powershell
$env:ENGINE = "docker"
python ops/compose.py doctor
python ops/compose.py setup
```

Mở [http://localhost:3000](http://localhost:3000). Bản dựng mặc định dùng các cổng host 3000, 3443, 5027, 5028, 5080, 5432 và 5433. Máy khác cần tự tạo `.env`, khóa và volume riêng bằng các lệnh trên.

Khi nâng cấp, thử trước trên bản sao dữ liệu cùng khóa gốc. Giữ nguyên project Docker, `.env` và volume qua các bước `python ops/compose.py build`, `python ops/compose.py migrate`, `python ops/compose.py up` và `python ops/compose.py check`. Bước `migrate` dừng các dịch vụ ghi, mã hóa tin nhắn cũ cùng lịch sử chỉnh sửa và chờ lệnh `up` để mở lại.

Các file `compose*.env` của từng dịch vụ chứa cấu hình mặc định. Các giá trị thay đổi theo cách chạy nằm trong [cấu hình Compose](ops/README.md#service-configuration). Xem [hướng dẫn phát triển](docs/guides/development.md#setup) để bật email, Media và các tùy chọn khác.

### Testing

Chọn `make <lệnh>` hoặc `python ops/compose.py <lệnh>`. Các lệnh này chạy độc lập với Development.

- `test-backend` chạy test .NET với PostgreSQL và Redis riêng. Cần engine và Compose.
- `test-frontend` chạy test Node của WebClient. Cần Node.js 24 và `npm --prefix clients/WebClient ci`.
- `test` kiểm tra ba API, cookie đăng nhập, refresh và SignalR qua gateway và Vite. Cần cả Compose và các gói WebClient.

Xem [kiểm thử trên máy](docs/guides/development.md#testing) và [CI](docs/guides/continuous-integration.md).

### Chạy AI và gọi nhóm cùng lúc

Sau khi [cấu hình LiveKit Cloud](services/Media/README.md), chạy `make setup ENGINE=docker SCDC_MODERATION=1 MEDIA_CLOUD=1` rồi mở http://localhost:3000. Giữ cả hai cờ cho các lệnh tiếp theo. Nếu đang dùng project riêng ở cổng 3001, xem [hướng dẫn cho project scdc-ai](services/Moderation/README.md#chạy-ai-cùng-gọi-nhóm).
