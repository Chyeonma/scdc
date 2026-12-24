# Cấu hình và xoay khóa email Identity

ACC-W08 chỉ thay lớp bảo vệ key ring email. Không dùng certificate này thay RPC
mTLS, không đổi JWT signing key, cursor key hoặc tự cấp token/phiên mới. Các bước
bên dưới là quy trình bảo trì được người vận hành thực hiện; code không tự chạy
chúng khi push/merge hoặc khởi động hệ thống.

## Cấu hình ngoài Development

Sao chép [mẫu env](../../services/Identity/compose.email-secure.env.example) ra
ngoài repo. Điền HTTPS origin chỉ gồm scheme/host/port, không path/query/fragment;
giữ token Development tắt (host cũng cưỡng chế tắt ngoài Development).

| Cấu hình `Modules:Identity:Email` | Yêu cầu |
|---|---|
| `PublicOrigin` | HTTPS origin đúng môi trường |
| `KeyRingPath` | Đường dẫn tuyệt đối, volume bền riêng, chỉ Identity đọc/ghi |
| `KeyCertificatePath` | File PKCS#12/PFX có RSA private key; active certificate còn hạn |
| `KeyCertificatePasswordFile` | File password ngoài repo nếu PFX có password; không đặt password trực tiếp trong env/argv |
| `DecryptionCertificates:N:Path`, `PasswordFile` | File certificate/password cũ còn cần đọc key XML; tối đa 8 certificate khác active |
| `Enabled`, `SenderAddress`, `AppPasswordFile` | Chỉ bật SMTP sau khi được cấp sender/App Password; dùng đúng một nguồn password, file tuyệt đối và không rỗng |

Certificate cũ được phép đã hết hạn khi chỉ dùng giải mã; active certificate phải
còn hạn. Password PFX giữ khoảng trắng có chủ đích, chỉ bỏ CR/LF cuối file. Không
dùng credential thật cho kiểm thử tự động. Origin HTTP, inline password, file
sai/mất, certificate không có private key hoặc hết hạn đều bị từ chối lúc startup.

Key ring ngoài Development phải mã hóa. Host không nhận key XML plaintext lấy
từ Development và không tự xóa/thay thế ring không đọc được. Dùng ring tách theo
môi trường; volume/file của môi trường thật không được sao chép vào artifact.
Các file key/certificate/password nằm ngoài Git/image, giới hạn quyền chủ thể
vận hành và UID container cần đọc; key ring được đặt mode `0700` trên Unix.

Với Compose, cấp env/secret bằng file override riêng ngoài repo. Ví dụ cho hai
file active (đường dẫn minh họa, phải thay bằng nơi được cấp quyền):

```yaml
services:
  identity-service:
    env_file:
      - /private/scdc/email-secure.env
    secrets:
      - identity_email_active_certificate
      - identity_email_active_password
secrets:
  identity_email_active_certificate:
    file: /private/scdc/email-active.pfx
  identity_email_active_password:
    file: /private/scdc/email-active.password
```

Ring email đã có volume riêng ở Identity trong Compose gốc. Khi cần overlap,
khai báo thêm các secrets cũ, mount **chỉ vào Identity** và cấu hình mảng
`DecryptionCertificates` tương ứng; không chỉ điền đường dẫn mà quên mount file.
Nếu dùng overlay SMTP hiện có, thêm file override này sau nó. Không tự nạp mẫu
env hoặc override; chỉ dùng chúng khi đã chuẩn bị đúng môi trường/secret.

## Xoay có chủ đích

1. Áp code/migration đã kiểm chứng theo quy trình triển khai. Dừng toàn bộ writer
   Identity và worker email theo RB-DEPLOY; ghi mốc bảo trì. Không rotate khi còn
   một replica cũ nhận ghi hoặc tạo key. Giữ nguyên ring và certificate đang dùng.
2. Cấp PFX mới ngoài repo. Đổi active path/password file sang bản mới, đồng thời
   đưa tất cả certificate cũ còn cần vào danh sách giải mã. Không ghi đè PFX cũ
   hoặc trộn key ring khác môi trường. Kiểm tra quyền mount và origin HTTPS.
3. Với cùng ring/config mới, chạy một lần:

   ```bash
   dotnet SCDC.Identity.Api.dll --rotate-email-key
   ```

   Đây là chế độ riêng trước khi dựng API runtime: không mở listener, kết nối DB
   hoặc khởi động SMTP/worker. Nó kiểm tra ring cũ rồi tạo Data Protection key mới
   có hiệu lực ngay và được bọc bởi active certificate. Chỉ in key ID; lỗi trả
   exit code 1 với thông báo chung. Không tự revoke/xóa key cũ. Mọi path/password
   qua cấu hình/file, không đặt password trong command line.
4. Khởi động lại **mọi** Identity writer bằng cấu hình mới để tất cả đọc cùng
   default key. Kiểm tra readiness và lỗi email/key ring trước khi mở lại ghi.
   Bản ACC-W08 từ chối cấu hình thiếu certificate mà ring cần. Rollback sang
   binary cũ phải đối chiếu khả năng đọc khóa riêng, không giả định tương thích.
5. Dùng tài khoản/email thử được cấp: envelope pending cũ còn hạn vẫn dùng được,
   envelope mới đọc được với certificate mới, link đã dùng/hết hạn không gửi lại.
   Ghi ID delivery/key, mốc restart và kết quả đã lọc; không chép token, raw XML,
   private key, password hoặc email người thật vào hồ sơ.

Nếu dùng Compose và đã cấu hình override bên ngoài (giữ các `-f` thường dùng của
môi trường), có thể chạy trên service Identity đã dừng:

```bash
podman compose --project-directory "$PWD" --env-file .env \
  -f compose.yaml -f /private/scdc/email-secure.yaml \
  run --rm --no-deps identity-service --rotate-email-key
```

Không dùng lệnh này thay `make migrate` hoặc bỏ qua preflight triển khai. Chỉ
đổi `ProtectKeysWithCertificate` chưa buộc Data Protection đổi default key hiện
tại; cần bước tạo key mới và restart có kiểm soát ở trên. Khóa mã hóa có vòng đời
riêng (mặc định 90 ngày), không thay hạn token email 30 phút/cooldown 60 giây.

## Giữ và nghỉ dùng certificate cũ

Không bỏ certificate cũ chỉ vì đã qua 30 phút: key XML cũ có thể vẫn hiện diện
trong ring và được cần khi kiểm tra/giải mã. Startup kiểm tất cả key chưa revoke;
thiếu certificate đọc chúng sẽ dừng rõ ràng thay vì lặng lẽ tạo ring khác. Giữ cả
private key/password cũ cho tới khi có quyết định nghỉ dùng key tương ứng và đã
đối chiếu mọi envelope còn cần; backup/restore nằm sau v1. ACC-W08 không tự xóa,
revoke hoặc viết lại key XML. Giữ quá trình nghỉ dùng thành thao tác riêng có
review; không đoán key không dùng chỉ từ tuổi file.

Lỗi cấu hình/không giải mã được: giữ ring và các file cũ, kiểm tra mount/password/
fingerprint cùng người được cấp quyền. Không xóa volume, phát lại thư cũ hoặc
tạo link mới để che mất dữ liệu. Worker vẫn kiểm hạn, token policy, trạng thái
tài khoản và consumed trước khi gửi, độc lập với khả năng giải mã.

Cách dùng nhiều certificate và tạo key mới dựa trên API chính thức của
[Microsoft Data Protection](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0#unprotect-keys-with-any-certificate-unprotectkeyswithanycertificate)
và [key management](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/implementation/key-management?view=aspnetcore-10.0).
Kết quả trong repo: [ACC-W08](../records/verification/authentication/acc-w08-2026-11-30.md).
