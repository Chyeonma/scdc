# Identity account operator — ACC-W06

CLI một lần chạy cho người vận hành đã được cấp quyền. CLI chỉ tham chiếu hợp
đồng gRPC; không có connection string database, JWT signing key hoặc quyền Redis.
Application của Identity kiểm tra quyết định/trạng thái/version và điều phối
coordinator hiện hành. Không có service thường trực mới hoặc trang quản trị.

## Cấp quyền trước khi dùng

Mặc định không ai có quyền. Người quản lý CA và cấu hình triển khai phải:

1. Cấp chứng thư client **riêng cho từng người thực hiện**, DNS SAN có tên bắt
   đầu `identity-operator-`, EKU client authentication, được ký bởi RPC CA mà
   Identity tin cậy. Không dùng lại chứng thư `identity-service`, `chat-service`
   hoặc `community-service`. CLI giữ private key ngoài repo, mode `0600`; server
   không nhận private key này. Danh tính người thực hiện lấy từ cấu hình server,
   không nhận tên người thực hiện do CLI tự khai.
2. Tính fingerprint SHA-256 của chứng thư (64 ký tự hex, viết hoa, bỏ dấu `:`):

   ```bash
   openssl x509 -in /private/operator.crt -noout -fingerprint -sha256
   ```

3. Sao chép [mẫu cấu hình](../compose.operator.env.example) ra ngoài repo, thay
   tên chứng thư, fingerprint trong **tên các biến**, operator ID và các user ID
   được giao. Chỉ cấp action cần dùng (`inspect`, `lock`, `unlock`); không hỗ trợ
   wildcard hoặc quyền mặc nhiên trên mọi tài khoản. `Environment` là tên phạm
   vi triển khai phải trùng chính xác với request. Sau khi duyệt mới đặt Enabled
   thành `true`. Không cấp quyền này cho tài khoản sản phẩm bằng role/Bearer.
4. Cấp cấu hình đó riêng cho host Identity. Với Compose, dùng overlay có sẵn:

   ```bash
   export SCDC_IDENTITY_OPERATOR_ENV_FILE=/private/identity-operator.env
   make up COMPOSE_ARGS="-f ops/compose/compose.identity-operator.yaml"
   ```

   Overlay chỉ bổ sung env file cho Identity hiện có; không mở cổng RPC ra Internet.
   CLI phải truy cập được cổng nội bộ 8443 qua mạng vận hành được phép. Trong Compose,
   dùng một runner cùng mạng nội bộ và DNS `identity-service`; nếu dùng đường hầm,
   hostname/IP vẫn phải khớp SAN server, không tắt kiểm tra TLS.

Khi thu hồi quyền, bỏ fingerprint/grant và peer tương ứng rồi khởi động lại
Identity để đóng cả kết nối cũ. Không xóa biên nhận của các thao tác đã nhận;
worker vẫn phải hoàn tất việc fencing đang chờ. Chứng thư operator không được
gọi IdentityDirectory/IdentityAccess; service peer không được gọi IdentityOperator.
Mọi endpoint operator đều yêu cầu HTTPS, HTTP/2 và client certificate.

Chưa chỉ định người vận hành hoặc tự cấp chứng thư thật trong ACC-W06. Việc chọn
người trực/người duyệt và thẩm quyền phát hành còn ở [OQ-011](../../../docs/project/open-questions.md#oq-011).

## Chạy CLI

Build từ gốc repo, sau khi migration owner đã được áp:

```bash
dotnet build services/Identity/SCDC.Identity.Operator -c Release
```

Tạo `connection.json` ngoài repo (đường dẫn tuyệt đối, quyền chỉ chủ file đọc):

```json
{
  "endpoint": "https://identity-service:8443",
  "caPath": "/private/rpc-ca.crt",
  "certificatePath": "/private/operator.crt",
  "privateKeyPath": "/private/operator.key"
}
```

Tạo `request.json`, ban đầu chỉ cần môi trường và user ID đã được giao:

```json
{
  "environment": "local-demo",
  "userId": "11111111-1111-4111-8111-111111111111"
}
```

```bash
chmod 600 /private/connection.json /private/request.json /private/operator.key
dotnet services/Identity/SCDC.Identity.Operator/bin/Release/net10.0/SCDC.Identity.Operator.dll \
  inspect /private/connection.json /private/request.json
```

Sau khi đối chiếu quyết định với trạng thái/version trả về, bổ sung request.
Ví dụ dưới đây chỉ minh họa; phải lấy version thật, UUID mới và mã quyết định
đã được duyệt, không dùng lại UUID mẫu cho thao tác khác:

```json
{
  "environment": "local-demo",
  "userId": "11111111-1111-4111-8111-111111111111",
  "operationId": "22222222-2222-4222-8222-222222222222",
  "action": "lock",
  "expectedStatus": "Active",
  "expectedVersion": 1,
  "decision": "ACCOUNT-CASE-123",
  "reason": "Account lock approved in referenced case"
}
```

```bash
dotnet services/Identity/SCDC.Identity.Operator/bin/Release/net10.0/SCDC.Identity.Operator.dll \
  execute /private/connection.json /private/request.json
dotnet services/Identity/SCDC.Identity.Operator/bin/Release/net10.0/SCDC.Identity.Operator.dll \
  status /private/connection.json /private/request.json
```

Request/config/private key phải có mode `0600` trên Unix; lỗi không in nội dung
file hoặc exception gốc. Lý do 1–200, quyết định 1–100 đơn vị UTF-16, không có
ký tự điều khiển/khoảng trắng hai đầu. Chỉ ghi mã tham chiếu và lý do cần thiết;
không ghi token, mật khẩu, email hay nội dung tin nhắn. CLI không tự retry mutation.

`inspect` và `status` chỉ đọc. `execute` trả operation ID, phase và version của
operation; version này **khác** version tài khoản dùng trong expectedVersion.
Exit `0` khi yêu cầu hoàn tất, `3` khi còn `fencing`, `1` khi lỗi/chưa xác nhận,
`2` khi sai cách gọi. Timeout/mất phản hồi phải dùng `status` với cùng ID trước;
không suy từ lỗi mạng thành thất bại đã rollback và không tạo thao tác thay thế.
`Operator.NotFound` chỉ nói chưa tìm thấy biên nhận tại thời điểm đọc; request
cũ có thể còn đang chạy. Khi cần gửi lại, giữ nguyên toàn bộ nội dung/UUID.
Gửi lại cùng nội dung trả biên nhận cũ; cùng UUID khác nội dung/người thực hiện
bị từ chối. Đổi version/decision/reason cũng là khác nội dung.

## Trạng thái và tính bền

| Lệnh | Trạng thái trước | Trạng thái sau |
|---|---|---|
| lock | Active hoặc PendingVerification | Suspended |
| unlock | Suspended, email đã xác minh | Active |
| unlock | Suspended, email chưa xác minh | PendingVerification |

Disabled/Deleted không được mở bằng CLI này. Để mở khóa, inspect lại tài khoản,
ghi request mới với action `unlock`, expectedStatus `Suspended` và version mới.
Không sửa trực tiếp SQL hoặc dùng reset mật khẩu để mở khóa.

Biên nhận operator, fingerprint và lệnh coordinator được nhận trong cùng
transaction; pending account scope chặn admission và các thay đổi bảo mật mới.
Community/Messaging phải ghi fence bền trước khi Identity commit trạng thái,
stamp mới, thu hồi mọi phiên/link email và audit cùng transaction cuối. Sau lỗi
hoặc restart, worker tiếp tục từ journal và ACK, không tạo một lệnh khác.
`committed` xác nhận nghiệp vụ; kết nối chat cũ bị chặn bởi fence/session reader.

Khóa/mở khóa đều không khôi phục phiên, refresh token hoặc link email cũ; người
dùng phải đăng nhập và xác minh nếu còn thiếu. Không xóa hồ sơ, lịch sử,
membership hoặc tự chuyển chủ server. Khóa 15 phút do sai mật khẩu là cơ chế
riêng, không được công cụ này tự xóa. Biên nhận tối thiểu giữ fingerprint và ID;
người thực hiện, quyết định và lý do nằm trong audit/journal do Identity sở hữu.
Việc dọn nội dung/audit có thời hạn tiếp tục ở ACC-W07.

[Runbook RB-ACCOUNT](../../../docs/guides/operations.md#account-support),
[trạng thái tài khoản](../../../docs/features/accounts/account-state.md),
[hồ sơ kiểm chứng](../../../docs/records/verification/authentication/acc-w06-2026-11-29.md).
Tin phòng/Media đầy đủ tiếp tục ở ACC-W09; không suy từ kiểm chứng DM thành đạt Media.
