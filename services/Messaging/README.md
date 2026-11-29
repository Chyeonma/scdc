# Messaging

Messaging có project Domain, Application và Infrastructure riêng. Domain/Application không phụ thuộc EF, Npgsql, ASP.NET hoặc transport.
Host hiện tại vẫn là [SCDC.Api](../SCDC.Api); các bước host/database S3-07/S3-08 tiếp tục theo checklist tách service.
Assembly Infrastructure tạm giữ tên `SCDC.Modules.Messaging` để giữ tương thích; namespace hiện có không đổi.

Cấu hình container ở [compose.env](compose.env) và các file `compose.<chế-độ>.env` cạnh đó; xem [cấu hình](../../ops/README.md#service-configuration).
Tính năng và bằng chứng xem [Messaging](../../docs/features/messaging/README.md).
