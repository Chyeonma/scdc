# Media direct calls — chuyển LiveKit Cloud

Cập nhật: 2026-11-30 (Asia/Ho_Chi_Minh). Nền: `main@da4e576c0a390886243774ea787cfdaa07c1485e`. Nhánh: `feat/media-livekit-cloud`.

Theo yêu cầu người dùng: chuyển SFU sang LiveKit Cloud, tích hợp main đã tách ba service và thay nhánh direct-call cũ. Mã giữ điều khiển cuộc gọi ở Media; Identity qua Redis + gRPC/mTLS. SDK browser ghim `2.25.0`; phiên bản server do Cloud quản lý. Không dùng kết quả tự host trước đây làm bằng chứng đã test Cloud.

## Kết quả đã có

- Media API publish độc lập thành công, chỉ dùng source Media, public contracts và Shared.Core.
- Media domain/provider unit: 33/33; gồm token/session/tab, TTL, quyền publish, Cloud endpoint, quan sát participant và thứ tự thu hồi hai identity trước xóa room. Các provider unit dùng HTTP handler giả, không phải cuộc gọi Cloud thật.
- Frontend unit của main mới: 116/116. Frontend build bật Media thành công; giữ chat nhóm, profile và bố cục mới.
- Toàn bộ script tests: 103/103; bao gồm graph owner, Compose lifecycle, chứng chỉ RPC và file secrets Cloud. Chứng chỉ Media được thêm cùng CA, không đổi ba identity cũ.
- Kiểm tra tài liệu: 144 file Markdown, 3197 liên kết local, không lỗi.
- Cloud credentials: authenticated RoomService ListRooms HTTP 200; probe chỉ đọc, không tạo room.

## Cloud E2E thực tế

Đã chạy trên stack tách biệt `scdc-media-cloud-20261129170944-134269`, bốn service thật, ba PostgreSQL, Redis, gRPC/mTLS, nginx và LiveKit Cloud của người dùng. Cả năm image được build lại sau khi ghép hai cập nhật Identity từ main; email/account migrations và cutover gates đều qua. Runner: [scripts/test_media_cloud.py](../../../../scripts/test_media_cloud.py).

Lượt E2E cuối trên cùng stack: **6/6 pass**, 0 skipped, 0 flaky, khoảng 96 giây. JSON và log ở `artifacts/media-cloud/scdc-media-cloud-20261129170944-134269/browser-results-final.json`, `browser-final.log` (bị Git bỏ qua).

| Ca | Kết quả |
|---|---|
| Hai browser gọi audio/video, thiết bị ban đầu tắt, kết thúc đóng tracks/connections | Pass; WSS trực tiếp tới Cloud, nhận RTP audio/video ở cả hai phía |
| Hủy, từ chối, replay operation, payload conflict | Pass; không tạo call trùng |
| Đổ chuông 30 giây, từ chối accept quá hạn, giải phóng người tham gia | Pass |
| Gửi/nhận DM, gửi/đọc group; group không hiện nút direct call | Pass |
| Hai tab tranh accept, người ngoài/tab thua không được lấy grant hoặc kết thúc | Pass; đúng một owner |
| Logout phiên thật, dừng cuộc gọi và dùng lại grant Cloud cũ | Pass; UI cập nhật sau 1029 ms, Cloud từ chối grant với HTTP 401/403 |

RTP ở lượt cuối: caller nhận audio 11745 bytes/video 5278 bytes; recipient nhận audio 20177 bytes/video 42415 bytes tại thời điểm đo. Camera/micro là thiết bị giả của Chromium; signaling, Cloud SFU và RTP đều thật. Khởi động lại Messaging rồi chạy lại riêng ca audio/video: pass (23 giây). Cloud ListRooms xác nhận không còn room của bộ thử sau khi kết thúc. Chưa kiểm thiết bị phần cứng hoặc hai máy ở hai mạng khác nhau.

## Lỗi tìm thấy và cách xử lý

- Lượt lạnh đầu tiên: tạo DM nhận 503 do lần ghi EF đầu của Messaging vượt transaction budget 1 giây, trước khi gọi Media. Fixture đối soát inbox trước một lần mở lại cùng cặp user, tận dụng tính duy nhất của DM; không retry mutation Media và không nới thời hạn bảo vệ quyền của main.
- Phép thử token bị thu hồi đã nhận đúng 401/403, nhưng ban đầu gộp cả peer connections do SDK riêng của phép thử từ chối tạo ra vào kiểm tra đóng call. Chuyển kiểm tra đóng các kết nối cuộc gọi lên trước phép thử độc lập này; không coi lỗi mạng chung là bằng chứng token bị thu hồi.
- Runner bổ sung account migration mới của main trước preflight; giữ các UI và Identity tests mới khi giải quyết xung đột Playwright config.
- URL Cloud được giữ nguyên WSS (không đổi sang WS như bản local). File cấu hình và secrets được Git bỏ qua; kiểm tra source không chứa API key/secret thật.

Không đánh dấu toàn bộ Media v1 hoàn tất: phòng thoại nhóm, các source API, distributed lease/fence và SLA dưới mọi lỗi mạng còn ngoài bản direct-call này. Xem [cách chạy và giới hạn](../../../../services/Media/README.md).
