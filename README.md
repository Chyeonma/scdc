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
| [services](services) | Backend xử lý nghiệp vụ, cung cấp API và cập nhật thời gian thực. Dùng .NET. |
| [services/Sample](services/Sample) | Service mẫu S1-03 theo cấu trúc bốn project v1; bật bằng `SAMPLE=1` để demo qua Nginx. |
| [database/postgres](database/postgres) | Script SQL khởi tạo, cập nhật cấu trúc và tạo dữ liệu mẫu cho PostgreSQL. |
| [compose.yaml](compose.yaml) | Các thành phần chạy thường trực; [compose.dev.yaml](compose.dev.yaml) bổ sung build/debug local. |
| [tests/compose](tests/compose) | Các stack kiểm thử DM, gateway và giám sát, dùng dữ liệu thử riêng. |
| [ops/compose](ops/compose) | Cấu hình bổ sung để bật email, chạy Community preview hoặc rollback Community. |
| [Makefile](Makefile) | Dựng, chạy, kiểm tra và dừng môi trường phát triển. |
| [CI](.github/workflows/ci.yml) | Build và chạy test backend, frontend trên mỗi pull request; [hướng dẫn](docs/guides/continuous-integration.md). |
| [docs](docs/README.md) | Tài liệu sản phẩm, thiết kế hệ thống và hướng dẫn làm việc. |

Môi trường phát triển mặc định chạy Identity, Community, Messaging và [Moderation](services/Moderation/README.md). Media dùng LiveKit Cloud và được bật riêng. Messaging dùng database `scdc_messaging`; nguồn `scdc_chat/messaging` lưu dữ liệu cũ phục vụ cutover. Xem [kiến trúc hiện tại](docs/system/architecture.md#current).

## Khởi chạy

Cần Git, Make, Python 3, Docker hoặc Podman với Compose, OpenSSL và curl. Chạy từ gốc repo trong Bash, zsh hoặc WSL:

```bash
make setup
```

Mặc định dùng Podman; Docker dùng `make setup ENGINE=docker`. Lệnh tự tạo `.env` khi chưa có, build, khởi chạy và kiểm tra stack; Luồng setup tạo khóa, chuẩn bị DB và kiểm tra cutover trước khi bật ứng dụng. Các lần sau dùng `make up`; `make down` giữ dữ liệu. Chi tiết tại [hướng dẫn dựng môi trường tối thiểu](docs/guides/development.md#setup).

Tại http://localhost:3000, AI tự kiểm tra văn bản, ảnh và chữ trong ảnh. Lần đầu, nếu thiếu mô hình trong `.local/ai/models`, Compose cần Internet để tải dữ liệu, chuẩn bị OCR và huấn luyện bộ phân loại văn bản. Bước này có thể mất nhiều phút. Những lần sau hệ thống dùng lại mô hình có sẵn.

### Windows với Docker Desktop

Chọn Linux containers trong Docker Desktop. Cài Python 3 và thêm OpenSSL vào `PATH`. Nếu dùng OpenSSL của Git for Windows, thêm thư mục `mingw64\bin` trong nơi cài Git.

```powershell
$env:ENGINE = "docker"
python ops/compose.py init
python ops/compose.py setup
python ops/compose.py check
```

Mở [http://localhost:3000](http://localhost:3000). Bản dựng mặc định dùng các cổng host 3000, 3443, 5027, 5028, 5080, 5432 và 5433. Máy khác cần tự tạo `.env`, khóa và volume riêng bằng các lệnh trên.

Sau khi pull trên máy đã có dữ liệu, chạy `python ops/compose.py build`, `python ops/compose.py migrate` rồi `python ops/compose.py up` với cùng project Docker, `.env` và volume. Bước `migrate` mã hóa các tin nhắn cũ trong database đang phục vụ.

Giá trị cấu hình container nằm trong file `compose*.env` của từng service; xem [cấu hình theo owner](ops/README.md#service-configuration). Các lệnh Compose chạy từ gốc repo. `make setup` ghép `compose.yaml` với `compose.dev.yaml`, gọi công cụ chuẩn bị riêng; `make up` chỉ mở ứng dụng sau preflight. Xem [cách tổ chức Compose](ops/README.md). Script kiểm thử tự chọn file trong `tests/compose/`. Cách bật email và chạy các cấu hình bổ sung trong `ops/compose/` nằm trong [hướng dẫn phát triển](docs/guides/development.md#setup) và README của từng service.

### Chạy AI và gọi nhóm cùng lúc

Sau khi [cấu hình LiveKit Cloud](services/Media/README.md), chạy `make setup ENGINE=docker MEDIA_CLOUD=1` rồi mở http://localhost:3000. Giữ `MEDIA_CLOUD=1` cho các lệnh tiếp theo. Nếu đang dùng project riêng ở cổng 3001, xem [hướng dẫn cho project scdc-ai](services/Moderation/README.md#chạy-ai-cùng-gọi-nhóm).
