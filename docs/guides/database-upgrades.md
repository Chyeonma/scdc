# Nâng cấp database từ các phiên bản cũ

Dùng khi kiểm tra dữ liệu có từ các bước STEP-2. Với máy mới, dùng [setup](development.md#setup). Với volume hiện tại, đọc [quy trình nâng cấp](../../ops/README.md#khởi-chạy-và-cập-nhật) cùng runbook của [Identity](../../database/postgres/identity/README.md), [Community](../../database/postgres/community/README.md) và [Messaging](../../database/postgres/messaging/README.md) trước khi chạy các lệnh bên dưới. Chỉ thử trên bản sao có đủ khóa và bản sao lưu.

<a id="migration"></a>

<a id="nâng-cấp-db-đã-có-dữ-liệu"></a>

## Nâng cấp DB đã có dữ liệu

Trước khi chạy migration:

1. Dùng connection string riêng cho database cần nâng cấp.
2. Chạy kiểm tra trước, dừng các writer cũ, chuẩn bị kế hoạch rollback ứng dụng (về bản còn tương thích schema).
3. Đọc ledger `community.schema_migrations` (trước S2-03 là `common.schema_migrations`) và [thiết kế migration](../features/community/mechanics.md#schema-migration). Không sửa SQL hay checksum đã áp.

Ví dụ cho database cũ chưa áp 001 đến 004 (dùng `tools/SCDC.DbMigrator`):

```bash
# Tài khoản quản trị của đúng DB cần nâng cấp; không dùng role API.
export ConnectionStrings__Migration='Host=127.0.0.1;Port=5432;Database=scdc_chat;Username=scdc;Password=scdc_dev'
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/001-community-create-view.sql \
  /absolute/path/reviewed-server-map.json
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/002-community-search.sql
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/003-community-roles.sql
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/004-community-channels-access.sql \
  /absolute/path/reviewed-channel-map.json
```

- Các file mapping phải do bạn tạo và review; repo không có sẵn.
- **Server map:** khai báo `visibility` và `joinMode` cho từng ID server.
- **Channel map:** khai báo mọi ID phòng cũ, với `kind` (`text` hoặc `voice`) và `defaultView` (`allow` hoặc `deny`). Không tự suy từ visibility cũ.
- Database không có dữ liệu cũ tương ứng thì bỏ tham số map.
- Bước kiểm tra trước sẽ từ chối nếu mapping thiếu, thừa, trùng hoặc có trạng thái không hỗ trợ. Sửa dữ liệu bằng thay đổi đã review rồi chạy lại; không dùng `schema.sql` để sửa.
- Chỉ triển khai writer mới khi ledger và migration đã hợp lệ.
- Đây không phải quy trình phát hành production đã được duyệt.

<a id="s2-03-upgrade"></a>

**Nâng cấp S2-03 sau khi đã áp 001–004:**

1. Dừng API và worker, giữ PostgreSQL chạy; lưu backup bằng `pg_dump` để có đường khôi phục. Không dùng `schema.sql` trên volume này.
2. Đặt `ConnectionStrings__Migration` bằng tài khoản quản trị của DB cần nâng cấp rồi chạy:

```bash
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/20261120_s2-03_module_databases.sql
```

Migration chuyển outbox theo tiền tố Identity/Community/Messaging, giữ legacy `MessageCreated` tại Messaging, chuyển nguyên bảng audit và ledger, bố trí helper theo owner. Toàn bộ chạy trong một transaction; so sánh đầy đủ các dòng outbox/inbox trước khi bỏ bảng cũ. Event chưa rõ owner sẽ làm rollback. Nếu inbox có dữ liệu, truyền thêm file JSON đã review, ví dụ `{"consumer-name":"messaging"}`; consumer thiếu mapping làm rollback. Chạy lại cùng SQL là no-op; SQL khác checksum bị từ chối.

Volume cũ có thể còn `identity.schema_migrations` với hai cột `id text` và `applied_at timestamptz`. CLI nhận diện cấu trúc này và đổi tên nguyên bảng thành `identity.legacy_schema_migrations` trong cùng transaction, giữ lịch sử và timestamp; ledger mới dùng module/version/checksum. Cấu trúc khác bị từ chối để kiểm tra trước. Script cấp quyền không cho runtime đọc/ghi ledger lưu trữ này. Không sửa SQL/checksum S2-03 đã áp.

Nếu constraint profile cũ dùng `common.utf16_length_identity_legacy(text)`, CLI chuyển nguyên hàm sang Identity, giữ OID và constraint. Các đối tượng khác ngoài phạm vi vẫn làm transaction rollback khi bỏ schema cũ.

3. Cấp role và cập nhật cấu hình. Script hiện hành là bản S2-11: nếu nâng từ nền cũ, tiếp tục áp S2-06, S2-07 và S2-09 bằng CLI trước khi chạy script này; xem [baseline S2-11](#s2-11-upgrade). Với Compose local, nạp lại cấu hình PostgreSQL rồi chạy script cấp quyền:

```bash
docker compose up -d postgres
docker compose exec -T postgres sh /docker-entrypoint-initdb.d/003-module-roles.sh
make build
make up
make check
```

Dùng `podman compose` và `ENGINE=podman` nếu chọn Podman. Script cấp quyền đọc ba biến mật khẩu từ container, chạy lại được và cũng đặt lại mật khẩu theo các biến đó. Nếu kết nối bằng PostgreSQL ngoài Compose, đặt ba biến mật khẩu rồi chạy `psql -X -f database/postgres/module-roles.sql` bằng tài khoản quản trị. API bắt buộc đủ ba connection string; `ConnectionStrings:Database` không còn được dùng. Test thêm `ConnectionStrings:TestDatabase` cho fixture; CLI chỉ đọc `ConnectionStrings:Migration`.

4. Đối chiếu ledger của cả ba schema, số dòng/event ID/trạng thái lease, audit và chạy API nghiệp vụ. [Hồ sơ S2-03](../records/verification/architecture/s2-03-2026-11-20.md) ghi bằng chứng và quyền chéo tạm. Schema mới không tương thích writer cũ; muốn quay về writer cũ phải dừng writer mới và khôi phục backup đã kiểm tra. Không có down migration tự động.

<a id="s2-04-s2-05-upgrade"></a>

**Nâng cấp S2-04 và S2-05:**

Sau S2-03, dừng writer và dùng `ConnectionStrings__Migration` của đúng database cần nâng cấp. Giữ backup đã kiểm tra trước khi đổi schema. Chạy từng migration, không dùng `schema.sql` trên volume có dữ liệu:

```bash
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/20261122_s2-04_drop-community-fk.sql
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/20261122_s2-05_drop-messaging-fk-views.sql
```

S2-04 bỏ 8 FK Community → Identity và 1 FK channel → Messaging space. S2-05 bỏ 16 FK Messaging → Identity, hai view đọc chéo và 7 FK/tables rỗng của Moderation. Hai lệnh chạy độc lập sau S2-03, đổi thứ tự được. Ledger ghi `community/2026112204` và `messaging/2026112205`; chạy lại cùng checksum là no-op.

Nếu `moderation.actions` hoặc `moderation.message_reports` có dữ liệu, S2-05 rollback toàn bộ: giữ bảng, FK, view và ledger để chuẩn bị kế hoạch bảo toàn dữ liệu riêng. Không xóa dữ liệu để ép migration qua. FK khác danh sách đã chốt, đối tượng Moderation lạ hoặc view có phụ thuộc chưa xử lý cũng làm rollback. Các khóa được giữ tới commit để không bỏ sót bản ghi ghi đồng thời.

Schema mới giữ ID, NULL, version, thời điểm, nội dung và trạng thái operation/outbox. Các FK nội bộ, bất biến owner/member và cặp DM vẫn được bảo vệ. Khi Identity không còn account/profile, lịch sử DM dùng placeholder có ID cũ và `availability=unavailable`; actor hoặc peer không được cấp quyền ghi từ placeholder. Community giữ membership/owner ID và trả `user=null` khi không tìm được người dùng.

Với script hiện hành S2-11, tiếp tục nâng S2-06/S2-07/S2-09 trước khi cấp quyền và chạy API theo bước S2-03. Writer cũ còn dùng quyền chéo phải dừng trước khi chuyển sang bộ quyền mới. [Hồ sơ S2-04/S2-05](../records/verification/architecture/s2-04-s2-05-2026-11-22.md) ghi kiểm thử dữ liệu và các ca lỗi. Không có down migration tự động.

Ví dụ server map (`reviewed-server-map.json`):

```json
{
  "01990000-0000-7200-8000-000000000001": {
    "visibility": "private",
    "joinMode": "immediate"
  }
}
```

Ví dụ channel map (`reviewed-channel-map.json`):

```json
{
  "01990000-0000-7200-8000-000000000002": {
    "kind": "text",
    "defaultView": "allow"
  }
}
```

Thay ID và giá trị bằng mapping của DB được nâng cấp; các mẫu không phải dữ liệu dùng chung cho mọi môi trường.

<a id="s2-06-upgrade"></a>

## Nâng cấp S2-06 — Redis xác thực

Cần Python 3 cho `make init`. Lệnh tạo credential Redis tại `$HOME/.local/share/scdc/redis-secrets` (thư mục 0700); đặt `SCDC_REDIS_SECRET_DIR` để chọn nơi khác ngoài repo. File được mount riêng bằng Compose secrets, không đưa mật khẩu vào `.env`, URL hoặc lệnh chạy. Chạy lại giữ nguyên credential. Không xóa hoặc thay credential khi đang chạy; xoay khóa cần đồng bộ ACL, file của ứng dụng và khởi động lại theo kế hoạch.

Trên máy bật SELinux, `make init` dùng `chcon` gán nhãn `container_file_t` cho ba file secret để các container đọc được bind mount. Thư mục host vẫn giữ quyền 0700; không cần tắt SELinux hoặc tắt label của container.

Volume PostgreSQL hiện hữu phải được nâng cấp offline; bootstrap `schema.sql` chỉ dành cho volume mới:

1. Dừng ứng dụng và mọi writer. Nếu chưa có S2-03/04/05, làm theo các hướng dẫn nâng cấp tương ứng trước.
2. Dùng connection migrator/quản trị qua `ConnectionStrings__Migration` và chạy:

   ```bash
   dotnet run --project tools/SCDC.DbMigrator -- database/postgres/migrations/20261123_s2-06_identity_access.sql
   ```

3. Chạy lại `database/postgres/module-roles.sql` theo hướng dẫn cấp ba role để cấp quyền cho bảng/sequence mới. Runtime tiếp tục không có DDL hoặc quyền ledger.
4. `make init`, `make build`, `make up`; dùng cùng `ENGINE=podman` và các tham số env/project nếu môi trường dùng Podman.
5. Chờ `make check`: `/api/v1/health/access` phải 200. Thử đăng nhập, refresh, gửi/nhận DM, thu hồi phiên và khởi động lại.

Migration có ledger/checksum Identity, chạy lại là no-op nếu checksum khớp. Giữ dữ liệu nghiệp vụ; chỉ thêm scope/journal và bootstrap floor cho hai owner. Không có down migration tự động. Giữ schema bổ sung khi quay lại ứng dụng cũ chỉ là khả năng tương thích cấu trúc, chưa thay bằng chứng rollback đã kiểm tra.

Chạy backend local cần Redis thật, ví dụ `Authentication__Sessions__Endpoint=127.0.0.1:6379`, credential username/file tương ứng khi bật ACL. CI dùng Redis riêng không publish ra ngoài runner. Không trỏ fixture vào database phát triển: tên database thử chính phải kết thúc `_test`, user setup cần quyền tạo/xóa database fixture. Các ca Redis access tự dùng database và prefix riêng.

Khi Redis lỗi, HTTP cần đăng nhập trả 503 và Hub ngừng phát; giữ phiên, không tự gửi lại mutation. Lệnh thu hồi đã nhận có thể trả 202 và được worker tiếp tục. Dùng operation ID/GET để đối chiếu, không kết luận rollback chỉ vì request hết thời gian. Sau Redis restart, readiness chỉ mở sau khi rebuild từ PostgreSQL hiện tại, không từ snapshot quyền cũ.

<a id="s2-07-upgrade"></a>

## Nâng cấp S2-07 — Transaction và policy Community

S2-07 cần baseline S2-06. Dừng API/worker và mọi writer, giữ backup đã kiểm tra khôi phục; dùng connection quản trị của đúng database qua `ConnectionStrings__Migration`. Không chạy bootstrap `schema.sql` trên volume có dữ liệu.

```bash
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/20261123_s2-07_community_access.sql
```

Migration ghi ledger `community/2026112307`, tạo ba bảng authority `access_scopes`, `access_changes`, `access_change_acks`, nạp scope membership/lifecycle hiện hữu và floor tương ứng ở Community/Messaging. Receipt authority Community cho phép batch rỗng tại Messaging khi thay đổi chỉ mất quyền quản lý; vẫn phải ghi receipt thật trước ACK. Chạy lại cùng checksum là no-op; checksum khác bị từ chối. Dữ liệu nghiệp vụ giữ nguyên, không có down migration tự động.

Với script hiện hành S2-11, tiếp tục nâng S2-09 rồi chạy `database/postgres/module-roles.sql`; sau đó build/chạy API và WebClient cùng phiên bản. Dùng cùng engine, env và project của stack hiện hữu theo [S2-03](#s2-03-upgrade). Với Podman, thêm `ENGINE=podman` cho Make. Runtime không có quyền xóa scope/journal hoặc sửa/xóa ACK. Quyền chéo tạm được thu hồi theo [S2-11](#s2-11-upgrade).

Mutation role, gán role, tạo/sửa channel và ACL phải gửi `X-SCDC-Membership-Id` lấy từ `myMembership.membershipId` của actor trên server đang hiển thị; khác `membershipId` của thành viên đích trong body. Tạo/join server và GET không cần header này. Thiếu/sai dạng trả 400; membership đã đổi trả 409 và cần tải lại trước lần lưu mới.

Thay đổi role/ACL làm mất quyền có thể trả 202 cùng `operationId`, `phase=fencing` và `statusUrl`. Policy hiện hành chưa đổi; không gửi lại mutation tự động. Dùng GET `/api/v1/servers/{serverId}/access-operations/{operationId}` để đọc tiến trình; actor của operation hoặc chủ server hiện tại phải có phiên và membership đang hoạt động. GET không kích hoạt worker. WebClient giữ tham chiếu trong sessionStorage theo actor/server, kể cả sau reload, và có nút kiểm tra tiến trình.

Worker tiếp tục sau restart, nhận ACK thật từ Community/Messaging rồi xin lại permit của đúng session gốc trước final commit. Nếu actor mất phiên/quyền hoặc expectedVersion không còn đúng, policy dự kiến bị hủy; các floor đã cài vẫn giữ, scope mở lại ở epoch mới. Thử ACK thất lạc, owner lỗi, đăng xuất actor khi pending và recovery trước khi mở traffic mới. Bằng chứng tại [hồ sơ S2-07](../records/verification/architecture/s2-07-2026-11-23.md).

<a id="s2-09-upgrade"></a>

## Nâng cấp S2-09 — Tạo phòng bằng transaction riêng

Baseline là S2-07; không cần chờ S2-08. Volume còn ở S2-06 phải áp dụng S2-07 trước. Dừng API, worker và mọi writer; giữ bản sao dữ liệu đã kiểm tra theo quy trình nâng cấp offline. Không chạy `schema.sql` vào volume có dữ liệu.

```bash
dotnet run --project tools/SCDC.DbMigrator -- \
  database/postgres/migrations/20261124_s2-09_channel_provisioning.sql
```

CLI dùng `ConnectionStrings__Migration` của đúng database, ghi checksum `2026112409` vào ledger Community và Messaging trong cùng transaction. Chạy lại là no-op nếu checksum khớp; hai ledger lệch nhau hoặc checksum khác thì dừng. Migration giữ ID, fingerprint/key/version cũ, timestamp và dữ liệu nghiệp vụ; tiếp nhận phòng chữ cũ thành COMPLETED/READY mà không phát lại sự kiện tạo phòng. DM không nằm trong bảng provision phòng.

Chạy lại `database/postgres/module-roles.sql` để cấp quyền bảng/hàm mới và thu hồi toàn bộ quyền chéo tạm theo [S2-11](#s2-11-upgrade). Runtime không được DELETE hai bảng `channel_provisions`: dấu hủy phải còn sau cleanup. Build và chạy API/WebClient cùng phiên bản; giao diện cũ không có luồng đối chiếu và đổi khóa sau hủy. Không tự rollback về writer tạo phòng cũ hoặc chạy down migration; phải dừng writer và xác minh tương thích dữ liệu trước khi chọn phương án rollback.

Community giữ tên phòng trong PREPARING, không đưa phòng vào list/detail. Adapter provision hiện gọi gRPC/mTLS với deadline 2 giây và chỉ chạy ngoài transaction Community; Messaging tự mở connection/transaction của mình. Sau 5 giây chưa hoàn tất, request/worker tranh chốt CANCELLED; chỉ báo `409 CHANNEL_CREATION_CANCELLED` khi quyết định hủy đã commit. Owner chưa dọn được thì `cleanupPending` vẫn còn và worker tiếp tục. Lease worker 6 giây, hết lease có thể nhận lại sau restart. Worker lấy theo `next_attempt_at`; Confirm/Cancel lỗi có backoff tối đa 30 giây để công việc cũ không chiếm hết lượt của thao tác mới.

Khi POST mất phản hồi hoặc trả `503 OPERATION_OUTCOME_UNKNOWN`, giữ nguyên khóa/nội dung và GET `/api/v1/servers/{serverId}/channel-operations/{clientOperationId}`. GET chỉ đọc trạng thái, không tiếp tục công việc. COMPLETED thì đọc phòng hiện tại; CANCELLED thì thao tác thử lại dùng khóa mới; PREPARING thì tiếp tục đối chiếu. Không suy rằng 404 nghĩa POST chưa tới.

Theo dõi `community.channel_provisions`: `phase` 0/1/2 là PREPARING/COMPLETED/CANCELLED; `delivery_pending` biểu thị Confirm/Cancel chưa được owner xác nhận. Đối chiếu log theo operation ID khi work bị hoãn. Không sửa phase hay xóa dấu hủy thủ công. Confirm chậm có thể được thay bằng `ChannelReadyPermit` hiện tại do Community cấp; Messaging vẫn kiểm floor Identity, membership, ACL, lifecycle và hạn trước commit. Permit kích hoạt space không thay quyền cho từng lần đọc/gửi/đăng ký sau này.

<a id="s2-08-upgrade"></a>

## Chạy S2-08 — Transaction DM riêng

S2-08 dùng các bảng Identity/fence hiện có của S2-06 và không thêm migration. Triển khai cùng baseline Community S2-07/S2-09 theo mục trên khi nâng cấp toàn ứng dụng. API tiếp tục cần ba connection string riêng, Redis và các key ring hiện hành. Script S2-11 thu hồi toàn bộ grant tạm sau khi các writer đã chuyển xong.

Để chạy `dm-mvp` trên Linux/macOS, dùng stack `tests/compose/compose.gateway-test.yaml` riêng, web localhost 15300 và database `scdc_gateway_test`; cấp psql qua PATH và PGHOST/PGPORT/PGDATABASE/PGUSER/PGPASSWORD trỏ đúng database thử. Chọn run mới tối đa 12 ký tự, xuất `DM_WEB_URL` và `DM_MVP_RUN`. Tạo tài khoản/hội thoại bằng `scripts/dm-acceptance/mvp-local.py -Action Setup -Run <run>` rồi `-Action Fixtures`. Setup trên host có thể dùng `DM_MVP_ENGINE=podman` cùng `DM_MVP_PG_CONTAINER=scdc-gateway-<project>-postgres-1` khi không cài psql. Không tái sử dụng/reset run đã có.

Trong `clients/WebClient`, chạy `npm ci` rồi `npx playwright test --project dm-mvp`; Python 3 và psql phải có trong môi trường chạy browser test. Driver chỉ ghi trạng thái vào tài khoản thuộc manifest của run; tin thử được gửi bằng API thật. Windows vẫn dùng PowerShell driver cũ. [Hồ sơ S2-08](../records/verification/architecture/s2-08-2026-11-24.md) ghi cấu hình và kết quả thực tế.

<a id="s2-11-upgrade"></a>

## S2-11 — Thu hẹp quyền database

S2-11 không thêm DDL hoặc phiên bản ledger. Dùng API đã có S2-07 đến S2-10 và database đã áp S2-06/S2-07/S2-09; dừng API và worker trước khi thay quyền trên volume hiện hữu. Volume ở S2-06 phải nâng S2-07/S2-09 trước. Script mới từ chối baseline thiếu bảng hoặc ledger thay vì thu hồi quyền của writer cũ.

Chạy bằng quản trị sau khi đối chiếu bản sao dữ liệu và baseline:

```bash
docker compose exec -T postgres sh /docker-entrypoint-initdb.d/003-module-roles.sh
```

Podman dùng `podman compose`. PostgreSQL ngoài Compose dùng `psql -X -f database/postgres/module-roles.sql` cùng ba biến mật khẩu ở bước S2-03. Script chạy trong một transaction, chạy lại được, thu hồi cả quyền SELECT/UPDATE cột ID và EXECUTE đã cấp chéo. Nó cũng đặt lại mật khẩu theo cấu hình; giữ cùng secret và connection string khi khởi chạy lại.

Chạy bộ backend với ba login runtime thật và kiểm tra SELECT/UPDATE ngoài schema bị từ chối `42501`; kiểm tra cả quyền bảng, cột, sequence và hàm trong catalog. Giữ quyền ledger, journal, fence và receipt theo chính sách owner. Sau đó build/chạy API/WebClient cùng phiên bản và kiểm tra đăng nhập, Community, DM, realtime và thu hồi. [Hồ sơ S2-11](../records/verification/architecture/s2-11-2026-11-25.md) ghi kết quả, phép đo và giới hạn; phần tổng kết/demo STEP-2 thuộc S2-12. [Dev đã nâng cấp ngày 2026-11-25](../records/verification/environment/dev-sync-2026-11-25.md), gồm khôi phục thử backup, áp migration và quyền, kiểm tra dữ liệu cũ và smoke qua gateway.

## Kiểm tra Application độc lập database

Sau `dotnet build SCDC.slnx -c Release`, chạy các unit test quyết định nghiệp vụ:

```bash
dotnet test tests/SCDC.Api.Tests/SCDC.Api.Tests.csproj -c Release --no-build \
  --filter 'FullyQualifiedName~ApplicationTests|FullyQualifiedName~CreateServerUseCaseTests'
```

Nhóm này không dựng PostgreSQL, Redis hay host. Bộ backend đầy đủ và kiểm tra
HTTP/gRPC/realtime vẫn phải chạy khi thay adapter, transaction hoặc transport.
Ranh giới framework của cả ba owner được kiểm bởi
`python3 -m unittest discover -s scripts/tests -p test_service_boundaries.py`.
