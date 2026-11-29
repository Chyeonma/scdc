# Database Messaging riêng — S3-08

Messaging dùng `scdc_messaging` trên cùng instance `postgres` với database Community;
đăng nhập bằng role `scdc_messaging_service`, lấy mật khẩu từ secret file.
`scdc_chat` giữ schema nguồn lịch sử; sau transfer, role nguồn `scdc_messaging` phải
`NOLOGIN`. Identity/Community không đọc database Messaging; không có FK chéo database.

## Các file

- [schema.sql](schema.sql), [baseline.sql](baseline.sql): catalog Messaging-only và ba checksum migration đã rà tới S2-09.
- [runtime-grants.sql](runtime-grants.sql): quyền trong owner; không DDL, sửa ledger, giảm fence, thay receipt hoặc xóa dấu provision.
- [bootstrap-target.sh](bootstrap-target.sh): tạo đích rỗng với baseline `2026112908`; role đích giữ `NOLOGIN` tới khi transfer khớp.
- [init-source.sh](init-source.sh): chỉ dùng ở entrypoint volume mới, sau schema/seed; copy Messaging seed sang đích rồi khóa role nguồn. Không chạy lại trên volume dev đã dùng.
- [cutover-gate.sh](cutover-gate.sh): đọc metadata nguồn/đích, checksum và trạng thái role; không tự sửa dữ liệu hoặc bật writer.
- [công cụ transfer](../../../tools/SCDC.DbMigrator/MessagingDatabaseTransfer.cs): profile Messaging dùng chung engine đã kiểm chứng với Community; không phụ thuộc implementation service.

## Volume đang có dữ liệu

Giữ image standalone Messaging tương thích để dùng đường lui trước ghi. Sao lưu dữ liệu
và giữ nguyên JWT keys, Redis generation, Messaging HMAC key/cursor keyring. Dừng toàn bộ
writer, gồm API, dispatcher, Identity và Community; dừng cả công cụ quản trị đang kết nối nguồn.
Không chạy `schema.sql` bootstrap gốc hoặc xóa volume để nâng cấp dữ liệu cũ.

Sau khi kiểm tra backup trên bản sao, bật riêng hạ tầng và chuẩn bị đích:

```sh
make init
make build
podman compose -f compose.yaml -f compose.dev.yaml stop web-client identity-service community-service chat-service
podman compose -f compose.yaml -f compose.dev.yaml up -d --no-build postgres identity-postgres auth-redis
podman compose -f compose.yaml -f compose.dev.yaml -f ops/compose/compose.prepare.yaml run --rm --no-deps messaging-database-init
```

Cấp connection quản trị bằng `ConnectionStrings__TransferSource` và
`ConnectionStrings__TransferTarget` trong môi trường tiến trình; không đưa mật khẩu
vào argv. Nguồn là `scdc_chat`, đích là `scdc_messaging` trên cùng instance. Đối chiếu
container/database thực tế trước khi chạy; `--quiesced` xác nhận writer đã dừng.

```sh
dotnet tools/SCDC.DbMigrator/bin/Release/net10.0/SCDC.DbMigrator.dll messaging-transfer \
  --engine podman --source-container scdc-postgres-1 --target-container scdc-postgres-1 \
  --artifact-directory /private/new-messaging-transfer-attempt --quiesced
make preflight
make up
make check
```

Dùng `ENGINE=docker`/`--engine docker` và tên container tương ứng nếu chọn Docker.
Các lệnh Compose trực tiếp phải dùng cùng project/env/overlay như Make khi đã tùy chỉnh.
`make setup` không tự chuyển volume cũ: gate dừng trước khi có thể mở hai writer.

Runner kiểm endpoint, lineage/checksum, role hạn chế, đích rỗng và client đang hoạt động;
khóa role nguồn rồi đối chiếu toàn catalog, từng dòng bằng SHA-256, version/ID và
`last_value/is_called` của mọi sequence. Bao gồm send receipts, reply/likes, tombstone,
fence/receipt, provision, inbox và outbox/lease. Dump, manifest và lỗi SQL nằm trong
thư mục private; chỉ summary không chứa payload được dùng làm artifact công khai.

## Phục hồi

Mỗi lần thử dùng thư mục bằng chứng mới. Chạy lại khi đích đã `ready` không chép đè
dữ liệu mới; restore bị ngắt chỉ tiếp tục trên đích rỗng hoặc bản đã khớp nguồn.

Trước khi đích nhận ghi: giữ mọi writer dừng, chạy lại cùng lệnh transfer thêm
`--rollback-before-writes`. Runner chỉ mở nguồn nếu manifest đích vẫn khớp hoàn toàn,
bao gồm sequence; role đích bị khóa. Sau đó dùng image standalone đã kiểm chứng:

```sh
SCDC_MESSAGING_ROLLBACK_IMAGE=<verified-image-or-digest> make up MESSAGING_ROLLBACK=1
```

Sau bất kỳ thay đổi ở đích: runner từ chối mở lại nguồn. Giữ dữ liệu và sửa tiếp ở đích;
không đổi connection string thủ công để tạo writer nguồn thứ hai. Rollback Community
cũng dùng host Community độc lập, không khôi phục host ghép cũ.

## Kiểm chứng

- [Diễn tập lỗi/phục hồi](../../../scripts/test_messaging_transfer.py) chỉ nhận PostgreSQL có database `_test`.
- [Diễn tập HTTP trước/sau cutover](../../../scripts/test_messaging_cutover.py) dựng stack riêng, giữ cursor, phiên, fingerprint, ID/version/sequence và lịch sử nhóm/DM cũ.
- [Hồ sơ triển khai](../../../docs/records/verification/architecture/s3-07-s3-08-2026-11-29.md) ghi kết quả và trạng thái dev; không suy ra dev đã chuyển chỉ vì cấu hình mặc định đã đổi.
