# Community service

Community có bốn project ứng dụng và project hợp đồng gRPC riêng. Host riêng có chế độ chuẩn bị mặc định và chế độ tích hợp Identity/Messaging qua gRPC/mTLS. Dev đã chuyển Community sang host/database riêng qua [bước 3](../../docs/records/verification/architecture/s3-10-phase-3-2026-11-26.md). Code bước 1–3 đã vào main qua PR #50 và PR #52; Messaging cũng đã chạy host/database riêng trên dev theo [S3-07/S3-08](../../docs/records/verification/architecture/s3-07-s3-08-2026-11-29.md), đã vào main qua PR #64.

| Project | Vai trò |
|---|---|
| `SCDC.Community.Domain` | Model và bộ tính quyền thuần .NET |
| `SCDC.Community.Application` | Handler ca sử dụng, quy tắc, command/DTO và port; không tham chiếu SQL hoặc ASP.NET |
| `SCDC.Community.Infrastructure` | Adapter query/ghi, SQL/transaction, cursor, outbox, journal/coordinator và worker |
| `SCDC.Community.Api` | HTTP Community, Swagger, health, nhận Identity fence và cấp channel readiness permit |
| `SCDC.Community.Grpc` | Mã sinh hợp đồng fence và channel readiness; chỉ chứa message/client/server base |

Domain/Application/Infrastructure giữ namespace cũ để tương thích. API, controller, lỗi, xác thực, telemetry và receiver dùng namespace `SCDC.Community.Api.*` và source của chính Community. Không có liên kết source tới `SCDC.Api`, không tham chiếu BuildingBlocks hoặc implementation Identity/Messaging. Chiều ngược lại cũng đã bỏ: host Messaging không tham chiếu implementation Community hoặc biên dịch controller Community.

Infrastructure Community sở hữu connection/pool, transaction, outbox, ghi fence, Redis reader và client gRPC. Bộ ghi dữ liệu chỉ dùng schema `community`. Core, Contracts và các project `.Grpc` là dependency công khai; Protobuf và text policy tiếp tục ở `docs/` theo D44–D47. [Phân loại BuildingBlocks](../../docs/system/backend.md#building-blocks-classification) ghi nơi sở hữu hiện tại; project và thư mục legacy đã bỏ.

## Ca sử dụng

Application điều phối tạo server/vai trò, cập nhật phòng, join/rejoin và chuẩn
bị thay đổi quyền. Infrastructure giữ các transaction port theo owner; dữ liệu,
receipt và outbox dùng cùng transaction, permit được kiểm ngay trước commit.
Các query chỉ đọc có adapter riêng. Policy writer độc lập với service nhận HTTP;
coordinator không gọi ngược hoặc ép kiểu service đó. Xem [ranh giới và kiểm thử](../../docs/system/backend.md#application-use-cases).

## Dev sau cutover

Compose mặc định chạy `community-service` với `CommunityHost__Integrated=true`, database `scdc_community` trên PostgreSQL chung với Messaging và login `scdc_community_service`. Login nguồn `scdc_community` bị khóa; schema nguồn được giữ để truy vết. Gateway cổng 3000 gửi `/api/v1/servers` và Swagger Community tới host mới; debug riêng ở `http://localhost:5028/swagger/community/`.

Host mới dùng lại volume `scdc-community-keys`, HMAC `local1` và public JWT key; private JWT key vẫn chỉ ở Identity. `make init` cấp riêng password runtime, nhận lại HMAC từ `.env` và thêm chứng chỉ Community bằng CA cũ. Với volume dev cũ, phải làm [chuyển offline](../../database/postgres/community/README.md) trước; gate không tự chuyển dữ liệu đang dùng.

## Chạy preview riêng

Preview tạo một instance PostgreSQL và các volume thử nghiệm riêng. Nó không kết nối database dev, không dùng khóa Identity thật và không thay định tuyến gateway. Đích v1 vẫn là database Community riêng trên instance chung với Messaging.

Từ gốc repo, cần Python 3, OpenSSL và Docker Compose:

```bash
export SCDC_COMMUNITY_PREVIEW_SECRET_DIR="$HOME/.local/share/scdc/community-preview-secrets"
python3 scripts/init_community_preview_secrets.py "$SCDC_COMMUNITY_PREVIEW_SECRET_DIR" --label-for-containers
docker compose -f ops/compose/compose.community-preview.yaml --profile community-preview up --build -d
```

Với Podman, dùng `podman-compose` thay cho `docker compose` trong lệnh trên. Các service chỉ bật khi chọn profile `community-preview`. Script tạo mật khẩu admin/runtime độc lập, HMAC và public key JWT thử; chạy lại giữ các giá trị cũ. Mật khẩu admin chỉ mount vào PostgreSQL, API chỉ nhận mật khẩu runtime và không có private key JWT.

| URL | Kết quả ở bước 1 |
|---|---|
| `http://localhost:5082/health/live` | 200, mode `preparation`, worker chưa bật |
| `http://localhost:5082/health/database` | 200 nếu database Community riêng và role runtime hợp lệ |
| `http://localhost:5082/health/ready` | 503 `COMMUNITY_INTEGRATIONS_NOT_CONFIGURED` |
| `http://localhost:5082/swagger/community/` | Swagger Community trong Development |
| Các API nghiệp vụ Community | 503 trước khi xác thực, đọc hoặc ghi dữ liệu |

Readiness 503 là trạng thái chuẩn bị; liveness và database khỏe chưa đủ điều kiện nhận lưu lượng. Host chưa bật worker; adapter Messaging chưa cấu hình luôn báo không sẵn sàng. Chỉ factory component test còn ghép các owner trong một process; production dùng host riêng.

Dừng preview, giữ dữ liệu thử:

```bash
docker compose -f ops/compose/compose.community-preview.yaml --profile community-preview down
```

## Chế độ tích hợp qua mạng

Đặt `CommunityHost__Integrated=true` khi chạy host Community trên stack thử riêng. Host kiểm tra database riêng và role runtime trước khi bật `CommunityAccessWorker`/`ChannelProvisionWorker`; từ chối khởi động nếu tắt RPC hoặc thiếu endpoint HTTPS. Mỗi host chỉ nhận connection string của owner mình. Identity giữ private key JWT; hai consumer chỉ cần public key và cùng cấu hình Redis phiên.

| Host | Cấu hình cho stack tích hợp |
|---|---|
| Community | `CommunityHost__Integrated=true`; `ConnectionStrings__Community`; `Modules__Community__KeyRingPath` và HMAC keyring bền; endpoint Identity/Messaging HTTPS; TLS peer `community-service`, nhận `identity-service` và `chat-service` |
| Messaging trong `SCDC.Messaging.Api` | Chỉ chứa Messaging; cấu hình cũ `Hosting__CommunityEnabled=false` còn được chấp nhận, `true` bị từ chối. Dùng `ConnectionStrings__Messaging`, endpoint Identity HTTPS; peer `chat-service`, nhận `identity-service` và `community-service` |
| Identity | `ConnectionStrings__Identity`; TLS peer `identity-service`, nhận `chat-service` và `community-service`; callback fence Community trỏ host Community, callback Messaging trỏ Messaging.Api |

Mỗi host cấu hình `InternalRpc__CertificatePath`, `InternalRpc__PrivateKeyPath`, `InternalRpc__CaPath`, `InternalRpc__AllowedPeers__0`/`__1`. HTTP mặc định cổng 8080, RPC HTTP/2 với mTLS cổng 8443. Endpoint gọi ra đặt bằng `InternalRpc__Identity__Endpoint`, `InternalRpc__Messaging__Endpoint`, `InternalRpc__Community__Endpoint` trên host tương ứng.

Identity cần thêm các thiết lập sau để phân quyền theo chứng chỉ:

```text
InternalRpc__PeerOwners__community-service__0=Community
InternalRpc__PeerOwners__chat-service__0=Messaging
InternalRpc__PermitDelegations__community-service__Messaging__0=ChannelRead
InternalRpc__Community__Peer=community-service
```

Delegation chỉ cho Community xin permit `ChannelRead` mang owner Messaging để tạo readiness permit; không cấp toàn bộ quyền Messaging hay quyền DM. Receiver Identity fence chỉ chấp nhận `identity-service`; provision và Community-policy fence ở Messaging chỉ chấp nhận `community-service`; readiness permit ở Community chỉ chấp nhận `chat-service`. Allowlist TLS và kiểm tra peer trên từng RPC đều áp dụng.

Cấp bộ chứng chỉ ba peer vào **thư mục thử mới**, không dùng lại thư mục secret dev hiện có:

```bash
python3 scripts/init_rpc_certificates.py /absolute/path/to/new-community-rpc-secrets --include-community --label-for-containers
```

Không có `--include-community`, script giữ hành vi hai peer cũ. Script từ chối nâng một thư mục hai peer có sẵn thành ba peer để tránh đổi CA/key đang dùng. Public JWT key, HMAC, Data Protection keyring và Redis dùng dữ liệu thử, không lấy secret thật. Giữ cùng environment/application name và keyring bền khi kiểm tra restart.

Các RPC provision `Prepare/Confirm/Cancel/Get/Activate` và fence giữ operation ID, fingerprint, generation và scope qua serialize/deserialize. Mỗi lời gọi có deadline 2 giây và nhận cancellation của caller; transport không tự retry. Coordinator/worker dùng journal bền để gửi lại sau mất phản hồi hoặc restart; chỉ ACK receipt khớp toàn bộ batch và đúng owner. Các quyết định terminal không đổi khi gửi lại.

Trong chế độ tích hợp, `/health/ready` chỉ trả 200 khi database Community, Redis phiên và hai dependency qua mTLS đều sẵn sàng. Messaging mất kết nối làm readiness 503; các luồng độc lập như đọc server vẫn hoạt động. Thao tác cần Messaging giữ kết quả pending/lỗi theo hợp đồng và tiếp tục bằng journal khi service trở lại. Profile preview phía trên vẫn mặc định `preparation`, không tự nối sang dev.

Compose mặc định đã áp dụng đồng bộ các thiết lập này sau cutover dev. Stack thử dùng database/secret riêng. Chạy lại hoặc rollback theo [runbook Community](../../database/postgres/community/README.md) và [checklist](../../docs/guides/operations.md#service-extraction). Rollback trước ghi dùng `SCDC_COMMUNITY_ROLLBACK_IMAGE` là image Community standalone đã kiểm chứng; overlay giữ Messaging độc lập và không build lại image rollback.

## Kiểm tra và phần tiếp theo

`CommunityHostTests` kiểm tra chuẩn bị, database, quyền runtime, Swagger, chặn API và assembly reference. `CommunityNetworkTests` chạy ba host thật qua mTLS và ba database riêng; kiểm tra provision, receipt, delegation, lỗi mạng, deadline/cancellation, thu hồi quyền, restart và ngắt SignalR. Test component ghép owner trong fixture, không phải host production. [Kiểm tra ranh giới nguồn](../../scripts/tests/test_service_boundaries.py) chặn dependency implementation hoặc source link ngoài owner.

Build riêng bằng `dotnet build services/Community/SCDC.Community.Api/SCDC.Community.Api.csproj -c Release`. Dockerfile chỉ copy Community, Core, Contracts, project hợp đồng Identity/Messaging, Protobuf và text policy; không cần source API cũ, BuildingBlocks hoặc implementation hai service kia. Build toàn bộ bằng `dotnet build SCDC.slnx -c Release`; PostgreSQL/Redis cho test theo [hướng dẫn](../../docs/guides/development.md#community).

[Hồ sơ dọn nguồn 2026-11-28](../../docs/records/verification/architecture/community-source-isolation-2026-11-28.md) ghi kết quả publish từ cây tối thiểu và hồi quy; chưa triển khai lại stack dev trong gói này.

Baseline database thử nằm trong [database/postgres/community](../../database/postgres/community/README.md). Bước 3 đã chuyển dev và kiểm chứng theo [hồ sơ](../../docs/records/verification/architecture/s3-10-phase-3-2026-11-26.md). S3-09/S3-10 đã hoàn tất và vào main; Messaging/Media còn task tách riêng. Readiness/Activate chưa có caller production cho tính năng chat phòng.

Nguồn: [task S3-10](../../docs/project/tasks/step-3.md), [cấu trúc backend](../../docs/system/backend.md#v1-code-layout), D12, D40, D43, D47.

## Cấu hình container

Nhánh COM-W09/W10 bổ sung API/UI thông tin server, join mode, xin duyệt và lời
mời. Application điều phối qua port; Infrastructure giữ SQL/permit/outbox.
Các đường nhận thành viên dùng chung membership writer và tạo epoch mới khi
tham gia lại. [Kiểm chứng](../../docs/records/verification/community/admission-invitations.md)
ghi phạm vi và giới hạn; chưa có chuyển chủ/rời thật, writer tin phòng hoặc thông báo.
Sau cutover phải chạy `make migrate` với owner để nâng schema trước `make up`.
`Modules__Community__Invitations__PublicOrigin` trong `compose.env` trỏ tới
WebClient; giữ nguyên key ring Community qua các lần triển khai để copy link cũ.

Cấu hình mặc định ở [compose.env](compose.env). Các file `compose.<chế-độ>.env` cạnh đó
được nạp theo chế độ Compose; giá trị riêng của ứng dụng tiếp tục ở
`appsettings.json` của host. Tham số chung cho Compose và file secret xem
[hướng dẫn cấu hình](../../ops/README.md#service-configuration).
