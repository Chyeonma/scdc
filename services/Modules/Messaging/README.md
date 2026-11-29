# Module Messaging

Module sở hữu schema `messaging`: space, participant, message và vòng đời tin. Community cung cấp quyền phòng; Identity cung cấp tài khoản/phiên qua [SCDC.Contracts](../../SCDC.Contracts).

## Tài liệu

- [Các chủ đề Messaging](../../../docs/features/messaging/README.md): DM, tin phòng, nội dung, lưu trữ và đồng bộ; hiện trạng nằm trong từng chủ đề.
- [Kiến trúc](../../../docs/system/architecture.md#boundaries): ranh giới module và lifecycle liên module.
- [Phát triển](../../../docs/guides/development.md): setup và lệnh kiểm thử.

## Cấu hình container

Cấu hình mặc định ở [compose.env](../../Messaging/compose.env). Các file `compose.<chế-độ>.env` cạnh đó
được nạp theo chế độ Compose; giá trị riêng của ứng dụng tiếp tục ở
`appsettings.json` của host. Tham số chung cho Compose và file secret xem
[hướng dẫn cấu hình](../../../ops/README.md#service-configuration).
