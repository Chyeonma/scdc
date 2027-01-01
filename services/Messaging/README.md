# Messaging

Messaging có bốn tầng riêng: [Api](SCDC.Messaging.Api), [Application](SCDC.Messaging.Application),
[Domain](SCDC.Messaging.Domain) và [Infrastructure](SCDC.Messaging.Infrastructure).
Project `.Grpc` chỉ sinh mã hợp đồng mạng. Không tham chiếu implementation Identity/Community
hoặc liên kết source từ host khác; Dockerfile build từ nguồn của owner và các hợp đồng công khai.

Api nhận HTTP, JWT, SignalR và RPC; giữ registry kết nối, reconciler và outbox dispatcher.
Application điều phối DM, tạo/liệt kê nhóm, gửi/gửi lại, reply, likes, sửa/xóa, inbox,
lịch sử và kiểm quyền trước giao payload. Infrastructure cài port SQL/transaction,
claim/ack outbox, fingerprint, cursor, Redis và client gRPC/mTLS. Domain/Application
không phụ thuộc ASP.NET, EF, Npgsql, Redis hoặc Protobuf.

`chat-service` vẫn là tên DNS của container và danh tính mTLS. Entry point là
`SCDC.Messaging.Api.dll`; telemetry dùng `scdc-messaging`. Đường DM, nhóm và `/hubs/chat`
được giữ qua Nginx. JWT public keys, Redis generation, HMAC key và purpose/application
của cursor được giữ khi chuyển host/database.

Runtime mặc định dùng database `scdc_messaging` trên instance `postgres`, login
`scdc_messaging_service` và secret file riêng. [Runbook database](../../database/postgres/messaging/README.md)
phân biệt volume mới với dữ liệu có sẵn. `make up` chỉ bật writer sau gate cutover;
volume dev cũ cần transfer offline, không tự copy bằng startup.

Cấu hình riêng ở [compose.env](compose.env), JWT và phiên ở [Shared](../Shared), telemetry ở [observability](../../ops/observability).
[xem cách nạp cấu hình](../../ops/README.md#service-configuration).
Khởi chạy bằng `make setup` trên volume mới hoặc quy trình transfer với volume cũ.
API không tự đọc file env của Compose khi chạy trực tiếp bằng `dotnet run`.

Mỗi transaction giữ cùng connection cho dữ liệu, receipt và outbox; admit permit,
khóa membership/space, kiểm permit trước commit và rollback khi chưa commit.
Gửi tin chỉ tự thử lại tối đa hai lần khi PostgreSQL xác nhận lock timeout đã hủy
transaction, mỗi lần xin permit mới và đọc lại trạng thái. Lỗi kết nối/commit không
rõ kết quả vẫn trả về client để đối chiếu bằng cùng `clientMessageId`.

[Tính năng](../../docs/features/messaging/README.md), [chat nhóm](../../docs/features/messaging/group-messaging.md),
[tổ chức backend](../../docs/system/backend.md#application-use-cases) và
[hồ sơ S3-07/S3-08](../../docs/records/verification/architecture/s3-07-s3-08-2026-11-29.md)
ghi phạm vi, kiểm thử và cutover dev đã hoàn tất ngày 2026-11-29; PR #64 đã merge vào main.
