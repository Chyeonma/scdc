# Community — Rà quy tắc và đầu vào STEP-4

Hồ sơ này là đầu ra của E4-06: đối chiếu quy tắc thành viên, lời mời và phòng
với code, hợp đồng và bằng chứng hiện có trên `main@7b6824c`, ngày 2026-11-30.
Phạm vi là rà tài liệu và nguồn; không triển khai hoặc nghiệm thu chức năng Community.

**Trạng thái:** đã hoàn thành bản rà và cập nhật đầu vào COM-W09, COM-W10;
chờ Sáng review. Không đóng OQ-003, OQ-004 hoặc các task triển khai.

**Sau bản rà:** nhánh `feat/community-w09-w10` đã triển khai Q01/Q02/Q03 và
các luồng API/UI tương ứng, chờ review/merge theo [hồ sơ kiểm chứng](../verification/community/admission-invitations.md).
Các nhận xét “chưa có” bên dưới là hiện trạng `main@7b6824c` lúc rà, không
phải trạng thái của nhánh triển khai mới. Chưa xác nhận review của Sáng.

## Cách đọc bằng chứng

- Các quyết định hiện hành là nguồn quy tắc; đặc tả tại
  [Community](../../features/community/README.md) là nơi định nghĩa luồng, AC và TC.
- [Controller Community](../../../services/Community/SCDC.Community.Api/Controllers/Community),
  Application, SQL và WebClient cho biết phần đã có code tại revision trên.
  Đọc source test chỉ xác nhận có assertion, không phải kết quả chạy mới.
- [Hồ sơ Community](../verification/community/README.md) giữ kết quả MVP;
  [S3-09/S3-10](../verification/architecture/s3-10-phase-3-2026-11-26.md) và
  [S3-07/S3-08](../verification/architecture/s3-07-s3-08-2026-11-29.md) bổ sung
  bằng chứng host, database, gRPC/mTLS và chuyển dev. Không suy ra toàn bộ luồng
  v1 đã đạt từ kết quả tách service hoặc hồi quy Identity.
- [OpenAPI Community](../../contracts/community.openapi.json) có cả API mục tiêu.
  Runtime Swagger và controller mới là căn cứ endpoint đang được phục vụ.
  GET tiến trình tạo phòng nằm trong
  [Coordination REST](../../contracts/coordination.openapi.json), không phải endpoint thiếu.

## Quy tắc đã chốt và phần triển khai còn thiếu

| Chủ đề và nguồn đã xác nhận | Kết quả đối chiếu hiện tại | Task còn lại |
|---|---|---|
| [Thông tin server](../../features/community/servers.md#com-029): chỉ chủ sửa tên, mô tả, visibility; đổi join mode có quyền riêng (DEC-072; COM-006) | Có tạo, tìm, đọc server; chưa có PATCH metadata hoặc join mode trong ServersController | COM-W09 |
| [Yêu cầu tham gia](../../features/community/memberships.md#com-030): xem, hủy, duyệt, từ chối; gửi lại tạo yêu cầu mới (DEC-073) | MembershipsController chỉ POST join vào ngay; approval hiện trả `409 JOIN_APPROVAL_REQUIRED`, không ghi pending | COM-W09 |
| [Đổi sang riêng tư](../../features/community/servers.md#com-040): hủy pending cùng commit, giữ thành viên và lời mời hợp lệ (DEC-096) | Tạo server riêng tư, ẩn tìm kiếm và chặn join công khai đã có; chưa có chuyển visibility và kết thúc pending qua API | COM-W09 |
| [Link mời](../../features/community/invitations.md#com-032): 1 giờ, 1 ngày, 7 ngày mặc định hoặc không hết hạn; lượt dương hoặc không giới hạn (DEC-075) | Bảng `community.invites` cũ có hash, hạn và lượt; chưa có controller, use case hoặc migration hoàn thiện contract mới | COM-W10 |
| [Mời đích danh](../../features/community/invitations.md#com-031): chỉ server riêng tư; phải nhận mới là thành viên; hạn 7 ngày, có từ chối và hủy (DEC-074, 087) | Chưa có workflow, bảng trạng thái mới hoặc UI nối API. Hộp lời mời HTTP trong hợp đồng không đồng nghĩa đã có dịch vụ thông báo | COM-W10 |
| [Hiệu lực lời mời](../../features/community/invitations.md#com-041): không phụ thuộc người tạo còn ở server hoặc còn quyền (DEC-097) | Chưa có luồng dùng/thu hồi lời mời để kiểm chứng. FK tới thành viên cũ không tự biểu diễn quy tắc này | COM-W10; ca người tạo rời phối hợp COM-W11 |
| [Tham gia lại](../../features/community/memberships.md#com-035): epoch mới, vai trò mặc định, không phục hồi grant cũ (DEC-087) | Join/rejoin hiện có transaction, xóa vai trò/override cũ và outbox. Test rejoin dùng fixture đã rời; không chứng minh API rời hoặc xử lý pending/invitation | COM-W09/W10 dùng chung hành vi; COM-W11 làm rời thật |
| [Chuyển chủ](../../features/community/servers.md#com-033): chuyển ngay cho thành viên hợp lệ, chủ cũ phải chuyển trước khi rời (DEC-076) | Chưa có use case hoặc endpoint chuyển chủ/rời; không phải đầu ra COM-W09/W10 | COM-W11 |
| [Phòng và quyền](../../features/community/channels.md#com-034): metadata, quyền xem và quản lý (DEC-077, 092, 098) | Đã có phòng chữ, ACL, vai trò; tạo phòng dùng journal và transaction riêng của Community/Messaging qua mạng. Chưa có DELETE phòng, tin/realtime phòng hoặc tạo phòng thoại | COM-W01–08, COM-W12/13 theo phạm vi |
| [Nội dung phòng đã xóa](../../system/data-lifecycle.md#deletion) (DEC-105) | Phải giữ online, chưa đặt hạn xóa; giữ ID và dấu chặn. Journal tạo/hủy phòng không thay cho giao thức xóa phòng đang hoạt động | COM-W08; không thêm job purge hoặc mốc 30 ngày |

Các quy tắc trên không cần người dùng quyết định lại hoặc tạo DEC mới.
`joined_elsewhere` có hai kết quả đúng theo từng đối tượng: yêu cầu tham gia
chuyển `approved` và gắn membership đã tạo; lời mời đích danh chuyển `cancelled`.
Không đổi chúng thành cùng một trạng thái chỉ vì dùng chung lý do.

## Đầu vào COM-W09

1. Dùng lại server reader, text policy, CAS và guard quản lý. Metadata và
   visibility chỉ chủ sửa; `manage_join_mode` không cấp quyền sửa metadata.
   Chưa có action sửa server, nên không đánh dấu phần này đã xong từ test tạo/đọc.
2. Bổ sung migration owner cho join request: ID, version, trạng thái, lý do,
   thời điểm, membership kết quả và unique pending theo server/người dùng.
   Dùng ledger/baseline Community hiện tại, không chạy lại SQL monolith.
3. Làm nhánh approval của POST join, GET trạng thái của mình, GET danh sách
   cho người duyệt, approve/reject và cancel theo
   [bảng API](../../features/community/memberships.md#membership-contracts).
   Sender đọc được lý do `server_private` sau khi server đổi riêng tư;
   việc đọc này không được làm lộ phòng, roster hoặc metadata riêng.
4. Tham gia trực tiếp, duyệt và sau đó nhận lời mời phải dùng chung hành vi tạo
   membership. Trạng thái pending, membership và outbox chốt trong transaction
   Community; không JOIN DB Identity hoặc gọi RPC khi giữ transaction.
   Đóng pending `joined_elsewhere` phải được nối cả vào direct join hiện có.
5. Đổi public sang private tranh với approve, cancel và join phải theo thứ tự
   khóa, CAS và commit: chỉ một chuyển trạng thái pending thắng; membership đã
   commit trước được giữ. Kiểm tra tài khoản đích tại commit theo Q01 bên dưới.
6. Nối E4-04 và giao diện quản lý server; giữ form khi lỗi, GET đối chiếu khi
   mất phản hồi, không tự POST lại. Đối chiếu AC-COM-03/08/10/29/30/40,
   TC-COM-02/04/05/20 và hồi quy tìm kiếm/direct join. Các mã được định nghĩa
   tại [truy vết](../../features/community/traceability.md#use-case-coverage).

## Đầu vào COM-W10

1. Hoàn thiện migration lời mời từ schema hiện tại: version, chống trùng,
   trạng thái/hạn của mời đích danh và cơ chế giữ secret theo Q02. Rà mapping
   `default_role_id` cũ; không tự cấp lại vai trò tùy chỉnh hoặc hủy lời mời thật.
2. Làm đầy đủ create/list/copy/revoke link, preview/join, create/list/cancel
   mời đích danh và inbox/accept/reject theo
   [bảng API](../../features/community/invitations.md#invite-contracts).
   POST tạo có `clientOperationId`; retry phải kiểm fingerprint và quyền hiện tại.
3. Dùng hành vi membership chung với COM-W09: link/member invitation, membership,
   lượt dùng, pending liên quan và outbox cập nhật cùng commit Community.
   Người đã là thành viên không tiêu lượt; retry accept không hồi sinh epoch cũ.
4. Preview không giữ chỗ. Kiểm tra hạn, thu hồi, lượt dưới khóa lúc join;
   tranh lượt cuối, rollback và revoke/join chỉ có kết quả hợp lệ. `maxUses`
   có trần kỹ thuật int32 `2147483647` trong OpenAPI/schema hiện tại; xử lý
   tràn số ở chế độ không giới hạn là thiết kế Q03, không phải hạn mức sản phẩm mới.
5. Token dùng fragment và body theo thiết kế; không xuất token vào danh sách,
   log hoặc outbox. Giữ key ring riêng, bền qua restart; thiếu khóa không tự
   sinh link khác. Xóa envelope không phải xóa lịch sử hoặc bỏ dấu chống trùng.
6. UI hiện có các component mẫu, nhưng
   [InviteModal](../../../clients/WebClient/src/components/InviteModal.jsx)
   tự sinh link bằng `Math.random` và
   [ServerSettingsModal](../../../clients/WebClient/src/components/ServerSettingsModal.jsx)
   dùng danh sách giả; không có API lời mời trong
   [client Community](../../../clients/WebClient/src/community/api.js).
   Không coi các component này là E4-04 đã được review hoặc lời mời thật.
7. Kiểm chứng AC-COM-04/05/09/19/20/31/32/35/41,
   TC-COM-06/07/08/13/17/21/23/24, cùng cross-flow approve/link/accept và
   Identity đích mất hiệu lực; hồi quy không lộ dữ liệu riêng tư.

## Câu hỏi kỹ thuật phải xử lý trong task

Không phát hiện câu hỏi chính sách sản phẩm mới chặn bắt đầu COM-W09/W10.
Ba mục dưới phải có thiết kế và kiểm thử trước khi bàn giao nhánh liên quan;
không buộc chờ chúng để làm mọi phần độc lập hoặc hỏi lại hạn/quyền đã chốt.

| Mã | Câu hỏi và căn cứ | Người theo dõi, review | Task và điểm phải giải quyết |
|---|---|---|---|
| Q01 | Làm sao kiểm tài khoản đích đang hoạt động, đã xác minh tới commit khi duyệt/gửi mời? [IdentityPermitIssuer](../../../services/Identity/SCDC.Identity.Infrastructure/Access/IdentityPermitIssuer.cs) chỉ nhận `PeerId` cho DM open/send; [CommunityIdentityAccess](../../../services/Community/SCDC.Community.Infrastructure/Access/CommunityIdentityAccess.cs) hiện chỉ nhận hai scope actor, từ chối peer | Vg; Sáng review hợp đồng | COM-W09 thiết kế permit/fence đích với Identity; COM-W10 dùng cho gửi mời đích danh; COM-W11 dùng khi chuyển chủ. Sửa contract, issuer, adapter và test cùng nhau; không mượn purpose DM, không chỉ kiểm directory một lần rồi coi hợp lệ tới commit |
| Q02 | Thiết kế lấy lại secret link nào được bàn giao? OpenAPI đã có GET copy link và creation retry; prose vẫn gọi envelope Data Protection là đề xuất | Vg; Sáng review | COM-W10 thống nhất hợp đồng và prose trước triển khai: purpose, vị trí/key ring riêng, giữ khóa cũ, restart, thiếu khóa và dọn envelope. Envelope hiện là phương án kỹ thuật được đề xuất, chưa là bằng chứng runtime; thay phương án phải giữ khả năng sao chép đã mô tả trong hợp đồng |
| Q03 | Khi link không giới hạn lượt chạm trần `use_count` int32, giữ API/DB nhất quán thế nào? Schema và contract hiện đều giới hạn int32; chưa có use case chống tràn | Vg; Sáng review | COM-W10 chốt cách biểu diễn/cập nhật counter và kiểm thử biên trước bàn giao; nếu đổi kiểu thì sửa migration và contract cùng lúc. Không tự biến trần counter thành quy tắc “link không giới hạn hết lượt” |

## Phụ thuộc và giới hạn kết luận

- COM-W09/W10 có thể làm phần backend Community dựa trên host/database và
  Identity hiện có. E4-04 là đầu vào giao diện; nghiệm thu nối UI phải chờ
  phần đó được review. COM-W10 phối hợp hành vi membership với COM-W09;
  không sao chép hai writer với quy tắc epoch khác nhau.
- Media và tin/realtime phòng có task và người phụ trách riêng. Chúng không
  chặn thiết kế hoặc kiểm chứng HTTP của join request/lời mời, nhưng bằng chứng
  HTTP không thay cho deadline thu hồi realtime/Media hay nghiệm thu bốn service.
- Giới hạn tần suất bổ sung, giao vận thông báo, môi trường công khai và backup
  không được tự thêm thành điều kiện v1 của hai task này. Giữ phạm vi đã ghi tại
  [câu hỏi v1](../../project/open-questions.md#v1-decisions); inbox HTTP đã có
  trong mục tiêu, dịch vụ thông báo vẫn được theo dõi riêng ở OQ-015.
- OQ-003/OQ-004 còn mở vì thiếu triển khai và bằng chứng. E4-06 chỉ làm rõ đầu
  vào; Sáng chưa xác nhận review trong lần rà này. ACC-W09 do người dùng tự làm;
  lần thay đổi này không thực hiện task Identity đó hoặc phần Media/Messaging.

## Kiểm tra bản tài liệu

- `make docs-check`: 146 trang Markdown hiện hành, 3271 liên kết nội bộ, 0 lỗi.
- `git diff --check`: đạt; mọi anchor `<a id>` có sẵn trong 13 file sửa được giữ nguyên.
- `sync_trello.py --dry-run --only E4-06,COM-W09,COM-W10` với hai file task:
  đọc đúng 3 thẻ, không gọi hoặc ghi Trello. Nội dung thẻ được đồng bộ theo
  workflow hiện hành khi merge vào main; chưa tự chuyển cột hoàn tất.
- Chỉ thay Markdown; không khởi động stack hoặc chạy lại test backend/browser.
  Những kết luận runtime vẫn phải căn cứ hồ sơ và lần nghiệm thu của từng task.

Nguồn: [E4-06](../../project/tasks/step-4-early.md),
[COM-W09/W10](../../project/tasks/step-4.md#com-w09--thông-tin-server-cách-tham-gia-duyệt),
DEC-072 đến 077, DEC-083, DEC-087, DEC-092 đến 098, DEC-105.
