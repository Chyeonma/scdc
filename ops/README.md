# Compose và các bước vận hành

Đồ án có hai môi trường vận hành. **Development** chạy trên máy cá nhân để phát triển và demo, giữ nguyên volume khi dừng. **Testing** dùng dữ liệu tách riêng để kiểm thử trên máy và trong CI. Chọn môi trường bằng lệnh, không cần đổi file `.env` khi chuyển sang kiểm thử.

[`compose.yaml`](../compose.yaml) mô tả chín thành phần chạy thường trực:
WebClient/Nginx, Identity, Community, Messaging (`chat-service`), hai PostgreSQL,
Redis, OpenTelemetry Collector và OpenObserve. File này dùng image; không chứa
job tạo khóa, migration, gate chuyển dữ liệu hoặc service mẫu.

## Các file cấu hình

| File | Mục đích |
|---|---|
| [`compose.yaml`](../compose.yaml) | Runtime, network mặc định, volume bền, secret và healthcheck |
| [`compose.dev.yaml`](../compose.dev.yaml) | Build từ nguồn, Development và cổng debug local |
| [`compose.moderation.yaml`](compose/compose.moderation.yaml) | Kiểm duyệt và gửi ảnh khi bật `SCDC_MODERATION=1` |
| [`compose.moderation.local.yaml`](compose/compose.moderation.local.yaml) và [`compose.moderation.media-local.yaml`](compose/compose.moderation.media-local.yaml) | Đổi cổng khi chạy thêm một project AI, kể cả khi bật Media |
| [`compose.media-cloud.yaml`](compose/compose.media-cloud.yaml) và [`compose.media-cloud.dev.yaml`](compose/compose.media-cloud.dev.yaml) | Media, PostgreSQL riêng và cờ build WebClient khi bật LiveKit Cloud |
| [`compose.prepare.yaml`](compose/compose.prepare.yaml) | Công cụ chạy một lần; script gọi đích danh bằng `run --rm --no-deps` |
| [`compose.sample.yaml`](compose/compose.sample.yaml) | Service mẫu và đường health/JWT demo, bật bằng `SAMPLE=1` |
| [`compose.email.yaml`](compose/compose.email.yaml) | Cấu hình SMTP tùy chọn cho worker Identity |
| [`compose.identity-operator.yaml`](compose/compose.identity-operator.yaml) | Quyền CLI khóa/mở khóa opt-in, nạp env file đã duyệt ngoài repo vào Identity hiện có |
| [`compose.community-preview.yaml`](compose/compose.community-preview.yaml) | Stack preview riêng |
| [`compose.community-rollback.yaml`](compose/compose.community-rollback.yaml) và [`compose.messaging-rollback.yaml`](compose/compose.messaging-rollback.yaml) | Cấu hình rollback từng dịch vụ, chỉ dùng sau rollback dữ liệu được kiểm chứng |
| [`tests/compose/`](../tests/compose/) | Stack kiểm thử riêng, có dữ liệu và project riêng |

File bổ sung ghép bằng `-f` dùng đường dẫn tương đối từ file gốc `compose.yaml`.
Các stack kiểm thử/preview chạy độc lập giữ quy tắc đường dẫn riêng của chúng.
Không có file override được tự động nạp: Make và script chọn file một cách tường minh.

<a id="service-configuration"></a>

## Cấu hình của từng thành phần

Để đổi tùy chọn trên máy, sửa **`.env` ở gốc repo**. Lần đầu, `make init` hoặc `python ops/compose.py init` tạo file này từ [`.env.example`](../.env.example) nếu chưa có. Có thể sao chép mẫu trước khi chạy `init`. Nếu đã có `.env`, chỉ thêm các dòng cần dùng. Git bỏ qua `.env`.

### Tra cứu theo việc cần làm

| Cần đổi | Nơi khai báo và giá trị mặc định | Cách áp dụng |
|---|---|---|
| Thời hạn access token và phiên | [Identity appsettings](../services/Identity/SCDC.Identity.Api/appsettings.json), `Modules:Identity:AccessTokenMinutes` = 15, `SessionDays` = 30 | `make build SERVICE=identity-service` rồi `make up` |
| JWT của các API và bộ tạo khóa | [JWT dùng chung](../services/Shared/compose.jwt.env), issuer `SCDC`, audience `SCDC.WebClient`, public key `identity-local-v1` | Đối chiếu với [cấu hình ký](../services/Identity/compose.keys.env) trước khi `up`. Đổi khóa cần kế hoạch riêng |
| Redis cho Identity, Community, Messaging, Media | [Phiên dùng chung](../services/Shared/compose.sessions.env), `auth-redis:6379`, user đọc `scdc_reader` | `up` tạo lại container có thay đổi. Chỉ [Identity](../services/Identity/compose.env) có quyền ghi phiên |
| Bộ nhớ và độ bền của Redis | [redis.conf](redis/redis.conf), `128mb`, `noeviction`, AOF với `appendfsync always`. Giới hạn container `256m` ở [Compose](../compose.yaml) | Khi sửa nội dung file mount, dùng `down` rồi `up` để Redis đọc lại. Giữ volume |
| Database và RPC của ba API | [Identity](../services/Identity/compose.env), [Community](../services/Community/compose.env), [Messaging](../services/Messaging/compose.env) | `up`. Giữ mật khẩu runtime, chứng chỉ và danh sách peer đúng từng API |
| PostgreSQL | [Instance chung](postgres/compose.env) cổng 5432, [Identity](postgres/compose.identity.env) cổng 5433, [Media](postgres/compose.media.env) dùng mạng nội bộ | Các biến khởi tạo chỉ có tác dụng với volume mới. Đọc [runbook dữ liệu](../database/postgres/README.md) khi nâng cấp |
| Bootstrap, kiểm tra nguồn và migration | [Công cụ](compose/compose.prepare.yaml) dùng file riêng trong [ops/postgres](postgres). [Community preview](compose/compose.community-preview.yaml) dùng database và secret thử riêng | Dùng `preflight` để kiểm tra. Chỉ chạy `migrate` sau khi sao lưu và thử trên bản sao |
| Địa chỉ và cổng gateway | [compose.yaml](../compose.yaml) công bố `3000` và `3443`. [Nginx](../clients/WebClient/nginx.conf) định tuyến, [env của WebClient](../clients/WebClient/compose.env) chọn upstream Community | Đổi cổng rồi `up`, đồng bộ URL kiểm tra, email, lời mời và proxy Vite nếu cần. Đổi Nginx thì build lại `web-client` |
| Vite khi sửa giao diện | [vite.config.js](../clients/WebClient/vite.config.js), cổng `5173`, `SCDC_DEV_API_TARGET` mặc định `http://127.0.0.1:3000` | Đặt biến trong terminal rồi chạy lại `npm --prefix clients/WebClient run dev` |
| Media | `SCDC_MEDIA_CLOUD=0` trong [mẫu](../.env.example). [Kết nối](../services/Media/compose.env) và [thời gian chờ](../services/Media/SCDC.Media.Api/appsettings.json) của Messaging và LiveKit lần lượt là 5 và 3 giây | Khi đổi cờ, chạy `setup` để build WebClient với `VITE_MEDIA_ENABLED` tương ứng. Với Vite đặt cờ build ở terminal. Xem [LiveKit](../services/Media/README.md) |
| Moderation | `SCDC_MODERATION=0`. [config.py](../services/Moderation/config.py) mặc định xử lý 1 yêu cầu cùng lúc và chờ tối đa 2 giây để nhận việc | Bật bằng `setup`. Đổi mặc định Python thì build lại `moderation`. Có thể ghi đè ở `environment` của container |
| SMTP và token thử | [Email](../services/Identity/compose.email.env), [Development](../compose.dev.yaml). Cả hai mặc định tắt | [Thiết lập SMTP](../services/Identity/README.md) rồi `up` với file bổ sung. SMTP luôn tắt token thử |
| Sample | [Compose Sample](compose/compose.sample.yaml), `SCDC_SAMPLE=0` | Bật bằng `setup`. Sample chỉ cần JWT và telemetry |
| Telemetry | [Biến OTLP](observability/compose.telemetry.env) dùng `http://otel-collector:4318` cho Identity, Community, Messaging và Sample. [Collector](observability/collector.yaml) dùng [env riêng](observability/compose.collector.env) để gửi về [OpenObserve](observability/compose.openobserve.env) | `up` sau khi đổi env. Khi chỉ sửa file Collector được mount, chạy `down` rồi `up` |

Áp dụng lệnh với cùng engine và tên project. `down` dừng dịch vụ và giữ volume. `setup` có thể chạy migration. Với dữ liệu cần giữ, xem [quy trình nâng cấp](#khởi-chạy-và-cập-nhật) trước.

Quyền vận hành tài khoản dùng [mẫu riêng](../services/Identity/compose.operator.env.example)
và `SCDC_IDENTITY_OPERATOR_ENV_FILE` ngoài repo, chỉ bật khi chọn overlay operator.
Chứng thư/private key của operator giữ ở máy CLI; không mount vào host Identity.
Xem [cấp quyền và chạy CLI](../services/Identity/SCDC.Identity.Operator/README.md).

### Thứ tự ưu tiên

Với ứng dụng .NET, `appsettings.json` giữ mặc định nghiệp vụ. Biến container dùng `__` thay cho `:` và ghi đè giá trị JSON. Ví dụ, để đổi thời hạn token trong một project riêng, đặt `Modules__Identity__AccessTokenMinutes` trong `environment` của `identity-service` ở file Compose bổ sung. Giá trị trong `.env` chỉ được chuyển vào ứng dụng nếu có cấu hình tham chiếu đến nó. Giữ [appsettings.Development.json](../services/Messaging/SCDC.Messaging.Api/appsettings.Development.json) cho Messaging khi debug ngoài Docker.

1. Với các biến trong mẫu, Make và Python ưu tiên giá trị truyền trực tiếp qua lệnh hoặc terminal, tiếp theo là file `.env` đã chọn, sau cùng là mặc định. Compose đọc các cờ chọn dịch vụ trước khi ghép các file YAML. `SCDC_WEB_ORIGIN` và `SCDC_OBSERVE_ORIGIN` chỉ đổi đích của `check`.
2. Trong container, `run -e` ưu tiên hơn `environment`, rồi đến `env_file`. Khi cùng khai báo một biến trong `environment`, file YAML nạp sau thắng. Vì thế [SMTP](compose/compose.email.yaml) tắt token thử kể cả khi `.env` bật chúng. Chỉ biến được tham chiếu mới được chuyển vào container.
3. Lưu tùy chọn bằng tên `SCDC_*` trong mẫu. Chẳng hạn, đặt `SCDC_SAMPLE=1`, chạy `make setup ENGINE=docker` một lần rồi dùng `make up ENGINE=docker` cho các lần sau. Để tắt tạm thời, dùng `make up ENGINE=docker SAMPLE=0` hoặc đặt `SCDC_SAMPLE=0` trong terminal trước khi gọi Python.
4. Chọn file bằng `ENV_FILE` với Make hoặc `SCDC_ENV_FILE` với Python. Đặt engine, `COMPOSE_ARGS`, cờ rollback và đường dẫn file LiveKit trên dòng lệnh hoặc trong terminal. Testing dùng project riêng và bỏ qua `.env` Development.

Mật khẩu và khóa riêng được cấp qua secret. Với máy mới, `init` sinh khóa HMAC Community trong thư mục secret bên ngoài repo. Máy cũ vẫn dùng `COMMUNITY_OPERATION_KEY` trong `.env` nếu có. Khi khóa này khác khóa đã lưu, lệnh dừng để giữ nguyên dữ liệu. Không ghi thông tin xác thực thật vào các file mẫu hoặc file `compose*.env` trong Git.

### Lệnh và tùy chọn

| Mục đích | Make | Biến môi trường khi gọi Python |
|---|---|---|
| Development | `make setup` hoặc `make up` | `python ops/compose.py setup` hoặc `up` |
| Bật kiểm duyệt và gửi ảnh | `SCDC_MODERATION=1` | `SCDC_MODERATION=1` |
| Token xác minh và reset thử, chỉ trong Development khi tắt SMTP | `SCDC_DEV_TOKENS=true` | `SCDC_DEV_TOKENS=true` |
| [Media và LiveKit Cloud](../services/Media/README.md) | `MEDIA_CLOUD=1` | `SCDC_MEDIA_CLOUD=1` |
| Service mẫu | `SAMPLE=1` | `SCDC_SAMPLE=1` |
| Gửi email thật sau khi cấu hình [SMTP](../services/Identity/README.md) | `COMPOSE_ARGS="-f ops/compose/compose.email.yaml"` | Cùng biến `COMPOSE_ARGS` |
| Chọn tệp nội suy khác | `ENV_FILE` | `SCDC_ENV_FILE` |

[Preview Community](../services/Community/README.md#chạy-preview-riêng) là tùy chọn Development với dữ liệu thử riêng. [Mẫu Staging](../services/Identity/compose.email-secure.env.example) dùng để kiểm tra yêu cầu HTTPS và chứng thư của Identity ngoài Development. Đồ án không vận hành stack Staging hay Production.

Tùy chỉnh local có thể đặt trong `services/<owner>/.env.local` (đã được Git
và build context bỏ qua), rồi tham chiếu từ `compose.override.yaml` local:

```yaml
services:
  identity-service:
    env_file:
      - ./services/Identity/.env.local
```

Chọn tường minh bằng `COMPOSE_ARGS="-f compose.override.yaml"`; Make không tự
nạp override. Dùng `make config` để kiểm tra. `compose*.env` và env local được
loại khỏi build context; các file này không được copy vào image.
Thay đổi env áp dụng khi tạo lại container, không cần sửa mã ứng dụng.

## Khởi chạy và cập nhật

Để kiểm tra máy mới, dùng `make doctor` hoặc `python ops/compose.py doctor`. Cả hai kiểm tra engine và cấu hình Compose, chưa khởi tạo secret hoặc tải mô hình. Nếu thiếu `.env`, lệnh đọc mẫu và thông báo rõ. Khi cần kiểm tra chính file đang dùng, chạy `config` sau `init`.

Các file PostgreSQL chuyển từ `database/postgres/` sang `ops/postgres/`. File của từng dịch vụ giữ nguyên tên biến. Cập nhật các đường dẫn sau nếu đang dùng file override riêng.

| Đường dẫn cũ trong `database/postgres/` | Nơi dùng hiện tại |
|---|---|
| `compose.env`, `identity/compose.env` | [PostgreSQL chung](postgres/compose.env), [Identity](postgres/compose.identity.env) |
| `community/compose.admin.env`, `messaging/compose.admin.env` | [Quản trị Community](postgres/compose.community-admin.env), [quản trị Messaging](postgres/compose.messaging-admin.env) |
| `identity/compose.cutover.env`, `identity/compose.email-migration.env` | [Kiểm tra nguồn](postgres/compose.identity-cutover.env), [migration Identity](postgres/compose.identity-migration.env) |
| `community/compose.preview.env` | [Instance preview](postgres/compose.community-preview.env) |

Sample dùng trực tiếp hai file JWT và telemetry chung thay cho `services/Sample/compose.env`. Các file `compose.env` của API chỉ chứa cấu hình riêng. JWT của ứng dụng chạy trực tiếp vẫn có giá trị mặc định trong JSON. Kiểm thử Compose đối chiếu issuer và audience giữa các API và bộ tạo khóa.

### Lệnh hằng ngày

```bash
make setup                 # Lần đầu: init, build, chuẩn bị, migrate, kiểm tra, chạy
make down                  # Dừng, giữ volume và khóa
make up                    # Kiểm tra rồi chạy lại, không build hoặc migrate
make build                 # Build phiên bản nguồn hiện tại
make migrate               # Kiểm cutover, nâng cấp DB; để ứng dụng ở trạng thái dừng
make up
make check
```

Make và script mặc định dùng Podman. Thêm `ENGINE=docker` cho mọi lệnh Make
hoặc đặt biến môi trường `ENGINE=docker` khi gọi script trực tiếp để dùng Docker.
[`setup.sh`](setup.sh), [`migrate.sh`](migrate.sh), [`preflight.sh`](preflight.sh)
gọi chung [`ops/compose.py`](compose.py). Với Python, chạy `python ops/compose.py doctor` nếu muốn kiểm tra trước, rồi `python ops/compose.py setup`. CLI tự chạy `init` khi cần và `check` sau khi dựng xong. `make build SERVICE=chat-service` chỉ build Messaging. Với Python, dùng `python ops/compose.py build chat-service` hoặc `python ops/compose.py logs identity-service`. Bỏ tên dịch vụ để áp dụng cho tất cả. Nếu đã đặt biến `SERVICE`, tham số trên dòng lệnh được ưu tiên.
`make config` và `make preflight` không gọi `init` và không tải mô hình.
`config` kiểm tra cấu hình sau khi ghép các file. `preflight` cần hạ tầng đã
chạy và image đã build để kiểm tra khóa, cutover và checksum ở chế độ chỉ đọc.

1. **Máy mới.** `setup` khởi tạo khóa, database và schema. Chỉ bật dịch vụ sau khi kiểm tra lại và mã hóa dữ liệu cũ thành công.
2. **Đang phục vụ.** Trước khi dừng, `up` yêu cầu đủ các migration hiện tại. `setup` và `migrate` cho phép phiên bản chưa áp dụng nhưng từ chối checksum đã thay đổi. Nếu kiểm tra sớm lỗi, ứng dụng đang chạy được giữ nguyên.
3. **Nâng cấp.** Trên bản sao dữ liệu, dùng đúng volume khóa, chạy `build`, `migrate`, `up`, `check`. Migration áp dụng thay đổi email và tài khoản Identity, quyền gia nhập Community và mã hóa nội dung tin nhắn cùng lịch sử sửa. Nếu còn dữ liệu mã hóa nhưng thiếu `content-v1.key`, khôi phục khóa gốc. Sau khi dừng, nếu một bước thất bại thì các dịch vụ ghi dữ liệu vẫn dừng để kiểm tra. Đối chiếu tin cũ và lịch sử sửa trước khi triển khai trên dữ liệu thật.

**Testing.** `test-backend` dùng [project riêng](../tests/compose/compose.backend-test.yaml) với PostgreSQL, Redis và .NET SDK. `test-frontend` chạy các test Node. Cả hai dùng được với Make và Python. Xem [điều kiện và phạm vi](../docs/guides/development.md#testing).

**Kiểm tra nhanh.** Cài gói bằng `npm --prefix clients/WebClient ci`. Chạy `make test ENGINE=docker` hoặc đặt `ENGINE=docker` và chạy `python ops/compose.py test`. Lệnh dùng [runner gateway](../scripts/test_gateway.py) để kiểm tra cookie HttpOnly, refresh và SignalR qua gateway lẫn Vite. Không cần `init`, mô hình, LiveKit hay trình duyệt cho hai ca này. Lệnh bỏ qua file nội suy và các tùy chọn Compose của Development. Project, database và volume được tạo riêng, container và volume thử được dọn sau khi chạy.

Các host .NET cần Swagger, HTTP local hoặc token thử vẫn chạy với `ASPNETCORE_ENVIRONMENT=Development` bên trong project Testing. Sample và Media trong các stack kiểm thử dùng `Testing`. Runner bật token cho các ca tạo tài khoản thử, tắt khi chọn `--projects identity`. Bảo mật Identity tiếp tục áp dụng theo môi trường .NET của host. [CI](../docs/guides/continuous-integration.md) chọn các bộ kiểm thử theo thay đổi của từng PR.

**Dùng Make hoặc Python để khởi động.** Chỉ nạp `compose.yaml` bỏ qua kiểm tra và cấu hình Development. Gateway chờ Identity xác nhận schema và Redis trước khi nhận lưu lượng.
Các API chỉ nhận credential runtime; credential quản trị chỉ cấp cho PostgreSQL
và công cụ cần thiết. Không tự chuyển dữ liệu MVP đang có.

Volume và project mặc định giữ nguyên tên `scdc`, nên stack hiện có tiếp tục dùng
dữ liệu và khóa cũ. Giữ cùng `COMPOSE_PROJECT_NAME` hoặc `COMPOSE_ARGS="-p ..."`
cho mọi lệnh nếu đã đặt tên khác. `make down` không xóa volume. Công cụ chạy
xong tự xóa container; `make status` hiển thị runtime.

## Tùy chọn

```bash
make setup SAMPLE=1        # Bật demo S1-03/S1-06 và health qua service mẫu
make up SAMPLE=1           # Có thể lưu SCDC_SAMPLE=1 trong .env
make setup SCDC_MODERATION=1  # Có thể lưu SCDC_MODERATION=1 trong .env
make up COMPOSE_ARGS="-f ops/compose/compose.email.yaml"
```

Runtime dùng `${SCDC_IMAGE_PREFIX:-scdc}-<service>:${SCDC_IMAGE_TAG:-latest}`. Dùng `build` khi cần dựng image, `up` để dùng image sẵn có mà vẫn giữ cấu hình Development. Bỏ `DEV=0` và `SCDC_DEV=0` trong lệnh cũ. Công cụ báo lỗi nếu còn dùng cờ này để tránh vô tình bỏ qua cấu hình Development.

`/healthz` kiểm Nginx; `/health` mặc định chuyển tới liveness Messaging. Khi
`SAMPLE=1`, `/health` chuyển sang service mẫu và `/sample/protected` bật để
demo JWT. Bình thường `/sample/protected` trả 404. Health của từng owner giữ
các đường hiện có; liveness không thay readiness database/phiên/quyền.

`ENV_FILE` chọn file môi trường; `COMPOSE_ARGS` nhận tùy chọn project và file
bổ sung. `SCDC_WEB_ORIGIN` và `SCDC_OBSERVE_ORIGIN` chọn địa chỉ cho
`make check` nếu đã đổi cổng. `SCDC_STARTUP_TIMEOUT` là thời gian chờ hạ tầng,
mặc định 120 giây. Các port debug chỉ được công bố khi nạp `compose.dev.yaml`.

## Rollback Community

Thực hiện [runbook dữ liệu](../database/postgres/community/README.md) khi writer
đã dừng. Chỉ sau khi `community-transfer --rollback-before-writes` thành công:

```bash
SCDC_COMMUNITY_ROLLBACK_IMAGE=<verified-standalone-community-image> make up ROLLBACK=1
```

Lệnh dùng gate Community với `--rollback`, giữ database đích khóa và chạy host
Community standalone trên nguồn. Gateway/callback và đường Swagger/readiness
của Community giữ nguyên; Messaging tiếp tục độc lập. Image phải chứa
`SCDC.Community.Api.dll`. Giữ `ROLLBACK=1` cho các lệnh quản lý stack đó.
`SCDC_COMMUNITY_SOURCE_DATABASE` chọn tên nguồn khi khác `scdc_chat`.
`setup`/`migrate` từ chối chế độ rollback. Gate tiếp tục chặn sau ghi; Compose
không tự phục hồi hoặc chuyển dữ liệu.

## Chuyển database Messaging

Cấu hình mới trỏ Messaging tới database riêng. Volume dev cũ phải theo [runbook S3-08](../database/postgres/messaging/README.md), dừng writer và transfer có manifest; `make up` sẽ từ chối khi nguồn chưa khóa/đích chưa khớp. `MESSAGING_ROLLBACK=1` chỉ dùng sau rollback trước ghi đã kiểm chứng. `ROLLBACK=1` của Community dùng image Community standalone; image monolith cũ không còn là đường lui cho stack mới.
