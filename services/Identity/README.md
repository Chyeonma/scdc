# Identity

Identity chạy API tài khoản, phiên, permit, worker thu hồi và worker email trong host riêng.
Các endpoint HTTP vẫn là `/api/v1/auth` và `/api/v1/users` qua gateway.

| Project | Trách nhiệm |
|---|---|
| SCDC.Identity.Api | HTTP, gRPC server, DI và telemetry |
| SCDC.Identity.Application | Use case, DTO và interface của tài khoản |
| SCDC.Identity.Domain | Kiểu dữ liệu tài khoản và phiên, thuần .NET |
| SCDC.Identity.Infrastructure | PostgreSQL, Redis, JWT, worker và gRPC client |
| SCDC.Identity.Grpc | Mã sinh từ hợp đồng Identity, không có nghiệp vụ |
| SCDC.Identity.Operator | CLI cho người vận hành được cấp quyền khóa/mở khóa, chỉ gọi hợp đồng gRPC |

Namespace `SCDC.Modules.Identity` được giữ để tránh đổi hàng loạt tên kiểu;
assembly và project đã thuộc service Identity. Domain/Application không kéo
ASP.NET, Redis, SQL hoặc Protobuf. Framework adapter nằm trong Infrastructure
của từng owner; Shared.Core chỉ chứa kiểu thuần .NET.

HTTP công khai nghe cổng 8080; gRPC nội bộ nghe HTTP/2 TLS 8443 và bắt buộc chứng
chỉ client từ CA cấu hình, danh tính peer và quyền owner. Consumer không nhận
JWT private key hoặc quyền ghi phiên Redis. Deadline RPC là hai giây, không tự
retry request; coordinator xử lý lại fence bằng batch bền và idempotent.

Readiness riêng: `/api/v1/health/identity/access`. Swagger Development:
`/swagger/identity`. [Hướng dẫn phát triển](../../docs/guides/development.md),
[checklist tách service](../../docs/guides/operations.md#service-extraction),
[task STEP-3](../../docs/project/tasks/step-3.md).

S3-03 dùng [PostgreSQL Identity riêng](../../database/postgres/identity/README.md).
Source runtime cũ giữ `NOLOGIN`; startup gate yêu cầu transfer record khớp nguồn
hoặc marker volume mới. Worker và EF/Npgsql đều đọc cùng runtime password file;
API không có admin connection.

<a id="email-worker"></a>

## Ca sử dụng và adapter

[Application](SCDC.Identity.Application/Accounts) thực thi đăng ký/xác minh,
email token, đăng nhập/refresh, hồ sơ, mật khẩu và phiên. Các port đọc/ghi tách
theo nhóm ca sử dụng; password hasher, token, email queue và công bố phiên có
interface riêng. Infrastructure giữ EF/Npgsql, transaction và coordinator thu hồi
bền. Command thu hồi không chứa mật khẩu hoặc token thô. Xem [ranh giới](../../docs/system/backend.md#application-use-cases).

## Email worker — E4-01

Đăng ký, quên mật khẩu và `POST /api/v1/auth/resend-verification` ghi token,
policy, delivery mã hóa và outbox cùng transaction. Worker dùng lease, kiểm
tra token trước khi gửi, gọi Gmail SMTP ngoài transaction và thử lại tối đa
5 lần. `ProviderAccepted` chỉ xác nhận SMTP đã chấp nhận thư. Reset mật khẩu
vẫn dùng coordinator thu hồi bền hiện hành.

Compose mặc định tắt gửi SMTP (`Modules:Identity:Email:Enabled=false`);
worker vẫn dọn envelope không còn hiệu lực. Key ring email dùng volume riêng
`scdc-identity-email-keys`. Ngoài Development cần `KeyCertificatePath`, có thể
cấp password certificate bằng `KeyCertificatePasswordFile`.

Lần nâng cấp đầu phải dừng và drain Identity. Job `identity-email-migration`
chạy sau cutover gate và trước host, kiểm checksum và từ chối writer cũ còn
kết nối. [Migration owner](../../database/postgres/identity/README.md#email-upgrade)
cũng chạy được bằng DbMigrator với credential admin. Runtime không có DDL.

```bash
make build
make migrate
make up
```

Gmail dev/demo dùng overlay `ops/compose/compose.email.yaml`. Cấp App Password qua file
`gmail_app_password` trong `SCDC_EMAIL_SECRET_DIR` (mặc định ngoài repo tại
`~/.local/share/scdc/email-secrets`), chỉ Identity được mount. Đặt
`SCDC_EMAIL_SENDER` và `SCDC_PUBLIC_ORIGIN`, rồi chạy:

```bash
make up COMPOSE_ARGS="-f ops/compose/compose.email.yaml"
```

Overlay tắt token Development. Host ngoài Compose dùng
`Modules:Identity:Email:AppPasswordFile`. Không đưa App Password vào repo,
CLI argv hoặc log. [S3-04](../../docs/records/verification/authentication/s3-04-2026-11-29.md)
đã kiểm chứng hai email Gmail thật, token dùng một lần và thu hồi phiên sau reset
qua API trong môi trường phát triển cô lập. Giao diện xác minh đã có [ACC-W01](../../docs/records/verification/authentication/acc-w01-2026-11-29.md);
trang reset đã có [ACC-W02](../../docs/records/verification/authentication/acc-w02-2026-11-29.md). [Hồ sơ tích hợp E4-01](../../docs/records/verification/authentication/e4-01-2026-11-26.md)
ghi các ca đồng thời, retry và restart với sender giả.

ACC-W08 bổ sung [cấu hình và runbook xoay khóa email](../../docs/guides/email-key-rotation.md).
Ngoài Development bắt buộc HTTPS origin, secret qua file tuyệt đối, active PFX
có RSA private key còn hạn và ring riêng được mã hóa. Startup từ chối ring
plaintext từ Development, thiếu certificate giải mã key cũ hoặc cấu hình sai;
không tự xóa/thay ring. Mảng `DecryptionCertificates` giữ certificate cũ chỉ để
giải mã, kể cả khi chúng đã hết hạn. Sample env ở
[compose.email-secure.env.example](compose.email-secure.env.example), không tự nạp.

Chế độ `dotnet SCDC.Identity.Api.dll --rotate-email-key` chạy một lần với config/
ring email, trước khi dựng runtime; không mở listener, kết nối DB/SMTP, sửa JWT
hoặc cursor. Nó tạo Data Protection key mới bọc bằng active certificate; phải
dừng mọi writer, giữ certificate cũ và restart toàn bộ Identity theo runbook.
Không tự revoke/xóa key. [Hồ sơ ACC-W08](../../docs/records/verification/authentication/acc-w08-2026-11-30.md)
phân biệt kiểm chứng Staging/sender thử với Gmail thật đã có ở S3-04.

## Khóa và mở khóa tài khoản — ACC-W06

[CLI operator](SCDC.Identity.Operator/README.md) gọi RPC nội bộ bằng chứng thư
riêng, ghim SHA-256, giới hạn môi trường/tài khoản/action. Application kiểm tra
trạng thái/version, quyết định và lý do; coordinator ghi fence ở Community/DM
trước khi commit trạng thái, stamp, thu hồi phiên/token và audit. Có đọc trạng
thái và biên nhận chống gửi trùng, tiếp tục được sau timeout/restart. Không cấp
database credential cho CLI hoặc thêm controller quản trị công khai.

Quyền tắt mặc định, chưa chỉ định người thực hiện. Có mẫu env tại
[compose.operator.env.example](compose.operator.env.example) và overlay opt-in
`ops/compose/compose.identity-operator.yaml`; không đưa operator private key vào
host. Áp migration owner `2026112902` qua `make migrate` trước khi khởi động.
Xem [RB-ACCOUNT](../../docs/guides/operations.md#account-support) và
[hồ sơ ACC-W06](../../docs/records/verification/authentication/acc-w06-2026-11-29.md).

## Dọn dữ liệu kỹ thuật — ACC-W07

Worker chạy cùng Identity, mặc định mỗi 60 giây, tối đa 5 lô/chu kỳ; cấu hình
`Modules:Identity:Retention` nằm trong appsettings của owner. Mỗi lô tối đa 25
user và 25 dòng mỗi nhóm/user, refresh xử lý thêm cạnh FK của các node bị dọn.
Có advisory lock giữa worker, khóa user cùng thứ tự với command bảo mật và bỏ
qua user đang bận/có revocation pending. Timeout hoặc mất transaction rollback
cả lô; lần sau xử lý tiếp, không dùng admin credential trong worker.

Sau 7 ngày tính từ khi kết thúc: dọn chi tiết phiên/refresh/token/delivery,
nội dung outbox đã xác nhận và journal terminal. Giữ đủ chuỗi refresh đang
hoạt động, session ID/mốc kết thúc, policy/cooldown, stamp/fence/epoch và biên
nhận chống trùng. Không xóa tài khoản, hồ sơ hay dữ liệu của owner khác. Audit
giữ 90 ngày; IP/user-agent bỏ sau 7 ngày. Dùng view `identity.current_security_events`
để đọc audit đúng thời hạn ngay cả khi worker chậm; không mở API audit công khai.

Migration `2026113001` chạy sau ACC-W06 qua `make migrate`; runtime chỉ được gọi
function `identity.purge_technical_data`, vẫn không DELETE/UPDATE trực tiếp audit
hoặc sửa journal bất biến. Function có quyền owner nhưng SQL cố định, cutoff
không được vượt giờ server và batch bị chặn trên; runtime không tự chọn bảng.

Telemetry xuất `identity.retention.rows` theo loại và
`identity.retention.last_success_age_seconds` (`-1` nếu chưa thành công).
Theo dõi tuổi thành công lớn hơn 180 giây sau thời gian khởi động, dùng giá trị
thành công mới nhất giữa các replica vì chỉ một worker giành lô; đồng thời xem
số dòng và backlog đến hạn. Log chỉ số lượng/loại lỗi, không in dữ liệu hoặc
exception message. Xem [hồ sơ ACC-W07](../../docs/records/verification/authentication/acc-w07-2026-11-30.md).

## Cấu hình container

Cấu hình riêng của container ở [compose.env](compose.env). JWT và phiên Redis dùng file trong [Shared](../Shared), telemetry dùng [OTLP](../../ops/observability/compose.telemetry.env). Mặc định nghiệp vụ ở `appsettings.json` của host. Xem [thứ tự ghi đè và secret](../../ops/README.md#service-configuration).
