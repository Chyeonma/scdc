# SCDC — Tổ chức backend

Trang này mô tả cấu trúc code backend (.NET 10), quy tắc phụ thuộc giữa các phần, và các quyết định v1 về worker, Hub, repository, chia project, thư viện dùng chung và mã sinh từ gRPC.

**Trạng thái cập nhật 2026-11-29:** Identity, Community và Messaging đã chạy bằng host/database riêng trên dev. `SCDC.Messaging.Api` dùng `scdc_messaging` với runtime `scdc_messaging_service`; tài khoản nguồn `scdc_messaging` đã khóa `NOLOGIN`. Code S3-07/S3-08 đã vào main qua PR #64; xem [hồ sơ](../records/verification/architecture/s3-07-s3-08-2026-11-29.md). Community đã có adapter HTTP và hạ tầng cục bộ, không liên kết source từ API cũ hoặc tham chiếu BuildingBlocks. Community dùng `scdc_community` trên instance PostgreSQL chung với Messaging, runtime `scdc_community_service`; login nguồn `scdc_community` giữ `NOLOGIN`. [Bước 3 S3-10](../records/verification/architecture/s3-10-phase-3-2026-11-26.md) là hồ sơ lịch sử cutover. Việc tách ba service không tự xác nhận nghiệm thu bốn service hoặc đóng các task Media còn lại.

**Host Community:** chương trình mặc định ở chế độ chuẩn bị; Compose dev đặt `CommunityHost:Integrated=true` để bật worker, nhận Identity fence và gọi Messaging qua gRPC/mTLS. [Preview](../../services/Community/README.md) riêng vẫn preparation/503. Giới hạn và cấu trúc Identity xem [S3-02/S3-03](../records/verification/architecture/s3-03-2026-11-25.md); bốn service nghiệp vụ chưa tách đầy đủ.

## Cấu trúc hiện tại

```text
services/
├── Identity/
│   ├── SCDC.Identity.Api/
│   ├── SCDC.Identity.Application/
│   ├── SCDC.Identity.Domain/
│   ├── SCDC.Identity.Infrastructure/
│   └── SCDC.Identity.Grpc/ # Mã sinh hợp đồng, không có nghiệp vụ
├── Community/
│   ├── SCDC.Community.Api/ # HTTP, lỗi, xác thực, telemetry và receiver của Community
│   ├── SCDC.Community.Application/
│   ├── SCDC.Community.Domain/
│   ├── SCDC.Community.Infrastructure/
│   └── SCDC.Community.Grpc/
├── Messaging/
│   ├── SCDC.Messaging.Api/ # HTTP, SignalR, worker và RPC
│   ├── SCDC.Messaging.Application/
│   ├── SCDC.Messaging.Domain/
│   ├── SCDC.Messaging.Infrastructure/
│   └── SCDC.Messaging.Grpc/
├── Sample/                 # Service mẫu dùng trong kiểm thử gateway/JWT/telemetry
├── Shared/SCDC.Shared.Core/ # Kiểu JWT trust, Result, văn bản thuần .NET
└── SCDC.Contracts/          # Interface và DTO thuần giữa owner

tests/SCDC.Api.Tests/       # Test backend
tools/SCDC.DbMigrator/      # Migration/chuyển dữ liệu; chỉ tham chiếu Core và Npgsql
```

| Phần | Làm gì |
|---|---|
| Domain | Trạng thái, quy tắc nghiệp vụ |
| Application | Điều phối từng ca sử dụng, kiểm tra dữ liệu, interface lưu trữ |
| Infrastructure | SQL, EF Core, Npgsql, bảo mật, khóa, phân trang, tích hợp ngoài |
| API | Lấy người thực hiện từ phiên, nhận input, gọi Application, chuyển `Result` thành HTTP |
| Module bootstrap | Đăng ký DI, cấu hình, interface công khai |

Identity, Community và Messaging có Application thực thi ca sử dụng. Các handler
chọn bước xử lý, chuẩn hóa command, áp dụng quy tắc và gọi port của owner; các
port không truyền `IQueryable`, `DbContext` hoặc transaction của nhà cung cấp.
Domain/Application không tham chiếu SQL, Redis, ASP.NET hoặc Protobuf. Domain mở
quyền cho Application của chính owner, không mở sang service khác.

Infrastructure cài các port PostgreSQL, khóa, cursor, outbox, password/token,
Redis và gRPC. Những query chỉ đọc được đặt trong adapter query riêng; journal,
lease và tiếp tục công việc sau restart vẫn trong worker/coordinator của owner.
Messaging đã chuyển Hub, registry, dispatcher và reconciler sang Api; kiểm quyền giao payload ở Application, SQL claim/ack ở Infrastructure. BuildingBlocks legacy đã bỏ. Chưa tạo thư viện Hosting chung.

<a id="application-use-cases"></a>

### Điều phối ca sử dụng và transaction cục bộ

- [Identity](../../services/Identity/SCDC.Identity.Application/Accounts): đăng ký, xác minh, email token, đăng nhập/refresh, hồ sơ và mật khẩu. Các port lưu trữ tách theo đăng ký, xác thực và hồ sơ; password/token/email/session có port riêng.
- [Community](../../services/Community/SCDC.Community.Application): tạo server, tạo vai trò, cập nhật phòng và join/rejoin. Application quyết định replay, xung đột, no-op, giới hạn và command gửi cho coordinator.
- [Messaging](../../services/Messaging/SCDC.Messaging.Application): mở DM, gửi/gửi lại, sửa/xóa, inbox và lịch sử. Tạo nhóm, likes và kiểm quyền giao payload cũng ở Application. Phần chọn permit, frontier và cursor thuộc Application; mã bảo vệ cursor và truy vấn nằm trong Infrastructure.

Một transaction port luôn thuộc một owner và một request. Adapter giữ cùng
connection/transaction cho dữ liệu, receipt và outbox, kiểm permit ngay trước
commit và rollback khi thoát chưa commit. Lời gọi lấy permit/lookup giữ nguyên
thứ tự ngoài transaction nơi hợp đồng yêu cầu; không tách mỗi lệnh ghi sang
một connection hoặc tự đưa RPC vào transaction.

Policy Community được áp dụng qua writer riêng. Coordinator không resolve hoặc
ép kiểu `IRoleService`/`IChannelService` để gọi lại service nhận HTTP. Việc tạo
scope DI nằm tại adapter quản lý lifetime; command JSON và fingerprint đã lưu
được giữ tương thích.

Unit test Application dùng port giả để kiểm quyết định nghiệp vụ. Các test HTTP,
PostgreSQL/Redis, gRPC/mTLS, tranh chấp, mất phản hồi và restart tiếp tục kiểm
adapter thật. Unit test không thay cho kiểm chứng transaction hoặc thu hồi quyền.

### Quy tắc phụ thuộc

- Domain không phụ thuộc HTTP, giao diện hay nhà cung cấp bên ngoài.
- Module chỉ dùng Contracts của module khác; không tham chiếu code cài đặt hay truy vấn bảng của module khác.
- Lỗi dự kiến dùng `Result` hoặc `Result<T>`; exception chỉ cho lỗi bất thường. Cách chuyển sang HTTP xem [quy ước API](api-conventions.md).
- Xác định transaction, guard, thứ tự khóa và cách gửi lại trước khi viết thao tác ghi. Transaction dùng chung chỉ đúng cho MVP, không dùng được giữa các service.
- Kiểm tra quyền ở server. Guard giữ hiệu lực tới commit khi nghiệp vụ cần.

Mỗi trang tính năng ghi luồng API → Application → Domain và lưu trữ, dữ liệu sở hữu, hợp đồng với module khác, transaction, lỗi và tình huống đồng thời. Trang này chỉ giữ quy ước chung.

Code: [Messaging host](../../services/Messaging/SCDC.Messaging.Api/Program.cs), [CommunityModule](../../services/Community/SCDC.Community.Infrastructure/CommunityModule.cs), [phân loại BuildingBlocks](#building-blocks-classification). Các bước chuẩn bị xem [quy trình](../project/workflow.md#process).

<a id="source-isolation"></a>

### Ranh giới nguồn Community

- `Community.Api` sở hữu controller, chuẩn lỗi, xác thực consumer, Swagger và telemetry; không có `Compile Include` lấy code từ host khác.
- `Community.Infrastructure` sở hữu connection/pool Community, transaction, outbox, ghi fence, Redis reader và client gRPC. Các bộ ghi dữ liệu chỉ chọn schema `community`; không có nhánh ghi schema Messaging.
- Community chỉ tham chiếu project của mình, `SCDC.Shared.Core`, `SCDC.Contracts` và các project hợp đồng `.Grpc`. Domain/Application không tham chiếu framework hay implementation bên ngoài.
- Host Messaging không tham chiếu Application/Infrastructure/API Community và không ghép controller Community. Factory component test ghép các implementation một cách tường minh; test ba host thật tiếp tục kiểm chứng đường mạng.
- Theo D42/D45, adapter cần framework được đặt trong owner. Có một số mã giao thức lặp giữa các owner; khi đổi giao thức cần chạy test tích hợp với producer/consumer thật và giữ tương thích, không đưa SQL, fence hoặc chính sách quyền vào Core để giảm lặp.
- [Dockerfile Community](../../services/Community/SCDC.Community.Api/Dockerfile) chỉ copy nguồn Community, Core, Contracts, các project gRPC và tài nguyên hợp đồng. Build không cần source `SCDC.Api`, BuildingBlocks hoặc implementation Identity/Messaging.
- Rollback trước ghi dùng image Community standalone đã kiểm chứng qua `SCDC_COMMUNITY_ROLLBACK_IMAGE`, giữ Messaging độc lập. Host ghép cũ không dùng cho stack sau S3-07/S3-08; Messaging tiếp tục từ chối `Hosting:CommunityEnabled=true`.

[Kiểm tra ranh giới nguồn](../../scripts/tests/test_service_boundaries.py) kiểm graph project và liên kết source trên CI. [CommunityHostTests](../../tests/SCDC.Api.Tests/Infrastructure/CommunityHostTests.cs) kiểm assembly reference; [CommunityNetworkTests](../../tests/SCDC.Api.Tests/Infrastructure/CommunityNetworkTests.cs) kiểm các host thật qua gRPC/mTLS. Build/test/deploy riêng là tiêu chí cần tiếp tục ghi bằng chứng, không suy ra chỉ từ cây thư mục.

[Hồ sơ dọn nguồn 2026-11-28](../records/verification/architecture/community-source-isolation-2026-11-28.md) ghi build từ cây nguồn tối thiểu, test và giới hạn của lần thay đổi này.

<a id="s2-10-contracts"></a>

### S2-10 — Hợp đồng giữa module

`SCDC.Contracts` chỉ chứa DTO, mã lỗi và interface bất đồng bộ có `CancellationToken`. Hợp đồng không nhận connection, transaction, DbContext hay lớp triển khai của module khác. Identity tự tạo connection bằng `IdentityDbContext`; Community dùng `RelationalWorkScope`; Messaging dùng `MessagingSession`. Các transaction chỉ tồn tại trong owner.

| Lời gọi đang dùng | Giới hạn chờ | Gửi lại sau lỗi hoặc mất phản hồi |
|---|---|---|
| `IIdentityPermitIssuer` từ Community và Messaging | 2 giây, trước transaction nghiệp vụ | Lấy permit mới theo quyền hiện tại; không tăng epoch, không dùng permit đã hết hạn hay bị fence chặn |
| `IIdentityFenceOwner`, `ICommunityFenceOwner` | 2 giây mỗi owner | Giữ operation ID, batch ID và scope; receipt bền sau commit, nội dung khác bị từ chối |
| `IChannelProvisioning.Prepare/Confirm/Cancel` | 2 giây mỗi lời gọi | Giữ operation ID, channel ID và fingerprint; quyết định đã chốt không lùi, không tạo lại tài nguyên |
| `IUserDirectory` batch, `IHistoricalUserSummaryReader` | 2 giây, ngoài transaction bên gọi | Lookup lại được; chỉ trả nhãn công khai, không cấp quyền ghi hoặc phát tin |
| `IAuthenticatedSessionReader`, `ISessionStoreReadiness` | Redis connect và command 500 ms; hủy theo caller | Đọc lại trạng thái mới; lỗi hoặc chưa sẵn sàng không được cấp quyền |

Timeout không chứng minh bên nhận đã rollback. Coordinator chỉ ACK khi receipt khớp owner, operation, batch, generation và scopes; khi chưa rõ kết quả, tiến trình đã lưu tiếp tục bằng cùng ID. ACK tương đương sau serialize/deserialize được chấp nhận, không phụ thuộc tham chiếu đối tượng trong process. GET trạng thái là đường đọc cục bộ của authority; `Get/Activate` và permit readiness đã có transport gRPC và test tích hợp, nhưng chưa có caller production cho tin phòng, caller mới phải dùng cùng deadline.

Ở host Community tích hợp, Identity fence được nhận bởi [CommunityIdentityFenceEndpoint](../../services/Community/SCDC.Community.Api/InternalRpc/CommunityIdentityFenceEndpoint.cs); adapter [RemoteMessaging](../../services/Community/SCDC.Community.Infrastructure/Transport/RemoteMessaging.cs) gửi provision và policy fence sang Messaging. [Các receiver Messaging](../../services/Messaging/SCDC.Messaging.Api/InternalRpc/MessagingControlEndpoints.cs) nằm trong Messaging.Api độc lập. Identity chỉ delegation `ChannelRead` cho Community xin permit owner Messaging; từng receiver xác thực đúng danh tính service, không chỉ dựa vào allowlist TLS.

Đã bỏ bốn guard/lifecycle transaction cũ, `ISharedDatabaseSession` và `ISharedDatabaseTransaction`, cùng hai placeholder `IChannelAccessChecker`, `IRealtimeAccessRevoker` theo [bảng ranh giới](database.md#s2-01-boundaries). Luật ACL trong `CommunityChannelGuard` vẫn dùng nội bộ. `AccountActor`, reader hồ sơ, tra cứu công khai, Redis và các hợp đồng permit/fence/provision hiện hành được giữ. Host gRPC và mTLS thuộc STEP-3; [S2-11](../records/verification/architecture/s2-11-2026-11-25.md) thu hẹp grant tạm, sửa timeout trước advisory lock và kiểm chứng lỗi dưới tải.

[Hồ sơ S2-10](../records/verification/architecture/s2-10-2026-11-24.md) ghi build, kiểm thử, đối chiếu ranh giới và các giới hạn của lần triển khai này.

---

## Thiết kế v1: cấu trúc code

<a id="v1-repository-organization"></a>

### D39 — Giữ một repository

**Quyết định:** bốn service, WebClient, hợp đồng và tài liệu tiếp tục ở chung repository hiện tại. Mỗi service vẫn build và triển khai riêng.

**Lý do:** review thay đổi liên quan trong cùng PR, tra cứu một nơi. **Đổi lại:** phải giữ ranh giới phụ thuộc giữa service và kiểm soát thay đổi code dùng chung. Tham khảo [monorepo và nhiều repo](https://learn.microsoft.com/en-us/azure/architecture/microservices/ci-cd#monorepo-vs-multirepo).

<a id="v1-service-projects"></a>

### D40 — Mỗi service bốn project

**Quyết định:** mỗi service có bốn project: Api, Application, Domain, Infrastructure. Tổng 16 project ứng dụng.

**Lý do:** chiều tham chiếu giữa project chặn được phụ thuộc sai. **Đổi lại:** thêm project và reference phải duy trì. Phương án một project mỗi service (chia bằng thư mục) ít project hơn nhưng không tự chặn được tham chiếu sai. Tham khảo [Microsoft](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures).

Test, thư viện dùng chung và mã sinh từ Protobuf không tính vào 16 project.

<a id="v1-feature-organization"></a>

### D41 — Trong project, nhóm code theo chức năng

**Quyết định:** trong mỗi project, nhóm code trước theo chức năng (ví dụ `Channels/`, `Memberships/`), không theo loại kỹ thuật (`Services/`, `Stores/`).

| | Theo chức năng (chọn) | Theo loại kỹ thuật |
|---|---|---|
| Application | `Channels/CreateChannel.cs`, `Channels/ChannelErrors.cs` | `Services/CreateChannel.cs`, `Errors/ChannelErrors.cs` |
| Infrastructure | `Channels/ChannelStore.cs`, `Memberships/MembershipStore.cs` | `Persistence/Stores/ChannelStore.cs` |

**Lý do:** dễ tìm và sửa code của một chức năng. **Đổi lại:** phải xác định ranh giới chức năng và phần thực sự dùng chung. Tham khảo [nhóm code theo chức năng](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/develop-asp-net-core-mvc-apps#feature-organization).

- Một chức năng có thể có phần ở cả bốn project.
- Domain nhóm quy tắc và trạng thái liên quan, không tạo model riêng cho từng thao tác.
- Phần dùng chung trong service (kết nối DB, cấu hình, transport) đặt theo trách nhiệm; bốn project không cần cây thư mục giống nhau.
- Không tạo thư mục rỗng. Tên trong bảng chỉ là ví dụ.

<a id="v1-code-layout"></a>

### D43 — Cây project và chiều tham chiếu

**Quyết định:**

```text
services/
├── Identity/
│   ├── SCDC.Identity.Api/
│   ├── SCDC.Identity.Application/
│   ├── SCDC.Identity.Domain/
│   └── SCDC.Identity.Infrastructure/
├── Community/
│   ├── SCDC.Community.Api/
│   ├── SCDC.Community.Application/
│   ├── SCDC.Community.Domain/
│   └── SCDC.Community.Infrastructure/
├── Messaging/
│   ├── SCDC.Messaging.Api/
│   ├── SCDC.Messaging.Api/ # HTTP, SignalR, worker và RPC
│   ├── SCDC.Messaging.Application/
│   ├── SCDC.Messaging.Domain/
│   └── SCDC.Messaging.Infrastructure/
└── Media/
    ├── SCDC.Media.Api/
    ├── SCDC.Media.Application/
    ├── SCDC.Media.Domain/
    └── SCDC.Media.Infrastructure/
```

Mỗi thư mục chứa file `.csproj` cùng tên, ví dụ `services/Community/SCDC.Community.Api/SCDC.Community.Api.csproj`. `Media` là tên code của Media control (LiveKit là thành phần riêng). Các thư mục `clients/WebClient/`, `database/`, `tests/`, `tools/`, `docs/` giữ nguyên vai trò.

Chiều tham chiếu **trong một service**:

```mermaid
flowchart LR
    Api[Api] --> Application[Application]
    Api -->|Bootstrap / DI| Infrastructure[Infrastructure]
    Application --> Domain[Domain]
    Infrastructure --> Application
    Infrastructure --> Domain
```

- **Application** khai báo interface cần dùng; **Infrastructure** cài đặt chúng; **Api** nối hai bên bằng DI lúc khởi động. Vì vậy Application không cần tham chiếu Infrastructure.
- **Domain** không phụ thuộc ba project kia, cũng không phụ thuộc SQL, HTTP, Redis, SMTP hay SDK nhà cung cấp.
- Api tham chiếu Infrastructure chỉ để đăng ký DI. Endpoint, Hub, gRPC handler gọi Application, không gọi thẳng SQL hay SDK.
- Không project nào của service này tham chiếu code cài đặt của service khác.
- **Adapter nhận vào** (HTTP, gRPC, SignalR) nằm ở Api, chuyển dữ liệu sang kiểu của Application. **Adapter gọi ra** (gRPC, SQL, Redis, SMTP, LiveKit) nằm ở Infrastructure.
- Kiểu của framework hay nhà cung cấp (`HttpContext`, message Protobuf, model EF) không được vào Domain hay hợp đồng Application.
- Adapter phát SignalR dùng [`IHubContext`](https://learn.microsoft.com/en-us/aspnet/core/signalr/hubcontext?view=aspnetcore-10.0) của Hub (thuộc Api) thì đặt ở Api, cài interface của Application; không để Infrastructure tham chiếu ngược Api.
- Worker và Hub chạy cùng tiến trình Api (D12, D13), nhưng logic nghiệp vụ vẫn ở Application.

Ví dụ với Channels:

| Project | Thư mục `Channels/` chứa |
|---|---|
| Api | Endpoint, chuyển đổi dữ liệu vào ra |
| Application | Ca sử dụng, kiểu kết quả, interface cần dùng |
| Domain | Trạng thái và quy tắc (nếu có model riêng) |
| Infrastructure | Đọc ghi dữ liệu |

Tham khảo [Clean Architecture](https://learn.microsoft.com/en-us/dotnet/architecture/modern-web-apps-azure/common-web-application-architectures#clean-architecture). Lưu ý: tham chiếu bắc cầu có thể cho dùng kiểu từ project gián tiếp ([MSBuild](https://learn.microsoft.com/en-us/dotnet/core/project-sdk/msbuild-props#disabletransitiveprojectreferences)); graph project không thay được review.

Migration: chạy như bước riêng ([D48](database.md#v1-migration-execution)) bằng một công cụ chung ([D50](database.md#v1-migration-runner)).

<a id="s1-03-sample-service"></a>

### S1-03 — Service mẫu `/health` sau gateway

Service mẫu chứng minh cách đóng gói một tiến trình .NET độc lập, chia project và định tuyến từ Nginx trước khi tách các service nghiệp vụ. `Sample` là khung thử hạ tầng cho [S1-03](../project/tasks/step-1.md), nằm ngoài bốn service nghiệp vụ của v1.

**Trạng thái:** đã triển khai, kiểm thử và vào main qua [PR #35](https://github.com/Chyeonma/scdc/pull/35); nền kiểm chứng kế thừa commit gateway S1-02 `d325070`, [10 ca gateway và 77 test frontend đạt](../records/verification/gateway/s1-03-2026-11-13.md).

| Project | Trách nhiệm và tham chiếu |
|---|---|
| [SCDC.Sample.Api](../../services/Sample/SCDC.Sample.Api/SCDC.Sample.Api.csproj) | Khởi động và endpoint `/health`; gọi Application, dùng Infrastructure để đăng ký DI |
| [SCDC.Sample.Application](../../services/Sample/SCDC.Sample.Application/SCDC.Sample.Application.csproj) | `ReadServiceHealth`, response và interface `IHealthProbe`; tham chiếu Domain |
| [SCDC.Sample.Domain](../../services/Sample/SCDC.Sample.Domain/SCDC.Sample.Domain.csproj) | Snapshot sức khỏe thuần .NET; không có tham chiếu project khác |
| [SCDC.Sample.Infrastructure](../../services/Sample/SCDC.Sample.Infrastructure/SCDC.Sample.Infrastructure.csproj) | Probe liveness của tiến trình, thời gian UTC và đăng ký DI; tham chiếu Application và Domain |

Các project đặt trong `services/Sample/`, chia code theo chức năng `Health/` và bật `DisableTransitiveProjectReferences`. Service mẫu không tham chiếu module, BuildingBlocks hay Contracts của monolith. Từ S1-06, Api tham chiếu thêm `Shared.Core`; [Dockerfile](../../services/Sample/SCDC.Sample.Api/Dockerfile) dùng context `services`, chỉ copy `Sample/` và `Shared/`, restore và publish riêng project Api.

#### HTTP và định tuyến

`GET /health` của service trả HTTP 200 và JSON, có `Cache-Control: no-store`. Ví dụ response:

```json
{
  "service": "sample-service",
  "status": "healthy",
  "checkedAt": "2026-11-13T00:00:00Z"
}
```

`checkedAt` được tạo theo giờ UTC tại lần gọi. Probe hiện kiểm tra liveness của tiến trình mẫu; nó không dùng database hay kết nối tới monolith. Endpoint cần xác thực của S1-06 là `GET /sample/protected`.

| Địa chỉ qua gateway | Bên trả kết quả |
|---|---|
| `/health` | Service mẫu `sample-service:8080/health` |
| `/healthz` | Nginx trả `healthy` cho chính gateway |
| `/api/v1/health` | Monolith trả trạng thái các module hiện có |

[Nginx](../../clients/WebClient/nginx.conf) định tuyến **đúng `/health`** tới service mẫu và dùng cùng cơ chế resolver của S1-02. Service mẫu chỉ mở cổng 8080 trong mạng Compose, không publish cổng riêng ra máy host. Khi service mẫu dừng, gateway trả lỗi upstream cho `/health`; giao diện và monolith có đường định tuyến riêng.

#### Chạy và kiểm chứng

[Compose phát triển](../../compose.yaml) bật service mẫu bằng `make setup SAMPLE=1` hoặc `make up SAMPLE=1` với image đã build, sau khi chuẩn bị môi trường theo [hướng dẫn phát triển](../guides/development.md#setup). Thêm `ENGINE=docker` nếu dùng Docker. Thử `curl --fail http://localhost:3000/health` để gọi qua Nginx.

Build riêng mà không cần dựng monolith:

```bash
dotnet build services/Sample/SCDC.Sample.Api/SCDC.Sample.Api.csproj --configuration Release
```

Bộ [kiểm thử gateway](../../clients/WebClient/e2e/gateway.spec.js) thêm các ca nhận diện JSON của service mẫu, monolith dừng và service mẫu đổi IP; các ca S1-02 tiếp tục chạy trong cùng [stack thử riêng](../../tests/compose/compose.gateway-test.yaml). Cách cài dependency và chạy `python3 scripts/test_gateway.py --engine podman` xem [hướng dẫn gateway](../guides/development.md#gateway). Việc đã có test không thay cho kết quả chạy ghi trong hồ sơ kiểm thử.

<a id="v1-shared-code"></a>

### D42 — Được phép có thư viện kỹ thuật dùng chung

**Quyết định:** cho phép thư viện kỹ thuật nhỏ dùng chung giữa các service khi có nhu cầu thật (ví dụ kiểu kết quả, cấu hình telemetry).

**Lý do:** giảm code lặp và sai khác cho nhóm ba người, bốn service cùng .NET. **Đổi lại:** sửa thư viện phải kiểm tra các service dùng nó.

- Thư viện **không** chứa nghiệp vụ, model nghiệp vụ, model lưu trữ, quy tắc quyền hay transaction của service.
- Không tạo transaction giữa service, không thay gRPC.
- Biên dịch cùng ứng dụng; không thêm service hay tiến trình.
- `Result` và quy tắc văn bản đã ở `SCDC.Shared.Core`; namespace cũ `SCDC.BuildingBlocks.Application.*` được giữ để tương thích. Hạ tầng đã chuyển về từng owner theo [bảng phân loại](#building-blocks-classification); project và thư mục BuildingBlocks cũ đã bỏ. [Contracts](../../services/SCDC.Contracts) chứa DTO/interface công khai và không chứa transaction hay implementation.

Không áp cho thư viện bên thứ ba, hợp đồng Protobuf, mã sinh hay tiện ích test. Tham khảo [Microsoft](https://learn.microsoft.com/en-us/dotnet/architecture/microservices/multi-container-microservice-net-applications/integration-event-based-microservice-communications#integration-events).

<a id="v1-shared-library-distribution"></a>

### D44 — Dùng ProjectReference cho thư viện chung

**Quyết định:** service tham chiếu thư viện kỹ thuật chung bằng `ProjectReference` trong cùng repository, không đóng gói NuGet.

**Lý do:** không cần bước đóng gói và phát hành package. **Đổi lại:** sửa thư viện ảnh hưởng mọi service được build lại từ commit đó. Bản đã triển khai không đổi cho tới lần cập nhật. Có thể chuyển sang NuGet nếu sau này cần quản lý phiên bản riêng. Tham khảo [ProjectReference](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-reference-add), [NuGet](https://learn.microsoft.com/en-us/nuget/consume-packages/package-references-in-project-files).

<a id="v1-shared-library-layout"></a>

### D45 — Một thư viện chung: SCDC.Shared.Core

S1-06 đã tạo [project Core](../../services/Shared/SCDC.Shared.Core/SCDC.Shared.Core.csproj) với `JwtTrustOptions` và `TrustedRsaKey`: cấu hình issuer, audience, tập key ID tin cậy và bộ đọc SPKI/RSA thuần .NET. Core không có package, framework hay project reference. Adapter `JwtBearer` nằm ở Identity và Sample.Api; SDK telemetry cũng ở từng Api. Kết quả xem [hồ sơ S1-06](../records/verification/authentication/s1-06-2026-11-14.md).

**Quyết định:** ban đầu chỉ có `services/Shared/SCDC.Shared.Core/SCDC.Shared.Core.csproj`, chứa kiểu kỹ thuật thuần .NET như `Result`, `Result<T>`, `Error`.

- Core không phụ thuộc database, ASP.NET hay SDK nhà cung cấp; không tham chiếu code của service.
- Mã lỗi và quy tắc nghiệp vụ vẫn ở service. Domain chỉ tham chiếu Core khi thật cần; không bắt mọi project tham chiếu Core.
- Cấu hình và adapter cần framework (ví dụ telemetry) giữ trong Api hoặc Infrastructure của từng service. Chưa có thư viện Hosting chung.
- Transaction và outbox Community nằm trong [Infrastructure của owner](../../services/Community/SCDC.Community.Infrastructure), không đưa sang Core. Application điều phối ca sử dụng qua các port theo owner; implementation gắn SQL tiếp tục ở Infrastructure. Quy tắc chung không nhận connection hoặc transaction từ provider.

**Lý do:** bắt đầu với kiểu kết quả đã cần dùng chung; ít project. **Đổi lại:** có thể lặp một số cấu hình tích hợp giữa service. Phương án thêm `SCDC.Shared.Hosting` không được chọn ban đầu.

<a id="building-blocks-classification"></a>

### Phân loại mã BuildingBlocks cũ

Project BuildingBlocks đã bỏ khi tách host Messaging. Các thư mục cũ
`services/SCDC.BuildingBlocks` và `services/Modules` đã được dọn; mã đang dùng
nằm trong các owner, Core và Contracts dưới đây. Namespace cũ trên các kiểu
Core được giữ để tương thích, không phải tham chiếu tới project đã bỏ.

| Phần trước đây | Nơi sở hữu hiện tại |
|---|---|
| Connection/pool, lỗi PostgreSQL | [Messaging.Infrastructure](../../services/Messaging/SCDC.Messaging.Infrastructure) |
| Ghi Identity/Community fence | [Authentication của Messaging](../../services/Messaging/SCDC.Messaging.Infrastructure/Authentication); mỗi adapter cố định owner Messaging |
| Redis reader và gRPC/mTLS | [Authentication](../../services/Messaging/SCDC.Messaging.Infrastructure/Authentication), [Transport](../../services/Messaging/SCDC.Messaging.Infrastructure/Transport) của consumer |
| Work scope và outbox SQL nhiều owner | Bỏ bản legacy; Identity/Community/Messaging dùng transaction và outbox riêng |
| `Result`, `Error`, mô tả module, văn bản | [Shared.Core](../../services/Shared/SCDC.Shared.Core); giữ namespace cũ để tương thích mã gọi |
| DTO/interface công khai | [Contracts](../../services/SCDC.Contracts) và project `.Grpc` của hợp đồng |

Domain/Application không nhận framework/provider. Core không chứa SQL, schema,
fence hay chính sách quyền. Một số adapter giao thức được cài riêng tại consumer;
khi đổi giao thức phải kiểm producer/consumer thật. [Kiểm graph nguồn trên CI](../../scripts/tests/test_service_boundaries.py)
tiếp tục kiểm ranh giới giữa owner và dependency công khai.

<a id="v1-grpc-code-generation"></a>

### D47 — Project hợp đồng gRPC riêng cho mỗi service cung cấp RPC

**Quyết định:** mỗi service cung cấp RPC có một project hợp đồng, sinh mã C# từ file `.proto` ([D46](api-conventions.md#v1-grpc-contract-sources)). Api và Infrastructure dùng `ProjectReference` tới project hợp đồng cần dùng. Mã sinh gồm kiểu message, client và lớp cơ sở cho server; không có nghiệp vụ.

**Lý do:** tách mã hợp đồng khỏi code cài đặt; dùng lại một bộ kiểu C#, không cấu hình sinh mã lặp lại. **Đổi lại:** thêm project và reference. Phương án sinh mã ngay trong từng project dùng (ít project hơn) phải cô lập kiểu ở nhiều nơi để tránh trùng. Tham khảo [gRPC build integration](https://github.com/grpc/grpc/blob/master/src/csharp/BUILD-INTEGRATION.md#sharing-proto-files-between-multiple-projects-in-the-same-vs-solution).

- Tối đa bốn project hợp đồng ban đầu, tạo khi có hợp đồng cần dùng; không tính vào 16 project, không thêm tiến trình.
- Api và Infrastructure chuyển kiểu Protobuf sang kiểu Application. Domain, Application và `SCDC.Shared.Core` không tham chiếu Protobuf hay project hợp đồng.
- Project hợp đồng không tham chiếu code cài đặt, domain model hay database.
- Api và Infrastructure được tham chiếu project hợp đồng của service khác để gọi RPC; vẫn không tham chiếu code cài đặt của service khác.
- `.proto` là nguồn để sửa; C# sinh ra chỉ là sản phẩm build.
- Schema dùng chung qua import phải dùng lại kiểu đã sinh, không biên dịch lại trong nhiều assembly hay tạo vòng tham chiếu.

## Thiết kế v1: worker và Hub

<a id="v1-application-workers"></a>

### D12 — Worker chạy trong tiến trình API của service

**Quyết định:** mỗi service chạy công việc nền trong chính tiến trình API của mình.

| Service | Công việc nền |
|---|---|
| Identity | [Gửi email](../features/accounts/email-links.md#delivery-mô-hình-emaildelivery-và-worker); tiếp tục tiến trình thu hồi phiên và tài khoản |
| Community | Tiếp tục [tiến trình thu hồi quyền](access-revocation.md#v1-revocation-coordinator) và [tạo phòng](../features/community/channels.md#v1-channel-creation-coordination) |
| Messaging | Phát cập nhật từ [outbox](../features/messaging/synchronization.md#contract-9) |
| Media control | Phát trạng thái qua Hub riêng; xử lý [lệnh tới LiveKit và đối chiếu](../features/media/participation-lifecycle.md#provider) sau commit |

**Lý do:** ít thành phần triển khai cho nhóm ba người. **Đổi lại:** worker chung tài nguyên và cùng khởi động lại với API. Logic tách khỏi phần khởi động API để sau này có thể chuyển sang tiến trình riêng ([hosted services](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/host/hosted-services?view=aspnetcore-10.0)). Chưa đo tải.

- Tiến trình, job, outbox lưu bền trong DB của service; bộ nhớ của API không thay dữ liệu phục hồi.
- Không có worker trung tâm đọc cả bốn DB. Tách worker sau này vẫn giữ quyền sở hữu của service.
- Worker gọi gRPC bằng danh tính service qua mTLS ([D20](api-conventions.md#v1-service-authentication)).
- Bộ kiểm soát lease tại node LiveKit thuộc [Media](../features/media/participation-lifecycle.md#admission), không thuộc D12.

<a id="v1-realtime-hosting"></a>

### D13 — Hub chạy cùng API của service

**Quyết định:** Hub chat chạy cùng API Messaging; Hub Media chạy cùng API Media control ([D11](../features/media/participation-lifecycle.md#v1-media-realtime)).

**Lý do:** ít tiến trình; API, worker và Hub phối hợp trong một chỗ (gửi cập nhật qua `IHubContext`, [Microsoft](https://learn.microsoft.com/en-us/aspnet/core/signalr/background-services?view=aspnetcore-10.0)). **Đổi lại:** dùng chung tài nguyên; khởi động lại làm rớt mọi kết nối Hub của service đó.

- Kết nối SignalR sống lâu, tốn bộ nhớ; cần đo tải để biết khi nào tách ([scale](https://learn.microsoft.com/en-us/aspnet/core/signalr/scale?view=aspnetcore-10.0)).
- Tách logic Hub, nghiệp vụ và phát outbox trong code; tách tiến trình sau này phải thiết kế thêm đường phát và phối hợp quyền.
- Mỗi service một bản chạy ([D21](environments.md#v1-service-replicas)), không backplane.
- Chạy chung tiến trình không chứng minh dữ liệu bền, phục hồi hay ngắt kết nối đúng hạn.

## Còn mở

- **Cấu trúc:** Messaging đã tách host/database, chuyển dev và vào main qua PR #64; Media còn các task tích hợp. Tiếp tục tổ chức bộ test theo service và CI/deploy riêng. Graph nguồn Community/Messaging đã được kiểm; chưa chứng minh toàn bộ mục tiêu bốn service v1.
- **D47:** tên và đường dẫn project hợp đồng; công cụ và phiên bản sinh mã; namespace; schema và import; quy tắc tương thích; thứ tự triển khai khi đổi hợp đồng.
- **D12, D13:** số luồng xử lý; cách giành việc và thử lại; giới hạn tài nguyên; URL Hub Media; HA; xác thực Hub; hợp đồng tạo và xóa phòng giữa service.

---

Nguồn: [DEC-130](../records/decisions/README.md#dec-130) (D12), [DEC-131](../records/decisions/README.md#dec-131) (D13), [DEC-157](../records/decisions/README.md#dec-157) (D39), [DEC-158](../records/decisions/README.md#dec-158) (D40), [DEC-159](../records/decisions/README.md#dec-159) (D41), [DEC-160](../records/decisions/README.md#dec-160) (D42), [DEC-161](../records/decisions/README.md#dec-161) (D43), [DEC-162](../records/decisions/README.md#dec-162) (D44), [DEC-163](../records/decisions/README.md#dec-163) (D45), [DEC-165](../records/decisions/README.md#dec-165) (D47). Các phương án đã cân nhắc ghi trong hồ sơ quyết định.
