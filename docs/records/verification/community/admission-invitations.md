# COM-W09/W10 — thông tin server, duyệt tham gia và lời mời

Ngày: 2026-11-30. Nhánh `feat/community-w09-w10`, nền `main@191c2f5`.
Triển khai chờ review/merge; không tự xác nhận review của Sáng.

Commit nền permit: `fc8feae`; backend/migration/test: `7761672`;
WebClient/Gateway/browser: `f48e3b0`. Tài liệu và trạng thái task được commit riêng.

## Phạm vi và kiến trúc

- W09: PATCH metadata/visibility chỉ chủ; PATCH join mode theo quyền riêng;
  join approval trả 202 pending; trạng thái người gửi, hàng chờ người duyệt,
  approve/reject/cancel và gửi lại bằng ID mới. Chuyển riêng tư hủy pending cùng
  commit, giữ thành viên và lời mời hợp lệ; người gửi đọc được `server_private`
  qua endpoint riêng, không nhận metadata riêng tư.
- W10: tạo/list/copy/revoke link, preview/join; mời đích danh private-only,
  inbox HTTP, accept/reject/cancel, hết hạn 7 ngày. WebClient dùng API thật,
  có trạng thái lỗi, tải lại đối soát, phân trang và thử lại yêu cầu tạo bằng
  operation ID/body cũ qua reload.
- Application điều phối ca sử dụng qua port; Infrastructure thực thi SQL,
  permit, khóa, HMAC, envelope và outbox. Các đường tạo tư cách dùng chung
  `MembershipPersistence`; rejoin tạo epoch mới và xóa grant/override cũ.
  Community chỉ ghi database của mình. Membership, lượt, quyết định và outbox
  commit cùng transaction; không gọi RPC khi đang giữ transaction cuối.
- Không triển khai ACC-W09, API chuyển chủ/rời (COM-W11), xóa phòng, writer
  tin phòng, Media, AI hay dịch vụ thông báo trong gói này.

## Ba điểm thiết kế từ E4-06

| Điểm | Kết quả triển khai |
|---|---|
| Q01 — tài khoản đích hợp lệ tới commit | Purpose `CommunityMemberAdmission = 18` thuộc Community; Identity cấp scope account/session của actor và account của đích, yêu cầu đích active + verified. Community kiểm quyền trước khi hỏi Identity, lấy permit trước transaction rồi khóa fence theo thứ tự chuẩn và kiểm lại tới commit. Không mượn DM purpose hoặc đọc DB Identity. |
| Q02 — sao chép lại secret | Token ngẫu nhiên 32 byte, SHA-256 để tra cứu; envelope Data Protection purpose `Community.InviteSecret.v1` + server/invite, key ring Community bền qua restart. Chỉ create/copy trả URL `no-store`; danh sách/outbox không có token. Thiếu/revoke key hoặc envelope hỏng trả 503, không tự thay token. Thu hồi/hết lượt dọn envelope ngay; worker dọn hết hạn theo batch. Browser xóa fragment trước render, chỉ giữ token trong RAM. |
| Q03 — counter không giới hạn | `numeric` nguyên không âm trong PostgreSQL; `useCount` là chuỗi thập phân chính xác trong API. `maxUses` hữu hạn vẫn int32 dương hoặc null. Version link dùng CAS thu hồi, không tăng theo lượt; hạn/lượt được kiểm dưới khóa. Có test vượt 2.147.483.647 mà link vẫn dùng được. |

## Đối chiếu kiểm thử

| Yêu cầu / ca kế hoạch | Bằng chứng trong source |
|---|---|
| AC-COM-03/08/10/29/30/40; TC-COM-02/04/05/20 | `CommunityAdmissionTests`: owner/manager, Unicode/CAS/no-op, hàng chờ duy nhất, quyền trước duyệt, approve/cancel race, reject/cancel/resubmit, chuyển riêng tư/lý do riêng, `joined_elsewhere`, target chưa verified. |
| AC-COM-04/05/09/19/20/31/32/35/41; TC-COM-06/07/08/13/17/21/23/24 | `CommunityInvitationTests`: replay/copy/restart, missing key, last-use/revoke races, không tiêu lượt khi preview/idempotent active join, unlimited counter, inbox/recipient ownership, accept/reject/cancel race, giữ epoch, không hồi sinh invitation cũ, creator mất quyền, outbox fault rollback, hết hạn/cleanup và cursor binding. |
| Q01 và ranh giới owner | `IdentityPermitTests`: scope đích, sai owner/purpose, target inactive/unverified/missing, fence cũ; `CommunityNetworkTests`: approve + direct invitation qua ba host thực, database riêng và gRPC/mTLS. |
| Migration và quyền runtime | `CommunityAdmissionMigrationTests`: đúng thứ tự, replay/checksum, rollback schema + ledger, owner/drain, từ chối dữ liệu legacy custom role; cấp lại runtime grants không khôi phục DELETE lịch sử. |
| UI xuyên Gateway | `communityAdmission.spec.js`: sửa metadata/mode, xin/hủy/gửi lại/duyệt, chuyển riêng tư, tạo link mất response rồi retry sau reload, copy/revoke, tìm recipient thật và inbox accept, mobile invite/login, xóa token URL và đối soát lost join ở lượt cuối. `communityJoin.spec.js` giữ hồi quy direct join và mode đổi giữa lúc xem/bấm. |

## Môi trường và kết quả

Database/backend test riêng `scdc_com_admission_test`, PostgreSQL 18 tại loopback
18549 và Redis thử tại 16398. Browser chạy Chromium từ image Playwright 1.63.0
qua Nginx và ba service/database riêng của `scripts/test_gateway.py`, cổng
15383. Dùng tài khoản `example.test` và khóa tổng hợp; không gửi email thật,
không bật stack phát triển. PostgreSQL backend dùng tmpfs; không suy ra đã
kiểm thử độ bền sau mất điện hay backup.

Build Release toàn solution đạt 0 warning / 0 error. WebClient production build đạt;
frontend chạy thực sự 111/111 test với Node 24 bằng
`node --test --test-isolation=none --experimental-vm-modules clients/WebClient/tests/*.test.js`.
`python3 -m unittest discover -s scripts/tests`: 97/97 đạt.
`python3 scripts/check_docs.py`: các liên kết/tài liệu hiện hành đạt.
Dry-run task parser nhận đúng hai thẻ COM-W09/W10, không gọi Trello.

Browser: **60/60 đạt**, 0 retry/skip, trên stack
`scdc-gateway-20261130142835-122861`; bao gồm cả hồi quy Community cũ.
Ảnh `artifacts/community-w09-w10/invitation-mobile.png` đã xem, không tràn ngang.
Stack Gateway thử đã tự dọn. Script `migrate-admission.sh --check` đạt trên
DB thử đã nâng cấp; job Gateway đã chứng minh nâng mới qua cùng shell runner.

Backend: **596/596 đạt qua bốn nhóm**, gồm Identity 140, Community 277,
Messaging 108 và host/gRPC/ranh giới 71. Ba nhóm owner giữ báo cáo `validated`;
nhóm host chạy riêng `shared-final` sau khi sửa assertion Swagger để nhận thêm
hai prefix Community, đồng thời thêm bốn ca chặn business traffic khi chưa sẵn sàng.
Không đổi code nghiệp vụ giữa các nhóm. Tổng hợp từ TRX tại
`artifacts/community-w09-w10/backend/verification-summary.json`; 0 skip/duplicate.
Ca approve/direct invitation qua gRPC/mTLS thật nằm trong nhóm host đã đạt.
Các lượt chẩn đoán trước có fixture schema cũ, ca chờ trạng thái Redis quá sớm,
và test host bị ngắt; chúng không được tính là lượt kiểm chứng đạt.
Ca Identity restart được sửa để kiểm token cũ sau khi replay lệnh gốc đã chờ
công bố Redis hoàn tất, giữ assertion 401 và nguyên tắc từ chối truy cập.

Lệnh backend cuối: `python3 scripts/test_backend_container.py --engine podman
--image localhost/scdc-backend-test:ci --output artifacts/community-w09-w10/backend/validated`
(sau khi build xong và đặt bốn connection string `_test` cùng Redis/khóa thử).
Artifacts local nằm dưới `artifacts/community-w09-w10/` và `artifacts/gateway/`,
bị Git ignore; không commit token/key/database.

## Vận hành và giới hạn

Sau cutover Community hiện hữu, dừng/drain writer và áp lần lượt
`20261130_com-w09_admission.sql`, `20261130_com-w10_invitations.sql` bằng owner.
`make migrate` chạy job riêng, `make up` chỉ kiểm `--check` rồi mới bật writer;
baseline `schema.sql` không bị sửa. Preview và runner Gateway tự áp trên DB mới.
Legacy link cấp custom role làm migration dừng để review mapping; không tự
chuyển thành quyền khác. Runtime không có DELETE các bảng lịch sử lời mời/yêu cầu.

Giữ volume key ring và khóa cũ. `Modules:Community:Invitations:PublicOrigin`
phải trỏ tới WebClient thật; HTTPS ngoài localhost. Mất key ring không làm link
hash đang lưu tự đổi, nhưng làm mất khả năng copy secret cũ. Môi trường public
và backup vẫn chưa được nghiệm thu.

Người tạo mất quyền được kiểm bằng API; người tạo rời và rejoin dùng fixture
để kiểm hiệu lực/epoch, chưa thay bằng chứng API rời thật của COM-W11. Gói này
ghi outbox Community, không tuyên bố Hub/thông báo/realtime phòng đã triển khai.
ACC-W09 vẫn do người dùng thực hiện. Các giới hạn này không được chuyển thành
trạng thái hoàn tất của các task khác.
