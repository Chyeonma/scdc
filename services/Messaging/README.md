# Messaging

Messaging có project Domain, Application và Infrastructure riêng. Domain/Application không phụ thuộc EF, Npgsql, ASP.NET hoặc transport.
Host hiện tại vẫn là [SCDC.Api](../SCDC.Api); các bước host/database S3-07/S3-08 tiếp tục theo checklist tách service.
Assembly Infrastructure tạm giữ tên `SCDC.Modules.Messaging` để giữ tương thích; namespace hiện có không đổi.

Cấu hình container ở [compose.env](compose.env) và các file `compose.<chế-độ>.env` cạnh đó; xem [cấu hình](../../ops/README.md#service-configuration).
Tính năng và bằng chứng xem [Messaging](../../docs/features/messaging/README.md).

## Ca sử dụng

Application điều phối mở DM, gửi/gửi lại, sửa/xóa, inbox và lịch sử qua port theo
nhóm thao tác. Nó chọn permit, kiểm fingerprint/no-op/version và quyết định
sequence/frontier/cursor. Domain giữ model; Infrastructure cài EF/Npgsql,
transaction, khóa, lookup, fingerprint key và bảo vệ cursor. Thứ tự admit → khóa
→ ghi dữ liệu/receipt/outbox → kiểm permit → commit tiếp tục trong một transaction
cục bộ; lookup hồ sơ giữ ngoài transaction ở các vị trí hiện hành.

Các kiểm chứng HTTP/database/realtime vẫn cần chạy sau khi sửa adapter. Unit test
Application kiểm riêng các nhánh nghiệp vụ, không thay thế các kiểm chứng đó.
Xem [tổ chức backend](../../docs/system/backend.md#application-use-cases).

Hub và các adapter realtime hiện vẫn đi cùng assembly Infrastructure để giữ
bootstrap của host cũ. Việc đưa transport sang Api và kiểm chứng host/database
Messaging độc lập tiếp tục ở S3-07/S3-08.
