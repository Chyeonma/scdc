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
| [`compose.media-cloud.yaml`](compose/compose.media-cloud.yaml) | Media và PostgreSQL riêng khi bật LiveKit Cloud |
| [`compose.prepare.yaml`](compose/compose.prepare.yaml) | Công cụ chạy một lần; script gọi đích danh bằng `run --rm --no-deps` |
| [`compose.sample.yaml`](compose/compose.sample.yaml) | Service mẫu và đường health/JWT demo, bật bằng `SAMPLE=1` |
| [`compose.email.yaml`](compose/compose.email.yaml) | Cấu hình SMTP tùy chọn cho worker Identity |
| [`compose.identity-operator.yaml`](compose/compose.identity-operator.yaml) | Quyền CLI khóa/mở khóa opt-in, nạp env file đã duyệt ngoài repo vào Identity hiện có |
| [`compose.community-preview.yaml`](compose/compose.community-preview.yaml) | Stack preview riêng |
| [`compose.community-rollback.yaml`](compose/compose.community-rollback.yaml) | Cấu hình rollback, chỉ dùng sau rollback dữ liệu được kiểm chứng |
| [`tests/compose/`](../tests/compose/) | Stack kiểm thử riêng, có dữ liệu và project riêng |

File bổ sung ghép bằng `-f` dùng đường dẫn tương đối từ file gốc `compose.yaml`.
Các stack kiểm thử/preview chạy độc lập giữ quy tắc đường dẫn riêng của chúng.
Không có file override được tự động nạp: Make và script chọn file một cách tường minh.

<a id="service-configuration"></a>

## Cấu hình của từng thành phần

Để đổi tùy chọn trên máy, sửa **`.env` ở gốc repo**. Lần đầu, `make init` hoặc `python ops/compose.py init` tạo file này từ [`.env.example`](../.env.example) nếu chưa có. Có thể sao chép mẫu trước khi chạy `init`. Nếu đã có `.env`, chỉ thêm các dòng cần dùng. Git bỏ qua `.env`.

Các file dưới đây cấp cấu hình mặc định cho từng container qua `env_file`. Khi lập trình và demo thông thường, bạn có thể giữ nguyên các file này.

| Thành phần | Cấu hình mặc định |
|---|---|
| Identity | [`services/Identity/compose.env`](../services/Identity/compose.env) |
| Community | [`services/Community/compose.env`](../services/Community/compose.env) |
| Messaging | [`services/Messaging/compose.env`](../services/Messaging/compose.env) |
| WebClient/Nginx | [`clients/WebClient/compose.env`](../clients/WebClient/compose.env) |
| PostgreSQL nguồn | [`database/postgres/compose.env`](../database/postgres/compose.env) |
| PostgreSQL Identity | [`database/postgres/identity/compose.env`](../database/postgres/identity/compose.env) |
| Collector/OpenObserve | [`compose.collector.env`](observability/compose.collector.env), [`compose.openobserve.env`](observability/compose.openobserve.env) |

[Development](../compose.dev.yaml), [Sample](compose/compose.sample.yaml) và rollback [Community](compose/compose.community-rollback.yaml), [Messaging](compose/compose.messaging-rollback.yaml) đặt trực tiếp các biến cần đổi trong `environment`. [Sample](../services/Sample/compose.env), [Media](../services/Media/compose.env) và [SMTP](../services/Identity/compose.email.env) vẫn có cấu hình riêng. Các công cụ tạo khóa, migration, kiểm tra cutover và preview chỉ nhận file dành cho chúng.

Quyền vận hành tài khoản dùng [mẫu riêng](../services/Identity/compose.operator.env.example)
và `SCDC_IDENTITY_OPERATOR_ENV_FILE` ngoài repo, chỉ bật khi chọn overlay operator.
Chứng thư/private key của operator giữ ở máy CLI; không mount vào host Identity.
Xem [cấp quyền và chạy CLI](../services/Identity/SCDC.Identity.Operator/README.md).

### Thứ tự ưu tiên

1. Với các biến trong mẫu, Make và Python ưu tiên giá trị truyền trực tiếp qua lệnh hoặc terminal, tiếp theo là file `.env` đã chọn, sau cùng là mặc định. Compose đọc các cờ chọn dịch vụ trước khi ghép các file YAML. `SCDC_WEB_ORIGIN` và `SCDC_OBSERVE_ORIGIN` chỉ đổi đích của `check`.
2. Trong container, `run -e` ưu tiên hơn `environment`, rồi đến `env_file`. Khi cùng khai báo một biến trong `environment`, file YAML nạp sau thắng. Vì thế [SMTP](compose/compose.email.yaml) tắt token thử kể cả khi `.env` bật chúng. Chỉ biến được tham chiếu mới được chuyển vào container.
3. Lưu tùy chọn bằng tên `SCDC_*` trong mẫu. Chẳng hạn, đặt `SCDC_SAMPLE=1`, chạy `make setup ENGINE=docker` một lần rồi dùng `make up ENGINE=docker` cho các lần sau. Để tắt tạm thời, dùng `make up ENGINE=docker SAMPLE=0` hoặc đặt `SCDC_SAMPLE=0` trong terminal trước khi gọi Python.
4. Chọn file bằng `ENV_FILE` với Make hoặc `SCDC_ENV_FILE` với Python. Đặt engine, `COMPOSE_ARGS`, cờ rollback và đường dẫn file LiveKit trên dòng lệnh hoặc trong terminal. Testing dùng project riêng và bỏ qua `.env` Development.

Mật khẩu và khóa riêng được cấp qua secret. Với máy mới, `init` sinh khóa HMAC Community trong thư mục secret bên ngoài repo. Máy cũ vẫn dùng `COMMUNITY_OPERATION_KEY` trong `.env` nếu có. Khi khóa này khác khóa đã lưu, lệnh dừng để giữ nguyên dữ liệu. Không ghi thông tin xác thực thật vào các file mẫu hoặc file `compose*.env` trong Git.

### Lệnh và tùy chọn

| Mục đích | Make | Biến môi trường khi gọi Python |
|---|---|---|
| Development | `make setup` hoặc `make up` | `python ops/compose.py setup` hoặc `up` sau khi đã `init` |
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
gọi chung [`ops/compose.py`](compose.py). Với Python, trên máy mới chạy lần lượt
`python ops/compose.py init`, `config`, `setup`, `check` (thay đối số cuối).
`make config` và `make preflight` không gọi `init` và không tải mô hình.
`config` kiểm tra cấu hình sau khi ghép các file. `preflight` cần hạ tầng đã
chạy và image đã build để kiểm tra khóa, cutover và checksum ở chế độ chỉ đọc.

1. **Máy mới.** `setup` khởi tạo khóa, database và schema. Chỉ bật dịch vụ sau khi kiểm tra lại và mã hóa dữ liệu cũ thành công.
2. **Đang phục vụ.** Trước khi dừng, `up` yêu cầu đủ các migration hiện tại. `setup` và `migrate` cho phép phiên bản chưa áp dụng nhưng từ chối checksum đã thay đổi. Nếu kiểm tra sớm lỗi, ứng dụng đang chạy được giữ nguyên.
3. **Nâng cấp.** Trên bản sao dữ liệu, dùng đúng volume khóa, chạy `build`, `migrate`, `up`, `check`. Migration áp dụng thay đổi email và tài khoản Identity, quyền gia nhập Community và mã hóa nội dung tin nhắn cùng lịch sử sửa. Nếu còn dữ liệu mã hóa nhưng thiếu `content-v1.key`, khôi phục khóa gốc. Sau khi dừng, nếu một bước thất bại thì các dịch vụ ghi dữ liệu vẫn dừng để kiểm tra. Đối chiếu tin cũ và lịch sử sửa trước khi triển khai trên dữ liệu thật.

**Testing.** Cài gói bằng `npm --prefix clients/WebClient ci`. Chạy `make test ENGINE=docker` hoặc đặt `ENGINE=docker` và chạy `python ops/compose.py test`. Lệnh dùng [runner gateway](../scripts/test_gateway.py) để kiểm tra cookie HttpOnly, refresh và SignalR qua gateway lẫn Vite. Không cần `init`, mô hình, LiveKit hay trình duyệt cho hai ca này. Lệnh bỏ qua file nội suy và các tùy chọn Compose của Development. Project, database và volume được tạo riêng, container và volume thử được dọn sau khi chạy.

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
