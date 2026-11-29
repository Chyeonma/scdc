# BuildingBlocks — kết quả phân loại

Project `SCDC.BuildingBlocks` đã bỏ khi tách host Messaging. Thư mục này chỉ giữ
bảng chỉ đường; không còn source/project hạ tầng để service khác tham chiếu.

| Phần trước đây | Nơi sở hữu hiện tại |
|---|---|
| Connection/pool, lỗi PostgreSQL | [Messaging.Infrastructure](../Messaging/SCDC.Messaging.Infrastructure) |
| Ghi Identity/Community fence | [Authentication của Messaging](../Messaging/SCDC.Messaging.Infrastructure/Authentication); mỗi adapter cố định owner Messaging |
| Redis reader và gRPC/mTLS | [Authentication](../Messaging/SCDC.Messaging.Infrastructure/Authentication), [Transport](../Messaging/SCDC.Messaging.Infrastructure/Transport) của consumer |
| Work scope và outbox SQL nhiều owner | Bỏ bản legacy; Identity/Community/Messaging dùng transaction và outbox riêng |
| `Result`, `Error`, mô tả module, văn bản | [Shared.Core](../Shared/SCDC.Shared.Core); giữ namespace cũ để tương thích mã gọi |
| DTO/interface công khai | [Contracts](../SCDC.Contracts) và project `.Grpc` của hợp đồng |

Domain/Application không nhận framework/provider. Core không chứa SQL, schema,
fence hay chính sách quyền. Một số adapter giao thức được cài riêng tại consumer;
khi đổi giao thức phải kiểm producer/consumer thật. Xem [D42/D45](../../docs/system/backend.md#v1-shared-code)
và [kiểm graph nguồn trên CI](../../scripts/tests/test_service_boundaries.py).
