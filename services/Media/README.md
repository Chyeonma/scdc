# Media control với LiveKit Cloud

Media là service .NET riêng, gồm Api/Application/Domain/Infrastructure, có database riêng và Media Hub riêng. Triển khai này xây trên `main@da4e576` với Identity/Community/Messaging đã tách, không tham chiếu implementation của các service khác. Nó thay bản local SFU ở nhánh `feat/media-direct-calls`.

- JWT Identity được xác minh bằng public key và Redis session view, giống các consumer trên main. Redis không sẵn sàng hoặc session đã thu hồi thì không cấp quyền gọi.
- Hồ sơ người dùng được lấy qua hợp đồng `IdentityDirectory` bằng gRPC/mTLS; Media không đọc database Identity hoặc gọi API Identity qua host Messaging cũ. Chứng chỉ `media-service` chỉ được thêm vào allowlist, không cấp quyền xin permit cho owner khác.
- SignalR `/hubs/media` điều khiển gọi đến/trạng thái. Frontend dùng SDK `livekit-client@2.25.0` nối trực tiếp tới `wss://<project>.livekit.cloud`; không có SFU/proxy signaling local hoặc cổng RTC cần mở trên máy phát triển.
- Media backend ký token giới hạn room/identity/tab, TTL tối đa 60 giây và không vượt hạn Identity JWT. API secret ở file secret của backend, không đưa vào frontend hoặc browser storage.
- Worker kiểm Redis và quan sát người tham gia bằng Cloud RoomService. Khi kết thúc, gọi `RemoveParticipant` cho các thành viên còn kết nối để thu hồi token Cloud, rồi `DeleteRoom`. Chỉ giải phóng trạng thái bận sau khi Cloud xác nhận dọn phòng; lỗi provider được thử lại. Client nhận trạng thái kết thúc để tắt thiết bị trước khi dọn phòng hoàn tất.

## Lấy cấu hình và chạy

[appsettings.json](SCDC.Media.Api/appsettings.json) đặt địa chỉ Messaging mặc định `http://chat-service:8080/` và thời gian chờ HTTP cho Messaging (5 giây), LiveKit (3 giây). Có thể ghi đè bằng `Messaging__Endpoint`, `Messaging__TimeoutSeconds` và `LiveKit__TimeoutSeconds` trong [compose.env](compose.env). Thời gian chờ phải là số nguyên dương. JWT và Redis dùng [cấu hình chung](../Shared).

1. Tạo project dành cho phát triển tại <https://cloud.livekit.io>.
2. Sao chép `livekit-cloud.env.example` cạnh README này thành `.env.livekit-cloud` ở gốc repo nếu chưa có file đó. Điền project URL `wss://...livekit.cloud`, API key và secret từ dashboard. Không commit file đã điền.
3. Tại gốc repo:

```sh
make setup ENGINE=docker MEDIA_CLOUD=1
```

Muốn lưu lựa chọn này, đặt `SCDC_MEDIA_CLOUD=1` trong `.env` ở gốc theo [mẫu](../../.env.example). Các lần sau dùng `make up ENGINE=docker` hoặc `python ops/compose.py up` với `ENGINE=docker`. Nếu sửa mã nguồn hoặc thay đổi trạng thái Media, chạy lại `setup` để build WebClient với giá trị `VITE_MEDIA_ENABLED` tương ứng. Khi không lưu lựa chọn, truyền `MEDIA_CLOUD=1` cho từng lệnh Make cần Media. Giữ thông tin xác thực trong `.env.livekit-cloud`.

`make init` giữ nguyên CA, các chứng chỉ và mật khẩu database hiện có; thêm chứng chỉ Media bằng cùng CA. Cloud URL/key/secret được đọc từ file env bị Git bỏ qua rồi đưa vào file Compose secrets. Thư mục mặc định `~/.local/share/scdc/media-cloud-secrets`, có thể đổi bằng `SCDC_MEDIA_SECRET_DIR`. Đổi file đầu vào bằng `SCDC_LIVEKIT_ENV_FILE`.

Profile local thêm một container PostgreSQL Media độc lập với role admin/runtime riêng và volume riêng. Đây là bố trí của bản direct-call hiện tại; cấu hình đích gộp database Media lên cùng instance Community/Messaging và công cụ chuyển dữ liệu còn là công việc riêng. Không sửa database/volume của ba service hiện có. SQL bootstrap chỉ dùng cho volume Media mới, không phải công cụ nâng cấp một database đã có schema khác.

Ứng dụng tại <http://localhost:3000>, debug Media tại <http://localhost:5029>. Truy cập camera/micro cần localhost hoặc HTTPS. Để gọi riêng, mở DM rồi nhấn **Gọi thoại / video**. Micro và camera ban đầu tắt.

### Gọi nhóm

1. Mở **Chat nhóm** rồi chọn nhóm có 3–10 thành viên. Nhấn **Gọi nhóm**. Người đang trực tuyến và rảnh sẽ nhận lời mời trong 30 giây.
2. Khi có người đầu tiên nhận, phòng thoại và video mở. Các thành viên còn lại vẫn có thể nhận hoặc từ chối riêng. Thành viên vào muộn có thể nhấn **Gọi nhóm** để tham gia phòng đang hoạt động.
3. Nhấn **Rời cuộc gọi** để ngắt kết nối của riêng bạn. Nếu người khởi tạo rời đi, những người còn lại vẫn gọi được. Phòng đóng khi không còn ai hoặc khi chỉ còn một người và đã hết lời mời.

Media lấy danh sách thành viên từ Messaging bằng phiên của người gọi. Dịch vụ xác nhận tư cách thành viên khi mở phòng, nhận lời mời và cấp kết nối. Lệnh setup hoặc up áp dụng `database/media/002-group-calls.sql` cho cả cơ sở dữ liệu mới và cũ. Sau khi cập nhật mã nguồn, chạy lại setup để build cả Web, Media và Messaging.

Trong cuộc gọi, **Bật/Tắt micro** điều khiển tiếng bạn gửi, **Bật/Tắt camera** điều khiển hình ảnh bạn gửi, **Bật/Tắt loa** điều khiển tiếng bạn nghe từ người bên kia. Loa mặc định bật ở cuộc gọi mới; tắt loa giữ micro/video và kết nối hoạt động. Trạng thái loa được áp dụng cho cả audio track đến sau hoặc được gắn lại. Nếu trình duyệt chặn phát tiếng, nhấn **Cho phép âm thanh**, hoặc bật lại loa để thử phát tiếng sau thao tác người dùng.

`GET /api/v1/media/health` là liveness. `/api/v1/media/health/ready` kiểm bảng Media, Redis, gRPC Identity và Cloud API; 503 khi chưa xác nhận được một dependency. Kiểm tra này không tạo phòng hay participant trên Cloud. Không cần webhook hoặc tunnel để chạy local vì backend chủ động quan sát RoomService.

## API đã triển khai

Mọi endpoint nghiệp vụ cần JWT Identity và một tab đã đăng ký `RegisterMediaClient(clientInstanceId)` trên Hub. UUIDv4 của tab chỉ ở RAM. Operation ID chống lặp cũng là UUIDv4; call ID là UUIDv7; version là chuỗi số nguyên.

| Đường dẫn, prefix `/api/v1/media` | Dữ liệu |
|---|---|
| `GET /state?clientInstanceId=...` | `{call:null}` hoặc snapshot hiện tại/gần nhất |
| `GET /calls/{id}?clientInstanceId=...` | Snapshot, người ngoài nhận 404 |
| `POST /calls` | `{peerUserId,clientInstanceId,clientOperationId}` |
| `POST /group-calls` | `{groupId,clientInstanceId,clientOperationId}` mở hoặc tham gia cuộc gọi nhóm |
| `POST /calls/{id}/accept`, `/reject`, `/cancel`, `/end` | `{expectedVersion,clientInstanceId,clientOperationId}` |
| `POST /calls/{id}/connection` | `{clientInstanceId}` → `{callId,serverUrl,token}` của Cloud |

SignalR gửi `IncomingCall`/`CallChanged` mang `{callId,status,version}`; client đọc lại snapshot đã kiểm quyền. Refresh state/đăng ký tab mỗi 5 giây bù sự kiện bị lỡ. Khi mất response mutation, client chỉ gửi lại cùng payload/operation qua nút thử lại. Hai tab nhận đồng thời dùng expectedVersion: chỉ một tab sở hữu cuộc gọi, các tab còn lại chỉ xem trạng thái.

Đổ chuông 30 giây, reconnect tối đa 30 giây. Reload tạo instance mới và không chiếm quyền của tab cũ. Restart service kết thúc call cũ vì registry chỉ ở RAM, rồi worker dọn Cloud. Giữ trạng thái bận cho call đang hoạt động và call chưa được xác nhận dọn phòng. Giới hạn hiện tại 20 người trong các call active/chờ dọn, tối đa 2 người mỗi cuộc gọi riêng và 10 người mỗi cuộc gọi nhóm.

Đây là tập con direct calls, chưa thực thi toàn bộ participation/source API của [hợp đồng Media v1](../../docs/contracts/media.openapi.json). Chưa có phòng thoại Community, UI chia sẻ màn hình, nhiều replica Media, durable notification outbox hoặc fence/permit cho toàn bộ lifecycle v1. Cloud API mất kết nối thì backend giữ claim và thử dọn lại; không công bố bảo đảm ngắt media trong 5 giây dưới mọi lỗi phân hoạch. Không có recording/egress được bật bởi mã này.

## Kiểm tra

```sh
dotnet test tests/SCDC.Media.Tests
npm --prefix clients/WebClient test
python3 -m unittest discover -s scripts/tests
python3 scripts/test_media_cloud.py --engine docker --keep
```

Runner Cloud tạo project Compose/database/CA/credentials thử riêng, dùng đúng các host trên main cùng Media. Nó đọc cấu hình Cloud thật trong `.env.livekit-cloud`; thiếu cấu hình thì dừng trước khi tạo container, không tự chuyển sang SFU local. Test browser dùng thiết bị giả Chromium nhưng LiveKit Cloud và RTP thật; kiểm received bytes audio/video ở hai phía, quyền tab, hủy/từ chối, deadline và thu hồi phiên/token Cloud. Đặt `SCDC_BROWSER_EXECUTABLE` nếu dùng Chromium sẵn có. Cài dependencies và Chromium Playwright trước khi chạy.

Máy có ổ đĩa chậm có thể thêm `--memory-databases`: chỉ PostgreSQL/Redis của project thử dùng tmpfs. Dữ liệu thử mất khi container dừng hoặc được tạo lại; chế độ này kiểm luồng gọi, không kiểm độ bền dữ liệu trên đĩa. Cấu hình chạy thông thường vẫn dùng volume đĩa.

Runner chỉ xóa volume của project thử do chính nó tạo khi không có `--keep`; không dùng database/secret dev. Cloud có quota/tính phí theo sử dụng; nên dùng project dev riêng. Bằng chứng và trạng thái kiểm chứng: [Media Cloud](../../docs/records/verification/media/livekit-cloud-2026-11-29.md).

Khi chưa có credentials, `python3 scripts/test_media_cloud.py --control-only` chỉ chạy ca hủy/từ chối/chống lặp và đổ chuông hết giờ qua database, Redis, gRPC và SignalR thật. Chế độ này dùng endpoint không tồn tại, không nhận cuộc gọi, không truyền RTP và không được coi là đã kiểm chứng Cloud. Kết quả ghi `scope=control-only`, `media_transport_verified=false`.
