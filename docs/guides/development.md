<a id="scdc--hướng-dẫn-phát-triển"></a>

# SCDC — Hướng dẫn phát triển

Cách cài đặt, chạy, cấu hình và kiểm thử SCDC trên máy phát triển.

Đồ án duy trì **Development** để lập trình và demo, **Testing** để chạy kiểm thử và CI. Identity, Community và Messaging có host và database riêng. AI, Media, SMTP, Sample và Community preview là tùy chọn. Xem [bảng tra cứu cấu hình](../../ops/README.md#service-configuration) khi cần thay đổi tham số.

Các lệnh chạy từ thư mục gốc repo, trừ khi ghi khác. Cấu hình và dữ liệu mẫu chỉ dùng cho môi trường phát triển.

<a id="mục-lục"></a>

## Mục lục

- [Chuẩn bị và khởi chạy](#setup)
- [Docker Desktop, Docker Engine và Podman](#container-engines)
- [Lệnh thường dùng](#short-commands)
- [Cấu hình](#configuration)
- [Tài khoản để tích hợp](#identity)
- [Database và dữ liệu mẫu](#database)
- [Quy ước code và Git](#conventions)
- [Kiểm thử](#testing)
- [CI trên GitHub Actions](continuous-integration.md)
- [Xử lý lỗi thường gặp](#troubleshooting)
- [Debug Community với database thử](community-local.md)
- [Nâng cấp dữ liệu cũ](database-upgrades.md)

<a id="setup"></a>

<a id="1-chuẩn-bị-và-khởi-chạy"></a>

## 1. Chuẩn bị và khởi chạy

| Môi trường | Lệnh với Docker | Dữ liệu |
|---|---|---|
| Development | `make setup ENGINE=docker`, các lần sau dùng `make up ENGINE=docker` | Project mặc định `scdc`, giữ volume và khóa cho lần demo sau |
| Testing | `make test ENGINE=docker` hoặc `python ops/compose.py test` sau khi đặt `ENGINE=docker` | Kiểm thử gateway tạo project, database, volume và secret riêng. Tự dọn container và volume sau khi chạy |

Không cần dựng Development trước khi chạy Testing. Cài các gói WebClient trước khi chạy kiểm thử gateway. Nếu từng dùng `DEV=0` hoặc `SCDC_DEV=0`, bỏ cờ cũ và dùng `up` để chạy lại image Development đã có.

Chuẩn bị Git, Docker với Compose hoặc Podman với Compose provider, Python 3, OpenSSL và curl. Các lệnh Make dưới đây dùng Bash, zsh hoặc WSL từ thư mục gốc repo. Trên Windows có thể dùng [PowerShell với Docker Desktop](../../README.md#windows-với-docker-desktop) và Python trực tiếp, không cần Make. Chọn Linux containers và bật WSL integration nếu chạy từ WSL.

Backend và frontend được build trong image. .NET SDK 10 và Node.js 24 chỉ cần khi debug hoặc kiểm thử trực tiếp trên máy; Python 3 cần cho các công cụ kiểm thử và tài liệu.

<a id="chạy-bằng-compose"></a>

### Chạy bằng Compose

[`compose.yaml`](../../compose.yaml) khai báo chín dịch vụ mặc định. [`compose.dev.yaml`](../../compose.dev.yaml) bổ sung build từ mã nguồn, môi trường Development và cổng debug. Make và Python ghép hai file này rồi chọn thêm cấu hình từ [`ops/compose/`](../../ops/compose/) theo tùy chọn của bạn. Công cụ chuẩn bị dữ liệu dùng [`compose.prepare.yaml`](../../ops/compose/compose.prepare.yaml). Các stack kiểm thử nằm trong [`tests/compose/`](../../tests/compose/).

**Lần đầu**, chạy `make doctor ENGINE=docker` nếu cần kiểm tra công cụ và kết nối. Lệnh chỉ đọc, dùng mẫu khi chưa có file env. Dựng môi trường bằng một lệnh sau khi chọn engine.

```bash
make setup
```

Make mặc định dùng Podman. Nếu chọn Docker, dùng `make setup ENGINE=docker`, rồi thêm `ENGINE=docker` vào mọi lệnh Make bên dưới. Kiểm tra engine theo [mục công cụ container](#container-engines) nếu không kết nối được.

`setup` thực hiện lần lượt:

1. Tạo `.env` từ [`.env.example`](../../.env.example) nếu chưa có. Khởi tạo mật khẩu database, khóa Community, Redis ACL và chứng chỉ RPC ngoài repo. Giữ nguyên file và khóa hiện hữu.
2. Kiểm tra cấu hình và build image. Nếu dịch vụ đang chạy, kiểm tra nguồn dữ liệu, checksum đã áp và khóa trước khi dừng. Máy mới chưa có schema sẽ được khởi tạo ở bước kế tiếp.
3. Khởi động PostgreSQL và Redis, chuẩn bị khóa, tạo database khi cần, kiểm tra cutover và áp migration. Kiểm tra lại schema và khóa rồi mã hóa tin nhắn cũ. Nếu migration lỗi, các dịch vụ ghi dữ liệu vẫn dừng.
4. Chạy `make check`: đợi giao diện và các endpoint health trả HTTP 200, kiểm tra PostgreSQL nhận kết nối và cấu hình Nginx hợp lệ. Lệnh thất bại nếu một bước không đạt.

**Cấu hình một lần trên máy.** Sau `make init` hoặc `python ops/compose.py init`, mở `.env` ở gốc repo. Nếu đã có file cũ, giữ nguyên và thêm những biến cần dùng từ mẫu. Khi chuyển máy, giữ đúng tên project, khóa và volume của bộ dữ liệu. Máy mới tự sinh khóa Community trong thư mục secret. Máy đã có `COMMUNITY_OPERATION_KEY` tiếp tục dùng khóa cũ.

| Biến trong `.env` | Mặc định | Khi cần thay đổi |
|---|---|---|
| `COMPOSE_PROJECT_NAME` | `scdc` | Chọn project khác, kèm cổng và thư mục secret riêng |
| `SCDC_MODERATION` | `0` | Đặt `1` để kiểm duyệt và gửi ảnh. Lần đầu có thể tải mô hình |
| `SCDC_MEDIA_CLOUD` | `0` | Điền [`.env.livekit-cloud`](../../services/Media/README.md) riêng rồi đặt `1` |
| `SCDC_SAMPLE` | `0` | Đặt `1` để chạy service mẫu |
| `SCDC_DEV_TOKENS` | `false` | Đặt `true` để thử xác minh hoặc reset khi tắt SMTP |
| `SCDC_WEB_ORIGIN`, `SCDC_OBSERVE_ORIGIN` | `http://localhost:3000`, `http://localhost:5080` | Đổi đích kiểm tra khi đã đổi cổng |

Khi thêm dịch vụ, chạy lại `setup` để chuẩn bị image và tài nguyên. Các lần `up` sau đọc cùng file. Lệnh và biến terminal được ưu tiên hơn file. Ví dụ, `make up ENGINE=docker SAMPLE=0` tắt Sample cho lần chạy đó. Với PowerShell, đặt `$env:SCDC_SAMPLE = "0"` trước `python ops/compose.py up`, rồi dùng `Remove-Item Env:SCDC_SAMPLE` để các lệnh sau đọc lại file. Xem [thứ tự ưu tiên và tùy chọn Make](../../ops/README.md#service-configuration).

Xem trạng thái sau khi dựng:

```bash
make status
```

Chín dịch vụ mặc định chạy được khi chưa có tài khoản LiveKit hoặc SMTP và không tải mô hình. Job `messaging-cursor-keygen` sao chép key ring cũ đúng một lần để giữ cursor.

| Dịch vụ | Địa chỉ |
|---|---|
| WebClient | `http://localhost:3000` |
| Swagger qua gateway (Development) | `http://localhost:3000/swagger` |
| OpenAPI JSON qua gateway | `http://localhost:3000/swagger/v1/swagger.json` |
| Swagger Identity (Development) | `http://localhost:3000/swagger/identity` |
| Swagger Community (Development) | `http://localhost:3000/swagger/community` |
| Readiness Identity, Community, Messaging | `http://localhost:3000/api/v1/health/identity/access`, `/api/v1/health/community/access`, `/api/v1/health/access` |
| Health Nginx, alias API, API | `http://localhost:3000/healthz`, `/health`, `/api/v1/health` |
| Endpoint thử JWT S1-06 (`SAMPLE=1`) | `http://localhost:3000/sample/protected`; cần bearer access token do Identity cấp |
| OpenObserve local | `http://localhost:5080`; mặc định `root@scdc.local` / `ScdcObserve!2026Local` trên volume mới |
| HTTPS qua gateway | `https://localhost:3443` |
| Vite khi sửa giao diện | `http://localhost:5173` |
| PostgreSQL | `localhost:5432` |
| PostgreSQL Identity riêng | `127.0.0.1:5433`, database `scdc_identity`; admin/runtime password qua Compose secrets |
| Identity trực tiếp để debug | `http://127.0.0.1:5027`; các luồng ứng dụng đi qua gateway |
| Community trực tiếp để debug | `http://127.0.0.1:5028`; các luồng ứng dụng đi qua gateway |

`make check` kiểm tra hạ tầng và health; để kiểm tra nghiệp vụ, tạo và xác minh hai tài khoản theo [mục 3](#identity), rồi thử gửi DM qua hai cửa sổ trình duyệt. Tài khoản seed không có mật khẩu đăng nhập thực.

Để kiểm tra giám sát, gửi một request có trace ID dễ tìm:

```bash
curl --fail -H 'traceparent: 00-11111111111111111111111111111111-2222222222222222-01' \
  http://localhost:3000/health
```

Đăng nhập OpenObserve, chọn organization `default`; trong Logs và Traces chọn stream `scdc`, khoảng thời gian vừa chạy, tìm `trace_id = '11111111111111111111111111111111'`. Sau khi Collector gửi dữ liệu, kiểm tra trace của Messaging; khi dùng `SAMPLE=1`, `/health` chuyển sang service mẫu và trace có `service_name=scdc-sample`. Cách đổi tài khoản và tra cứu xem [giám sát](../system/observability.md#s1-05-implementation).

**Dừng rồi chạy lại:**

```bash
make down
make up
make check
```

`down` giữ volume; `up` dùng lại image, dữ liệu và khóa, dừng ứng dụng trong lúc kiểm tra offline rồi mới bật lại. `up` không chạy migration; nếu schema chưa đúng phiên bản, chạy `make migrate` rồi `make up`. Khi sửa code, chạy `make build` rồi `make up` để dùng image mới. Có thể chạy lại `make setup` để build và kiểm tra toàn bộ; khóa và cấu hình hiện hữu vẫn được giữ.

Database mới tự nạp schema và seed. Với volume có dữ liệu, xem [quy trình nâng cấp](../../ops/README.md#khởi-chạy-và-cập-nhật). Script khởi tạo chỉ chạy trên volume mới.

### Identity riêng — S3-02/S3-03

[Identity](../../services/Identity/README.md) có bốn project Api/Application/Domain/Infrastructure và project mã sinh gRPC riêng. `identity-service` sở hữu API tài khoản, worker thu hồi/email, JWT private key và Redis writer. `chat-service` hiện chỉ giữ Messaging; Community đã có host riêng. Hai consumer chỉ nhận public key, Redis reader và connection của owner mình. S3-03 thêm `identity-postgres` riêng, database `scdc_identity`; source cũ giữ nguyên dữ liệu Identity nhưng role cũ `NOLOGIN` sau chuyển.

`make init` tạo hai database password ở `SCDC_IDENTITY_DB_SECRET_DIR` (mặc định `~/.local/share/scdc/identity-database-secrets`). Admin secret chỉ cấp PostgreSQL/job kiểm tra; Identity nhận runtime secret bằng `ConnectionStrings:IdentityPasswordFile`. Không xoay credential hoặc khởi tạo lại volume có dữ liệu bằng entrypoint.

**Volume MVP đã có dữ liệu:** hoàn tất [chuyển offline S3-03](../../database/postgres/identity/README.md) trước khi mở host mới. Job `identity-cutover-gate` chỉ đọc metadata, kiểm source role đã khóa và target transfer record khớp instance/OID/DB. Với volume tạo mới từ S3-03, marker khởi tạo cho phép baseline Identity mới. Gate từ chối source còn ghi hoặc đích rỗng chưa chuyển; `make up` không tự chuyển dữ liệu đang dùng. Các gate được gọi từ `ops/preflight.sh`; chỉ chạy `docker compose up` trực tiếp sẽ không thực hiện quy trình kiểm tra này. Job không phải API và không cấp credential admin cho consumer.

Gateway chuyển `/api/v1/auth`, `/api/v1/users`, `/api/v1/health/identity` và Swagger Identity tới Identity; `/api/v1/servers` và Swagger Community tới Community; DM/Hub tới `chat-service`. Các upstream được phân giải DNS lại sau đổi IP, mutation không tự retry.

`make init` chạy [công cụ cấp chứng chỉ local](../../scripts/init_rpc_certificates.py) vào `SCDC_RPC_SECRET_DIR` (mặc định `~/.local/share/scdc/rpc-secrets`). Đây là CA phát triển; mỗi host chỉ mount certificate, private key của chính nó và CA public qua Compose secrets. CA private key không mount vào container. Chứng chỉ leaf hết hạn sau 180 ngày; không tự thay khóa/chứng chỉ khi chạy lại hoặc khi phát hiện bộ thiếu. Giữ bản sao và cấp lại có chủ đích trước khi hết hạn.

RPC HTTP/2 TLS nghe cổng nội bộ 8443, bắt buộc mTLS hai chiều và peer allowlist. Mapping `InternalRpc:PeerOwners:chat-service` chỉ có Messaging; `community-service` có Community và delegation `ChannelRead` giới hạn như cấu hình bên dưới. Client xác minh tên service và CA; mỗi lời gọi có deadline hai giây và truyền cancellation. Public HTTP 8080 không cho JWT người dùng thay chứng chỉ RPC.

Chạy riêng `SCDC.Messaging.Api` cần host Identity và cấu hình `InternalRpc` tương ứng. Mục Community bên dưới cấu hình database cho test, không khởi động host ghép. Để chạy ứng dụng hiện tại, dùng Compose. Backend test component ghép module trong TestServer; `IdentityNetworkTests` và `CommunityNetworkTests` dùng ba Kestrel host thật, ba database thử và Redis để kiểm chứng mạng.

Nếu Chromium chạy bằng Playwright `launchServer` trên cùng máy, có thể đặt `SCDC_BROWSER_WS_ENDPOINT` cho runner E2E; phiên bản Playwright của server và client phải trùng. Mặc định runner vẫn dùng browser local.

### Community preview — bước 1 S3-10

Dùng `make preview-up` để chạy [Community preview](../../services/Community/README.md#chạy-preview-riêng) và `make preview-down` để dừng, giữ volume thử. Hai lệnh chọn cố định project `scdc-community-preview` kể cả khi terminal đặt tên project Development. Preview dùng khóa riêng. Liveness và database trả 200, readiness trả 503 do chưa nối Identity và Messaging.

### Community tích hợp — bước 2 S3-10

Host Community có chế độ `CommunityHost__Integrated=true` để chạy worker và gọi Identity/Messaging bằng gRPC/mTLS. `SCDC.Messaging.Api` chỉ chứa Messaging, không còn source hoặc đăng ký Community; mỗi host chỉ nhận database của owner mình. [Cấu hình ba host](../../services/Community/README.md#chế-độ-tích-hợp-qua-mạng) ghi endpoint, allowlist, delegation `ChannelRead` và cách cấp bộ chứng chỉ ba peer vào thư mục thử mới. Profile preview mặc định phía trên vẫn ở chế độ chuẩn bị.

`CommunityNetworkTests` dựng ba Kestrel host thật và ba database thử riêng từ baseline, dùng PostgreSQL/Redis và các biến môi trường test backend hiện hành. Fixture cần tài khoản admin test được tạo database; từ chối database nguồn không có hậu tố `_test`, tự xóa database sinh ra khi kết thúc. Chạy riêng bằng `dotnet test SCDC.slnx --configuration Release --filter FullyQualifiedName~CommunityNetworkTests`. Chuyển dữ liệu, callback Identity và gateway dev thật thuộc bước 3, không thực hiện chỉ bằng việc bật flag trên stack đang dùng.

### Community dev — bước 3 S3-10

PostgreSQL chính có `scdc_messaging` cho Messaging, `scdc_community` cho Community và `scdc_chat` giữ dữ liệu nguồn cũ. Identity dùng instance riêng. `init` thêm chứng chỉ Community bằng CA hiện có và giữ khóa HMAC trong `SCDC_COMMUNITY_DB_SECRET_DIR`.

Với volume cũ, dừng writer và làm [runbook chuyển Community](../../database/postgres/community/README.md) trước khi `make up`. Job `community-database-init` chỉ tạo đích rỗng; `community-cutover-gate` trong preflight từ chối nguồn còn ghi hoặc transfer chưa khớp. Volume mới được entrypoint chép seed Community sang database riêng trước khi có request. Không chạy initializer này bằng tay trên dữ liệu cũ.

Gateway `/api/v1/servers` và `/swagger/community` tới Community; `/api/v1/health/community/access` kiểm readiness thực. Debug `http://localhost:5028/swagger/community/`. `make check` kiểm cả ba host. Preview 5082 vẫn giữ trạng thái chuẩn bị. [Hồ sơ bước 3](../records/verification/architecture/s3-10-phase-3-2026-11-26.md) ghi cutover lịch sử; [ranh giới nguồn hiện tại](../system/backend.md#source-isolation) ghi thay đổi sau đó.

Chạy browser hồi quy trên stack thử riêng: `python3 scripts/test_gateway.py --engine podman --projects gateway community dm-mvp`. Cần Node/npm và Chromium/Chrome như các bộ E2E hiện hành; có thể đặt `SCDC_E2E_BROWSER_CHANNEL=chrome DM_BROWSER_CHANNEL=chrome`. Với Podman, dùng Docker Compose provider qua Podman socket; phiên diễn tập dùng Compose 5.6.0. Runner tự cấp secret, tạo dữ liệu thử và dọn stack; `--keep` giữ để điều tra, `--gateway-grep` chọn ca gateway khi kiểm tra sửa lỗi. DM fixture luôn xác minh database/container thử, không chạy trên dev.

<a id="gateway"></a>

### Nginx trước API hiện tại — S1-02

Container `web-client` phục vụ bản build React và làm gateway. Trình duyệt dùng cùng địa chỉ cổng 3000 cho giao diện, REST `/api/v1`, SignalR `/hubs/chat` và `/hubs/media` khi bật Media. Messaging chỉ mở cổng nội bộ. Gateway chờ `/api/v1/health/identity/access` trả 200 trước khi khởi động.

[Cấu hình Nginx](../../clients/WebClient/nginx.conf) được chép thành template trong image. Khi container bắt đầu chạy, entrypoint của image Nginx điền DNS lấy từ `/etc/resolv.conf`. Gateway phân giải lại `chat-service` với cache 5 giây để khôi phục sau khi API được tạo lại và đổi IP. Chạy `nginx -t` **trong container đã khởi động**, sau bước điền template:

```bash
podman compose exec web-client nginx -t
curl --fail http://localhost:3000/healthz
curl --fail http://localhost:3000/health
curl --fail http://localhost:3000/api/v1/health
```

Dùng `docker compose` nếu chọn Docker. `/healthz` chỉ kiểm tra Nginx; `/health` mặc định chuyển tới liveness Messaging, hoặc service mẫu khi bật `SAMPLE=1`; để xác nhận cả ba API và quyền truy cập dữ liệu, dùng `make check`. Khi upstream chưa sẵn sàng, các đường dẫn tương ứng có thể trả lỗi gateway; file giao diện vẫn được phục vụ.

Kiểm thử S1-02 cần Node.js 24, npm và trình duyệt Playwright. Cài Chromium bằng `npx playwright install chromium` trong `clients/WebClient`, hoặc đặt `SCDC_E2E_BROWSER_CHANNEL=chrome` nếu đã có Google Chrome.

```bash
npm --prefix clients/WebClient ci
python3 scripts/test_gateway.py --engine docker
```

Để kiểm tra nhanh ba API, cookie HttpOnly, refresh và SignalR qua gateway và Vite, chạy `make test ENGINE=docker`. Lệnh gọi `scripts/test_gateway.py --gateway-grep "Identity cookie"`. Hai ca này dùng HTTP và WebSocket trực tiếp nên chỉ cần các gói Node đã cài. Vite dùng cổng loopback trống để tránh trùng phiên dev tại 5173. Kiểm tra Media riêng bằng `python3 scripts/test_media_cloud.py --engine docker --control-only` với trình duyệt Playwright. Chế độ này kiểm tra điều khiển cuộc gọi, không cần tài khoản LiveKit.

Bộ này cần thêm Python 3. Dùng `--engine podman` nếu chọn Podman. Script build [stack thử riêng](../../tests/compose/compose.gateway-test.yaml), khởi tạo khóa DM và chạy project E2E `gateway`. Mỗi lần chạy có project `scdc-gateway-<mã-lần-chạy>`, database `scdc_gateway_test` và volume riêng; chỉ Nginx được publish ở `127.0.0.1:15310`. Bộ kiểm thử thử lại API sau restart, chủ động đổi IP container API và service mẫu, giữ nguyên container Nginx; kiểm tra service mẫu vẫn trả health khi Messaging dừng. Kết quả nằm trong `artifacts/gateway/`; stack và volume thử được dọn khi kết thúc.

Xem [kết quả kiểm thử ISSUE-003 trên Docker Desktop](../records/verification/environment/issue-003-2027-01-01.md) để đối chiếu các bước preflight, lỗi migration và đọc lại lịch sử tin nhắn.

Đổi cổng hoặc giữ stack để điều tra lỗi sau khi đã cài dependency:

```bash
python3 scripts/test_gateway.py --engine podman --port 15311 --keep
```

Script in tên project trong kết quả. Dọn đúng stack đã giữ bằng `podman compose -p <tên-project> -f tests/compose/compose.gateway-test.yaml down --volumes`; dùng cùng `GATEWAY_WEB_PORT` nếu đã đổi cổng. Chi tiết phạm vi xem [S1-02](../system/api-conventions.md#s1-02-preparation).

<a id="container-engines"></a>

<a id="docker-desktop-docker-engine-và-podman"></a>

### Docker Desktop, Docker Engine và Podman

Cả ba dùng chung [compose.yaml](../../compose.yaml) và Dockerfile. Chọn một engine và dùng nó cho cả tạo khóa, chạy, xem log và dừng; Docker và Podman không dùng chung volume dữ liệu.

| Môi trường | Chuẩn bị | Kiểm tra trước khi dựng |
|---|---|---|
| Docker Desktop | Mở ứng dụng; Windows dùng Linux containers và bật WSL integration | `docker info` và `docker compose version` |
| Docker Engine với CLI | Engine đang chạy, CLI kết nối được và đã cài Compose plugin | `docker info` và `docker compose version` |
| Podman | Cài Compose provider; Windows/macOS cần Podman machine đang chạy | `podman info` và `podman compose version` |

- [Docker Desktop](https://docs.docker.com/compose/install/) đã gồm Engine, CLI và Compose.
- [`podman compose`](https://docs.podman.io/en/latest/markdown/podman-compose.1.html) gọi một Compose provider bên ngoài (`podman-compose` hoặc `docker-compose`); chọn bằng `PODMAN_COMPOSE_PROVIDER` nếu cần.
- [Podman machine](https://docs.podman.io/en/latest/markdown/podman-machine.1.html): chưa có thì `podman machine init`, rồi `podman machine start`.

`make setup` gọi Compose và kiểm tra stack thực tế. Make không thay engine hoặc Compose provider; cần cài và khởi động chúng trước. Tên image ghi đầy đủ registry (`docker.io/library/...`, `mcr.microsoft.com/...`) để Podman không phải đoán ([quy tắc tên image](https://docs.podman.io/en/latest/markdown/podman-pull.1.html)).

<a id="debug-backend-local"></a>

### Debug backend local

Phần này là tùy chọn; cần .NET SDK 10. Mỗi host chạy trên máy chỉ nhận connection của owner mình, khóa và cấu hình RPC/mTLS tương ứng. API không tự đọc `.env` của Compose. Cấu hình [Identity](../../services/Identity/README.md) và [ba host](../../services/Community/README.md#chế-độ-tích-hợp-qua-mạng) là đầu vào bắt buộc; một lệnh chạy `SCDC.Messaging.Api` không cung cấp API Identity hoặc Community.

Build từ gốc repo:

```bash
dotnet restore SCDC.slnx
dotnet build SCDC.slnx --no-restore
```

Chỉ dừng container của host cần debug sau khi đã chuẩn bị cấu hình thay thế, rồi chạy project Api của đúng owner. Cập nhật endpoint và certificate peer của bên gọi nếu đổi địa chỉ RPC. Dùng Compose cho ứng dụng đầy đủ; [mục 8](#community) dành cho database thử và test, không phải cấu hình runtime dev.

<a id="frontend-local--terminal-khác"></a>

### Frontend local — terminal khác

```bash
cd clients/WebClient
npm ci
npm run dev
```

Phần này cần Node.js 24 và npm. Mở `http://localhost:5173`. Vite chuyển `/api`, `/hubs` và `/swagger` qua `http://127.0.0.1:3000`. Nếu đổi cổng gateway, đặt `SCDC_DEV_API_TARGET` thành URL gateway trước khi chạy Vite. Với Media, đặt thêm `VITE_MEDIA_ENABLED=true`. Dùng cùng tên host trên trình duyệt để giữ cookie HttpOnly khi chuyển qua lại giữa hai cổng.

<a id="short-commands"></a>

<a id="lệnh-ngắn-và-đồng-bộ-docs-giữa-các-nhánh"></a>

<a id="lệnh-ngắn"></a>

### Lệnh thường dùng

Chạy từ gốc repo. Make và Python dùng chung [bộ điều phối](../../ops/compose.py). Với Docker, thêm `ENGINE=docker` cho Make hoặc đặt `$env:ENGINE = "docker"` trong PowerShell. Thay `make <lệnh>` bằng `python ops/compose.py <lệnh>` trên Windows cho các lệnh stack. Bỏ qua bước `init` riêng khi dùng `setup`.

| Lệnh | Tác dụng |
|---|---|
| `make doctor` | Kiểm tra engine, Compose, OpenSSL, curl và cấu hình. Không tạo file |
| `make setup` | Tạo cấu hình khi chưa có, build, khởi chạy và kiểm tra toàn bộ stack |
| `make up` | Kiểm tra trước khi dừng ứng dụng và trước khi bật lại bằng image hiện có |
| `make migrate` | Dừng writer, kiểm cutover và áp migration owner; giữ ứng dụng dừng để đối chiếu |
| `make preflight` | Kiểm tra chỉ đọc trên hạ tầng đang chạy, gồm cutover, checksum đã áp và khóa |
| `make config` | Kiểm cấu hình đã ghép của runtime và công cụ, không gọi `init` |
| `make build` | Build toàn bộ image. Dùng `make build SERVICE=chat-service` để chỉ build Messaging, sau đó chạy `make up` |
| `make preview-up`, `make preview-down` | Chạy và dừng Community preview ở cổng 5082 |
| `make check` | Kiểm tra health, kết nối PostgreSQL và cấu hình Nginx |
| `make test` | Chạy hai ca gateway và Vite trên project Testing riêng, không gọi `init` của Development |
| `make test-backend` | Chạy các bộ test .NET trong Docker hoặc Podman với PostgreSQL và Redis riêng |
| `make test-frontend` | Chạy test Node của WebClient |
| `make status` | Xem container của project Development |
| `make logs` | Xem 100 dòng cuối của mọi service |
| `make logs SERVICE=chat-service` | Xem log của một service; thay tên bằng `postgres`, `otel-collector`, `openobserve` khi cần |
| `make down` | Dừng stack, giữ volume |
| `make docs-check` | Kiểm tra link và anchor tài liệu; cần Python 3 |

Trên PowerShell, dùng `python ops/compose.py build chat-service` rồi `python ops/compose.py up`. Xem log bằng `python ops/compose.py logs chat-service`. Khi chọn dịch vụ chưa bật, CLI liệt kê các tên hợp lệ. `setup` vẫn build toàn stack.

Để chạy project Development khác, chọn `COMPOSE_ARGS="-p scdc-demo"` và `ENV_FILE=.env.demo` cho Make hoặc `SCDC_ENV_FILE` cho Python. Nếu chạy song song, cần đặt riêng cổng và thư mục secret. `SCDC_WEB_ORIGIN` và `SCDC_OBSERVE_ORIGIN` chỉ đổi địa chỉ dùng khi `check`.

<a id="docs-sync"></a>

**Đồng bộ docs giữa các nhánh:** với [quy ước nhánh ngắn](../project/workflow.md#branches), chỉ cần `git pull --rebase origin main` trước khi mở PR. Công cụ dưới chỉ dùng cho nhánh cũ sống lâu (ví dụ `feat/identity`): nó **chép đè toàn bộ** `docs/` từ nhánh nguồn sang nhánh đích, không trộn nội dung. Cần Python 3 và Git.

```bash
python3 scripts/sync_docs.py --source main --target feat/identity --dry-run
python3 scripts/sync_docs.py --source main --target feat/identity
```

Cần working tree sạch; công cụ không tự stash, commit hay push. Chi tiết: `python3 scripts/sync_docs.py --help`.

<a id="configuration"></a>

<a id="2-cấu-hình"></a>

## 2. Cấu hình

Backend .NET đọc `appsettings.json` nếu có, sau đó nạp cấu hình theo môi trường và biến tiến trình. Riêng Messaging có `appsettings.Development.json` để debug trực tiếp. Docker không chép file này vào image. Xem [bảng cấu hình và cách áp dụng](../../ops/README.md#service-configuration).

| Khóa | Giá trị local / vai trò |
|---|---|
| `ConnectionStrings:Identity` | Host Identity: database `scdc_identity` trên instance riêng; password qua `IdentityPasswordFile` |
| `ConnectionStrings:Community` | Host Community: database `scdc_community`, user `scdc_community_service`; password qua secret file |
| `ConnectionStrings:Messaging` | Database `scdc_messaging`, user `scdc_messaging_service`, mật khẩu qua `MessagingPasswordFile` |
| `Authentication:Jwt:Issuer` / `Audience` | `SCDC` / `SCDC.WebClient`, dùng chung cho bên cấp và bên xác minh |
| `Authentication:Jwt:PublicKeyDirectory` / `KeyIds` | Thư mục public key SPKI và danh sách ID tin cậy; file `<kid>.pub.pem`, nạp khi khởi động |
| `Modules:Identity:PrivateKeyPath` / `SigningKeyId` | File private key PKCS#8 chỉ cấp cho Identity và key ID đang ký. Setup khởi tạo trong volume bền qua công cụ `identity-keygen` |
| `Modules:Identity:ExposeDevelopmentTokens` | Mặc định `false`. Chỉ chọn `SCDC_DEV_TOKENS=true` trong Development khi tắt SMTP |
| `Modules:Community:Operations:ActiveKeyId` / `Keys:<id>` | ID active và key base64 ít nhất 32 byte ngẫu nhiên; giữ key cũ cho operation còn lưu, xem [cấu hình Community](community-local.md#community-configuration) |
| `Modules:Community:KeyRingPath` | Thư mục keyring bền, API đọc/ghi được; giữ qua restart để cursor vẫn đọc được |
| `Modules:Identity:UserSearch:CursorKeyRingPath` / `ApplicationName` | Identity dùng `identity-user-search-keys` cho tìm người. Messaging dùng `scdc-messaging-cursor-keys` cho hộp thư và lịch sử DM |
| `Modules:Messaging:FingerprintKeyDirectory` / `ActiveFingerprintKeyId` | Thư mục chứa `<keyId>.key` dạng byte, tối thiểu 32 byte ngẫu nhiên; thiếu khóa chặn gửi/retry. Setup tạo khóa qua công cụ `messaging-keygen`, giữ trong volume `scdc-messaging-keys` |
| `Cors:AllowedOrigins` | Gateway ở `http://localhost:3000`, Vite ở `http://localhost:5173` |

Thời hạn token, phiên và khóa đăng nhập xem [Tài khoản](../features/accounts/README.md). Khi đặt bằng biến môi trường, thay `:` bằng `__`, ví dụ `ConnectionStrings__Identity`. Host là địa chỉ publish của database khi chạy trên máy; Compose dùng `identity-postgres` cho Identity và `postgres` cho Community/Messaging. Mỗi pool mặc định tối đa 20 kết nối; có thể đặt `Maximum Pool Size`. Runtime Identity/Community mới đọc password file theo [runbook Identity](../../database/postgres/identity/README.md) và [Community](../../database/postgres/community/README.md); password nguồn trong `.env` không thay cho secret của đích sau cutover. Tài khoản `scdc` chỉ dùng quản trị/migration.

Nguồn: [appsettings.json](../../services/Messaging/SCDC.Messaging.Api/appsettings.json), [cấu hình Development](../../services/Messaging/SCDC.Messaging.Api/appsettings.Development.json), [Vite config](../../clients/WebClient/vite.config.js).

### Khóa JWT khi debug API trên máy

Compose tự tạo khóa RSA ở lần chạy đầu; các lần sau giữ nguyên khóa trong `scdc-identity-private-keys` và `scdc-identity-public-keys`. Service mẫu chỉ nhận volume công khai chỉ đọc. Không xóa các volume khóa khi khởi động lại thông thường.

Khi chạy API trực tiếp, tạo bộ khóa local riêng trước:

```bash
export Modules__Identity__PrivateKeyPath="$(pwd)/.local/jwt/private/identity-local-v1.pem"
export Modules__Identity__SigningKeyId=identity-local-v1
export Authentication__Jwt__PublicKeyDirectory="$(pwd)/.local/jwt/public"
export Authentication__Jwt__KeyIds__0=identity-local-v1
dotnet run --project services/Identity/SCDC.Identity.Api --no-launch-profile -- --initialize-jwt-keys
```

Lệnh có thể chạy lại và không ghi đè khóa hiện hữu; private file tạo với quyền 0600 trên Unix. Giữ các biến trên trong terminal chạy API; khi chạy sample chỉ cấp các biến `Authentication__Jwt__*` và public key. Kiểm thử backend tự sinh RSA fixture riêng. Cách đổi khóa và giới hạn kiểm tra phiên của sample xem [D28–D29](../system/api-conventions.md#v1-user-token-signing).

<a id="identity"></a>

<a id="3-tạo-tài-khoản-để-tích-hợp"></a>

## 3. Tạo tài khoản để tích hợp

1. Đăng ký qua form hoặc `POST /api/v1/auth/register` với `username`, `displayName`, `email`, `password`.
2. Dùng liên kết trong email khi bật SMTP. Khi chạy với token thử, lấy `developmentVerificationToken` từ response đăng ký và gửi `POST /api/v1/auth/verify-email` với `{ "token": "..." }`.
3. Đăng nhập bằng email hoặc username. Dùng `accessToken` làm Bearer token khi gọi endpoint yêu cầu xác thực.
4. Quên mật khẩu dùng `POST /api/v1/auth/forgot-password`; response Development có thể chứa `developmentResetToken`. Dùng token đó cùng `newPassword` ở endpoint reset.

Chọn cách xác minh **trước khi đăng ký**. Mặc định SMTP và token thử đều tắt. Trên máy phát triển riêng, dùng `make up SCDC_DEV_TOKENS=true` hoặc đặt `$env:SCDC_DEV_TOKENS = "true"` trước `python ops/compose.py up`. Cấu hình SMTP tắt token thử. Sau khi thử, đặt lại `SCDC_DEV_TOKENS=false` trong `.env`, bỏ biến ghi đè ở terminal và chạy lại `up`.

Frontend quản lý phiên trong [api.js](../../clients/WebClient/src/api.js): có Web Locks thì đồng bộ phiên giữa các tab và chỉ một tab làm mới token; không có thì mỗi tab giữ token riêng. Hàm gọi API mặc định thử lại sau 401; các thao tác mở DM, gửi, sửa, xóa dùng `retry: false`. Gửi lại tin do người dùng bấm (DEC-021); kết nối lại thì tự bù dữ liệu qua REST.

<a id="database"></a>

<a id="4-database-và-dữ-liệu-mẫu"></a>

## 4. Database và dữ liệu mẫu

Hai database `scdc_messaging` và `scdc_community` dùng PostgreSQL cổng 5432. Identity dùng `scdc_identity` ở cổng 5433. Ứng dụng nhận quyền của từng dịch vụ qua [cấu hình](#configuration). Xem [thiết kế database](../system/database.md).

- `schema.sql` tạo schema, ràng buộc, index, trigger, view.
- `seed.sql` có dữ liệu mẫu; mật khẩu và token trong đó chỉ minh họa, không đăng nhập được. Tạo tài khoản mới qua API.
- Compose chạy schema, seed và script cấp quyền [init-module-roles.sh](../../database/postgres/init-module-roles.sh) trong `/docker-entrypoint-initdb.d/`; chúng **chỉ chạy khi volume mới**. Sửa SQL không cập nhật volume đã có dữ liệu. Không dùng script này như migration.

Hai view nội bộ Identity vẫn dùng để quan sát. Hai view Messaging đọc chéo đã bỏ ở S2-05; quan sát bằng bảng nội bộ hoặc API nghiệp vụ. Ví dụ:

```sql
SELECT * FROM identity.v_user_accounts ORDER BY username;
SELECT * FROM identity.v_active_sessions;
SELECT id, space_type, last_message_sequence FROM messaging.spaces;
SELECT id, space_id, conversation_sequence, version FROM messaging.messages ORDER BY space_id, conversation_sequence;
SELECT * FROM identity.outbox_events ORDER BY occurred_at;
SELECT * FROM community.outbox_events ORDER BY occurred_at;
SELECT * FROM messaging.outbox_events ORDER BY occurred_at;
```

Schema và seed có cả bảng cho tính năng chưa làm. Dữ liệu thử cho từng tính năng ghi trong trang tính năng; chạy test tích hợp trên database riêng.

<a id="conventions"></a>

<a id="5-quy-ước-code-và-git"></a>

## 5. Quy ước code và Git

- Nghiệp vụ đặt tại `services/<TênService>/` trong các project Api, Application, Domain và Infrastructure; hợp đồng giữa service nằm trong `SCDC.Contracts` và các project `.Grpc`.
- Mỗi module sở hữu dữ liệu riêng. Không tham chiếu implementation hoặc truy vấn trực tiếp dữ liệu module khác.
- Lỗi nghiệp vụ trả `Result` / `Result<T>` tại `SCDC.Shared.Core` (giữ namespace cũ `SCDC.BuildingBlocks.Application.Results`); dùng `Success` hoặc `Failure`, không ném exception cho lỗi dự kiến.
- Controllers ánh xạ lỗi theo [hợp đồng lỗi chung](../system/api-conventions.md#contracts). JSON lỗi phải khớp schema và hành vi frontend.
- Tên nhánh: `feat/<module>-<gói>`, `fix/<tên-lỗi>`; nhánh ổn định là `main`. Mỗi nhánh một gói có đầu ra kiểm tra được (code, migration, test, tài liệu). Tài liệu độc lập có thể commit thẳng lên `main`.
- Commit: `<loại>(<phạm vi>): <mô tả>`, dùng `feat`, `fix`, `refactor`, `perf`, `test`, `docs`.
- Xong một phần review được thì kiểm tra, commit, push. Merge vào `main` sau khi review; được push không có nghĩa được merge.

Khi review: đối chiếu yêu cầu và AC bị ảnh hưởng, quyền, API, dữ liệu, ngoại lệ, test, tài liệu. Thay đổi phạm vi hay quyết định thì cập nhật [hồ sơ quyết định](../records/decisions/README.md) và các trang liên quan. Tài liệu viết theo [quy ước](writing.md).

<a id="testing"></a>

<a id="6-kiểm-thử"></a>

## 6. Kiểm thử

| Khi sửa | Lệnh từ gốc repo với Docker | Điều kiện |
|---|---|---|
| API, quyền, truy vấn, Media | `make test-backend ENGINE=docker` | Docker có Compose. Image SDK tự build .NET, không cần cài SDK trên máy |
| Phiên đăng nhập, gateway, WebSocket | `make test ENGINE=docker` | Cài Node.js 24 và `npm --prefix clients/WebClient ci` |
| Giao diện, xử lý dữ liệu trên client | `make test-frontend` | Cùng bộ dependency WebClient |
| Cấu hình và tài liệu | `make config ENGINE=docker`, `make docs-check` | Với máy chưa có `.env`, dùng `doctor` để kiểm tra mẫu |

`test-backend` tạo project riêng, không công bố cổng, tự nâng cấp schema thử và tạo khóa tạm. [Test Media và test API](../../tests/containers/run-backend.sh) chạy trong container rồi dọn project, kể cả khi test lỗi. Không cần chạy Development trước. Phần dưới dành cho việc chạy chọn lọc trên máy.

Giám sát S1-05 dùng `python3 scripts/test_observability.py --engine docker` (hoặc `--engine podman`): kiểm tra log, metric, trace, dữ liệu nhạy cảm và Collector dừng trên stack riêng. Cần Python 3; cách đọc kết quả và giới hạn xem [giám sát](../system/observability.md#s1-05-implementation).

Pull request được kiểm tra bằng workflow [CI build và kiểm thử](continuous-integration.md): build toàn solution, chạy test backend với PostgreSQL riêng, chạy test và build WebClient. Hướng dẫn cấu hình check `CI` bắt buộc trước khi merge nằm trong cùng trang.

<a id="backend"></a>

### Backend

```bash
dotnet build SCDC.slnx --configuration Release
podman build --tag scdc-backend-test:ci - < tests/containers/backend-sdk.Dockerfile
python3 scripts/test_backend_container.py --engine podman
```

Bộ test gồm Identity, Community, DM/nhóm, response API, quyền, chống trùng, migration, transaction, realtime. Runner giống CI, dùng SDK image cố định và testhost riêng cho từng nhóm, đối chiếu đủ test với discovery; xem [cách chạy và chẩn đoán](continuous-integration.md#chạy-đủ-test-backend-và-chẩn-đoán-crash). Dùng `docker build` và `--engine docker` nếu chọn Docker. Có thể gọi `python3 scripts/test_backend.py` trên runtime native hoặc dùng `dotnet test --filter` để điều tra một ca riêng.

- Dùng PostgreSQL riêng, tên database kết thúc `_test`, user có quyền tạo và xóa database fixture.
- Đặt connection string và token Development theo [cấu hình](#configuration); test factory tự cấp khóa RSA. DM vẫn cần khóa fingerprint theo [hồ sơ DM](../records/verification/messaging/DM-MVP.md).
- **Không** chạy trên `scdc_chat` hay database cần giữ.

<a id="frontend--trong-clientswebclient"></a>

### Frontend — trong clients/WebClient

```bash
npm test
npm run build
```

Test Node: hàm gọi API, quản lý phiên, Community, DM. Playwright chạy với API và DB thật; bộ Community và `mergeMvp.spec.js` cần biến `_test` ([hướng dẫn Community](community-local.md#frontend-tests)). Mọi bộ E2E dùng chung `playwright.config.js`, chọn bằng `npm run test:e2e -- <project>`: `community` và các bộ DM `dm-mvp`, `dm-baseline`, `dm-search`, `dm-open`, `dm-inbox`, `dm-send`, `dm-history`, `dm-retry`, `dm-sequence`, `dm-realtime`. Bộ DM cần fixture do script nghiệm thu tạo trong `.dm-acceptance/`; hồ sơ trước 2026-11-11 còn ghi lệnh `--config playwright.dm-*.config.js` cũ. Kết quả lịch sử tại [Community](../records/verification/community/README.md) và [DM](../records/verification/messaging/README.md).

<a id="tài-liệu"></a>

### Tài liệu

```bash
python3 scripts/check_docs.py
```

Script kiểm tra link và anchor trong tài liệu hiện hành và các README; không kiểm tra archive.

- Mỗi lần chạy ca kiểm thử phải ghi build, môi trường, dữ liệu, kết quả thực tế và bằng chứng ([mẫu hồ sơ](../records/templates/release-record.md)). Quy trình xem [nghiệm thu](../releases/acceptance.md#testing) và [điều kiện phát hành](../releases/acceptance.md#release-gates).
- Lệnh trong trang này chỉ dùng trên máy; không thay manifest production ([runbook](operations.md)).
- Chưa có kịch bản kiểm thử tải (k6). Ngưỡng và cách đo xem [chất lượng](../system/quality.md#quality-targets). Fixture trong `docs/fixtures` là dữ liệu biên, không phải kết quả test.

<a id="troubleshooting"></a>

<a id="7-xử-lý-lỗi-thường-gặp"></a>

## 7. Xử lý lỗi thường gặp

Bắt đầu bằng `make doctor` trên máy mới. Khi đã có stack, kiểm tra `status`, `check` rồi xem log theo tên dịch vụ. Nếu cổng đã mở nhưng upstream chưa phản hồi, `check` chờ tối đa khoảng 45 giây cho từng địa chỉ trước khi báo lỗi.

| Hiện tượng | Kiểm tra / xử lý |
|---|---|
| API không khởi động | Kiểm tra connection string, cặp khóa RSA, key ID, môi trường và log; khởi động PostgreSQL trước |
| Khóa Community không khớp hoặc bộ secret thiếu file | Kiểm tra `SCDC_COMMUNITY_DB_SECRET_DIR`, project và `COMMUNITY_OPERATION_KEY` trong file cũ. Khôi phục đúng bộ khóa đi cùng dữ liệu trước khi chạy lại `init` |
| Công cụ chuẩn bị báo lỗi | Xem log ngay trong lệnh `make setup`; công cụ dùng `run --rm`. Writer không được bật khi một bước thất bại |
| Trùng cổng 3000/5173/5432 | Giữ 3000 cho gateway và 5173 cho Vite. Kiểm tra tiến trình đang chiếm cổng trước khi chạy |
| Checksum migration khác trên Windows | Kiểm tra `git ls-files --eol database/postgres/migrations`. Các file SQL cần có `i/lf` và `w/lf` theo [quy tắc Git](../../.gitattributes). Nếu còn CRLF, đối chiếu với bản Git và bảo toàn chỉnh sửa cục bộ trước khi chuyển về LF. Không sửa checksum đã ghi trong database. |
| Gateway trả 502 hoặc Identity khởi động lại | Chạy `make config`, `make logs SERVICE=identity-service` và kiểm tra ba URL readiness trong bảng trên. Nếu chỉ dùng `compose.yaml`, chuyển sang lệnh dev để nạp `compose.dev.yaml`. Ngoài Development cần HTTPS và chứng thư email hợp lệ ngay cả khi SMTP tắt |
| OpenObserve chưa có log hoặc trace | Kiểm tra khoảng thời gian, organization `default`, stream `scdc`; xem `make logs SERVICE=otel-collector` và `make logs SERVICE=openobserve` |
| Login tài khoản seed thất bại | Seed không chứa password đăng nhập thực; tạo và xác minh tài khoản qua API |
| Login trả 403 | Xem `errorCode`; chưa xác minh cần hoàn tất verify, không tự coi mọi 403 là phiên hết hạn |
| Không thấy Swagger | Swagger chỉ bật khi môi trường Development |
| Sửa SQL nhưng dữ liệu không đổi | Script init không chạy lại trên volume đã khởi tạo; xác định cách cập nhật dữ liệu trước khi thực hiện |
| DM hoặc tin phòng không hoạt động | Kiểm tra phiên, quyền, proxy API, Hub và khóa fingerprint. Dùng tài khoản đã xác minh |

Quan sát container local:

```bash
docker compose ps
docker compose logs chat-service postgres
```

<a id="community"></a>
<a id="8-community-database-thử-và-migration"></a>
<a id="chuẩn-bị"></a>
<a id="local-environment"></a>
<a id="database-thử-nghiệm-riêng"></a>
<a id="community-configuration"></a>
<a id="cấu-hình-api-và-test"></a>
<a id="backend-tests"></a>
<a id="build-và-kiểm-thử-backend"></a>
<a id="frontend-tests"></a>
<a id="webclient-và-browser-tests"></a>
<a id="kiểm-tra-nhanh-bằng-tay"></a>
<a id="kết-thúc-lần-thử"></a>

### Debug Community trên máy

- [Tạo database thử riêng](community-local.md#local-environment) và [cấu hình API](community-local.md#community-configuration).
- [Kiểm thử backend](community-local.md#backend-tests) và [kiểm thử giao diện](community-local.md#frontend-tests).

<a id="migration"></a>
<a id="nâng-cấp-db-đã-có-dữ-liệu"></a>
<a id="s2-03-upgrade"></a>
<a id="s2-04-s2-05-upgrade"></a>
<a id="s2-06-upgrade"></a>
<a id="s2-07-upgrade"></a>
<a id="s2-09-upgrade"></a>
<a id="s2-08-upgrade"></a>
<a id="s2-11-upgrade"></a>

### Nâng cấp từ phiên bản cũ

Xem [các bước trước khi nâng cấp](database-upgrades.md#migration), [ranh giới schema](database-upgrades.md#s2-04-s2-05-upgrade), [Redis](database-upgrades.md#s2-06-upgrade), [Community](database-upgrades.md#s2-07-upgrade), [DM](database-upgrades.md#s2-08-upgrade), [khởi tạo phòng](database-upgrades.md#s2-09-upgrade) và [phân quyền](database-upgrades.md#s2-11-upgrade).
