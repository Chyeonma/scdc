# Community trên máy phát triển

Dùng [các lệnh kiểm thử chung](development.md#testing) khi chỉ cần kiểm tra thay đổi. Các bước dưới đây dành cho lúc cần tự điều khiển database thử hoặc debug từng thành phần. Nếu nâng cấp dữ liệu cũ, xem [hướng dẫn migration](database-upgrades.md#migration).

<a id="community"></a>

<a id="8-community-database-thử-và-migration"></a>

## Database thử và kiểm thử Community

Hướng dẫn chạy Community trên máy với database thử riêng: build, test backend, chạy API, chạy WebClient và test trình duyệt.

**Cập nhật 2026-11-28:** test component ghép owner trong TestServer; test mạng dựng ba host và ba database riêng. Database dưới đây chỉ là đầu vào thử, không phải database runtime dev. Chạy ứng dụng hoặc browser dùng Compose/gateway runner. Phạm vi xem [Community](../features/community/README.md), [ranh giới nguồn](../system/backend.md#source-isolation) và [hồ sơ lịch sử](../records/verification/community/README.md).

<a id="chuẩn-bị"></a>

### Chuẩn bị

Cần .NET SDK 10, Node 24/npm, Python 3, OpenSSL và PostgreSQL 18 qua Docker hoặc Podman. Chạy từ root repo trong Bash/zsh hoặc WSL. Dùng checkout hiện tại và ghi revision của lần thử:

```bash
git status --short --branch
git rev-parse HEAD
```

Không reset nhánh. Ghi kết quả `git rev-parse HEAD` vào hồ sơ của lần chạy.

<a id="local-environment"></a>

<a id="database-thử-nghiệm-riêng"></a>

### Database thử nghiệm riêng

Dùng một container riêng cho dữ liệu thử: tên `scdc-community-docs-db`, database `scdc_community_docs_test`, cổng `127.0.0.1:15432`. Nếu tên hoặc cổng đã bị dùng, đổi sang giá trị khác và sửa đồng bộ mọi biến bên dưới. Bộ test sẽ tạo, xóa database fixture và ghi dữ liệu thử, nên user PostgreSQL cần quyền làm việc đó.

```bash
export SCDC_CONTAINER_ENGINE=podman # Đổi thành docker nếu dùng Docker.
"$SCDC_CONTAINER_ENGINE" run --rm -d --name scdc-community-docs-db \
  -e POSTGRES_DB=scdc_community_docs_test -e POSTGRES_USER=scdc \
  -e POSTGRES_PASSWORD=scdc_docs_test_only \
  -p 127.0.0.1:15432:5432 docker.io/library/postgres:18-alpine
"$SCDC_CONTAINER_ENGINE" exec scdc-community-docs-db \
  pg_isready -U scdc -d scdc_community_docs_test
```

Chờ `pg_isready` báo "accepting connections" (gọi lại nếu chưa sẵn sàng). Rồi tạo schema cho **database mới của container này**:

```bash
"$SCDC_CONTAINER_ENGINE" exec -i scdc-community-docs-db \
  psql -X -v ON_ERROR_STOP=1 -U scdc -d scdc_community_docs_test \
  < database/postgres/schema.sql
```

Schema nguồn đã gồm các migration STEP-2; nâng email Identity sau khi build công cụ ở mục dưới. Cấp ba role cho database thử vừa tạo:

```bash
"$SCDC_CONTAINER_ENGINE" exec -i \
  -e IDENTITY_DB_PASSWORD=scdc_identity_dev \
  -e COMMUNITY_DB_PASSWORD=scdc_community_dev \
  -e MESSAGING_DB_PASSWORD=scdc_messaging_dev scdc-community-docs-db \
  psql -X -U scdc -d scdc_community_docs_test < database/postgres/module-roles.sql
```

Không cần seed; tài khoản thử tạo qua API. Role API không được tạo database; fixture dùng tài khoản quản trị riêng.

**Cảnh báo:** `schema.sql` có DROP SCHEMA. Database có dữ liệu cần giữ phải dùng [phần nâng cấp](database-upgrades.md#migration), không dùng lệnh trên.

<a id="community-configuration"></a>

<a id="cấu-hình-api-và-test"></a>

### Cấu hình test

Đặt trong terminal dùng để build/test. Redis thử riêng không dùng ACL hoặc dữ liệu dev:

```bash
"$SCDC_CONTAINER_ENGINE" run --rm -d --name scdc-community-docs-redis \
  -p 127.0.0.1:16379:6379 docker.io/library/redis:8.2.11-alpine
"$SCDC_CONTAINER_ENGINE" exec scdc-community-docs-redis redis-cli ping
export Authentication__Sessions__Endpoint=127.0.0.1:16379
export ConnectionStrings__TestDatabase='Host=127.0.0.1;Port=15432;Database=scdc_community_docs_test;Username=scdc;Password=scdc_docs_test_only'
export ConnectionStrings__Identity='Host=127.0.0.1;Port=15432;Database=scdc_community_docs_test;Username=scdc_identity;Password=scdc_identity_dev;Pooling=false'
export ConnectionStrings__Community='Host=127.0.0.1;Port=15432;Database=scdc_community_docs_test;Username=scdc_community;Password=scdc_community_dev'
export ConnectionStrings__Messaging='Host=127.0.0.1;Port=15432;Database=scdc_community_docs_test;Username=scdc_messaging;Password=scdc_messaging_dev;Maximum Pool Size=50'
export Modules__Identity__ExposeDevelopmentTokens=true
export Modules__Messaging__Dispatcher__Enabled=false
export Modules__Messaging__FingerprintKeyDirectory="$(mktemp -d /tmp/scdc-test-messaging-keys.XXXXXX)"
export Modules__Messaging__ActiveFingerprintKeyId=dm-local-v1
export Modules__Identity__UserSearch__CursorKeyRingPath="$(mktemp -d /tmp/scdc-test-user-search-keys.XXXXXX)"
(umask 077; openssl rand 32 > "$Modules__Messaging__FingerprintKeyDirectory/dm-local-v1.key")
```

Chờ Redis trả `PONG`. Fixture tự cấp JWT, HMAC và keyring thử; không cần chạy
lệnh khởi tạo khóa trên host Messaging. Test mạng tạo database riêng từ baseline
cho từng owner rồi xóa khi kết thúc. Không dùng các biến test này để chạy stack dev.

<a id="backend-tests"></a>

<a id="build-và-kiểm-thử-backend"></a>

### Build và kiểm thử backend

```bash
dotnet restore SCDC.slnx
dotnet build SCDC.slnx --configuration Release --no-restore -m:1
ConnectionStrings__Migration="$ConnectionStrings__TestDatabase" \
  dotnet tools/SCDC.DbMigrator/bin/Release/net10.0/SCDC.DbMigrator.dll \
  database/postgres/identity/20261126_e4-01_email_upgrade.sql
for migration in database/postgres/identity/20261129_acc-w05_validation.sql \
  database/postgres/identity/20261129_acc-w06_operator.sql \
  database/postgres/identity/20261130_acc-w07_retention.sql \
  database/postgres/community/20261130_com-w09_admission.sql \
  database/postgres/community/20261130_com-w10_invitations.sql; do
  ConnectionStrings__Migration="$ConnectionStrings__TestDatabase" \
    dotnet tools/SCDC.DbMigrator/bin/Release/net10.0/SCDC.DbMigrator.dll "$migration"
done
"$SCDC_CONTAINER_ENGINE" build --tag scdc-backend-test:ci - < tests/containers/backend-sdk.Dockerfile
python3 scripts/test_backend_container.py --engine "$SCDC_CONTAINER_ENGINE" \
  --output artifacts/community-local/backend
```

- Cấu hình thử ở trên tắt pooling của Identity và dành tối đa 50 kết nối Messaging để chạy ca giữ 40 transaction đồng thời; API local thông thường giữ mặc định 20 mỗi pool.
- Tên database phải kết thúc bằng `_test`; không trỏ bộ test vào database ứng dụng.
- Test migration tự tạo và xóa database fixture (có kiểm tra trước, rollback, checksum). Chạy test không nâng cấp database ứng dụng.
- File TRX là kết quả của lần chạy này, không thay số liệu trong hồ sơ cũ.

Các fixture trên không cung cấp HTTP server để dùng bằng trình duyệt sau khi
test kết thúc. Dừng hai container thử khi không còn dùng:

```bash
"$SCDC_CONTAINER_ENGINE" stop scdc-community-docs-redis scdc-community-docs-db
```

<a id="frontend-tests"></a>

<a id="webclient-và-browser-tests"></a>

### WebClient và browser tests

Kiểm tra frontend từ gốc repo:

```bash
npm --prefix clients/WebClient ci
npm --prefix clients/WebClient test
npm --prefix clients/WebClient run build
```

Browser dùng runner dựng stack thử riêng với ba host, Nginx, PostgreSQL và Redis:

```bash
python3 scripts/test_gateway.py --engine "$SCDC_CONTAINER_ENGINE" \
  --projects gateway community dm-mvp
```

Runner cấp secret và dữ liệu thử rồi dọn stack. Thêm `--keep` để giữ phục vụ
điều tra; địa chỉ và tên stack nằm trong log. Cần Chromium/Chrome theo
[cấu hình browser](#community). Không trỏ browser suite vào database dev.
Ghi revision, exit code, bộ test thực tế và artifact vào hồ sơ của lần chạy.

<a id="kiểm-tra-nhanh-bằng-tay"></a>

### Kiểm tra nhanh bằng tay

1. Tạo owner, member và outsider bằng luồng [Identity local](development.md#identity), xác minh email rồi đăng nhập. Token Development phục vụ local; không dùng dữ liệu đăng nhập từ seed.
2. Owner tạo cộng đồng public/immediate; member tìm/preview rồi join. Outsider không được thấy dữ liệu riêng của cộng đồng private.
3. Owner mở phần phòng từ detail, tạo phòng text, sửa tên/topic và reload. Member thấy metadata phòng có view.
4. Owner cấu hình role/ACL deny rồi personal allow; member kiểm tra lại list/detail và gọi trực tiếp API. Kiểm tra version conflict và GET đối soát trước khi lưu lại.
5. Chạy browser suite cho lost response, pending operation qua reload, stale selection/actor, pagination và roster epoch; ghi riêng lỗi API tiêm với thao tác dùng API thật.

Các bước trên chỉ kiểm tra Community, phòng và quyền. Để kiểm tra tin phòng và realtime cần chạy thêm các ca tích hợp với Messaging và SignalR. Kết quả ở đây không chứng minh các [tiêu chí Community chuyển sang v1](../releases/mvp.md#community-acceptance); xem [phần chưa chứng minh](../records/verification/community/README.md#unverified).

<a id="kết-thúc-lần-thử"></a>

### Kết thúc lần thử

Dừng API và Vite bằng Ctrl+C. Container chạy với `--rm` và không có volume, nên dừng là xóa luôn database thử:

```bash
"$SCDC_CONTAINER_ENGINE" stop scdc-community-docs-db
```

Xóa thư mục keyring tạm (tạo bằng `mktemp`) nếu không cần nữa. Giữ TRX, trace và ảnh cần review trong `artifacts/community-local/`; không commit database, khóa hay token. Kiểm tra tài liệu từ thư mục gốc repo:

```bash
python3 scripts/check_docs.py
```
