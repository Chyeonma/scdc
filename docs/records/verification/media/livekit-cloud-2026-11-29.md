# Media direct calls — chuyển LiveKit Cloud

Ngày: 2026-11-29. Nền: `main@0ff3d11f623f713e743b41ad3cd0d224ff076644`. Nhánh: `feat/media-livekit-cloud`.

Theo yêu cầu người dùng: chuyển SFU sang LiveKit Cloud, tích hợp main đã tách ba service và thay nhánh direct-call cũ. Mã giữ điều khiển cuộc gọi ở Media; Identity qua Redis + gRPC/mTLS. SDK browser ghim `2.25.0`; phiên bản server do Cloud quản lý. Không dùng kết quả tự host trước đây làm bằng chứng đã test Cloud.

## Kết quả đã có

- Media API publish độc lập thành công, chỉ dùng source Media, public contracts và Shared.Core.
- Media domain/provider unit: 27/27; gồm token/session/tab, TTL, quyền publish, Cloud endpoint, quan sát participant và thứ tự thu hồi hai identity trước xóa room. Các provider unit dùng HTTP handler giả, không phải cuộc gọi Cloud thật.
- Frontend unit của main mới: 85/85. Frontend build bật Media thành công; giữ chat nhóm, profile và bố cục mới.
- Kiểm tra graph owner, chứng chỉ RPC và Compose lifecycle: 24/24. Kiểm tra cấp file secrets Cloud: 3/3. Chứng chỉ Media được thêm cùng CA, không đổi ba identity cũ.

## Đang kiểm chứng

Chưa ghi nhận Cloud E2E thành công. Máy lúc bắt đầu chỉ có credentials tự host; đã yêu cầu người dùng điền project URL/API key/API secret Cloud vào file bị Git bỏ qua. Runner kiểm chứng Cloud thật ở [scripts/test_media_cloud.py](../../../../scripts/test_media_cloud.py). Kết quả runtime, RTP, thu hồi token và các lỗi tìm được sẽ được ghi sau khi có credentials và chạy xong.

Không đánh dấu toàn bộ Media v1 hoàn tất: phòng thoại nhóm, các source API, distributed lease/fence và SLA dưới mọi lỗi mạng còn ngoài bản direct-call này. Xem [cách chạy và giới hạn](../../../../services/Media/README.md).
