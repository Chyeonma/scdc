# SCDC — Kế hoạch kiểm thử

Tài liệu này tổng hợp kế hoạch kiểm thử v1 của SCDC: chiến lược theo mức,
cách thiết kế ca, truy vết yêu cầu bắt buộc, điều kiện hoàn tất và UAT.
Đây là kế hoạch để nhóm thực hiện và người chấm đối chiếu; kết quả chạy nằm trong hồ sơ kiểm chứng.

**Trạng thái — 2026-11-30:** bản kế hoạch đã được tổng hợp, chờ nhóm review;
đối chiếu nền `main@191c2f5`. Chưa xác nhận UAT hoặc toàn bộ v1 đã đạt.

<a id="answers"></a>

## Trả lời biểu mẫu

| Nội dung được hỏi | Câu trả lời theo kế hoạch này | Nơi đối chiếu |
|---|---|---|
| Chiến lược kiểm thử theo mức, kim tự tháp | Có: unit/component → tích hợp → E2E; UAT là bước xác nhận nghiệp vụ | [Chiến lược](#strategy) |
| Giá trị biên và phân hoạch tương đương | Có: dữ liệu hợp lệ/không hợp lệ, biên số lượng, độ dài và thời gian | [Thiết kế dữ liệu](#boundaries) |
| Bảng quyết định | Có: kiểm quyền quản lý phòng và hiệu lực link mời | [Bảng quyết định](#decisions) |
| Test case chuyển trạng thái | Có: tài khoản/link, gửi tin, yêu cầu tham gia, lời mời và Media | [Chuyển trạng thái](#states) |
| Ma trận truy vết cho mọi yêu cầu Must | Có trong phạm vi v1 đã chốt: SCP-001–008, 119 AC chức năng/dữ liệu online, cùng gate kiến trúc và chất lượng | [Truy vết](#traceability) |
| Definition of Done và kịch bản UAT | Có: DoD theo gói, điều kiện bàn giao v1 và hành trình người dùng trên staging | [DoD](#dod), [UAT](#uat) |

**Tổng số trong kế hoạch v1: 150 mã kịch bản**, gồm **139 mã TC** và
**11 mã smoke test**. UAT dùng lại các kịch bản trong danh sách này, không cộng
trùng khi đổi người chạy hoặc môi trường. Cách đếm và phần ngoài v1 tại [thống kê](#inventory).

**Ai nên thực hiện UAT?** Chọn **“Người dùng nghiệp vụ, trên môi trường staging,
với kịch bản công việc thật.”** Người dùng hoặc đại diện nghiệp vụ được chỉ định
chạy/xác nhận; lập trình viên hỗ trợ, công cụ tự động cung cấp bằng chứng kỹ thuật.
Hai lựa chọn “lập trình viên viết chức năng tự kiểm trên máy mình” và
“chỉ công cụ tự động, không cần người dùng” không đủ để thay UAT.

“Có” ở bảng trên nghĩa là **đã có nội dung trong bản kế hoạch**, không phải
đã chạy đạt hoặc đã được người có thẩm quyền duyệt. Trước lần tổng hợp này,
biên, trạng thái, truy vết từng tính năng và điều kiện nghiệm thu đã nằm rải rác;
kim tự tháp, bảng quyết định và ma trận toàn v1 chưa được trình bày tập trung.

<a id="scope"></a>

## Phạm vi và cơ sở yêu cầu

Nguồn chuẩn là [phạm vi v1](../project/overview.md#scope), quy tắc từng tính năng,
[chất lượng](../system/quality.md) và [điều kiện phát hành](../releases/acceptance.md).
Từ **Must** trong tài liệu này chỉ các nghĩa vụ đã bắt buộc trong phạm vi v1;
repo chưa có bảng MoSCoW gắn nhãn cho từng REQ. Bản kế hoạch không tự đổi ưu tiên
hoặc đưa phần bổ sung chưa chốt vào v1.

- Kiểm thử Identity, Community, Messaging và Media; WebClient, Gateway,
  hợp đồng liên service, database riêng, quyền, đồng thời, lưu bền và vận hành.
- SCP-001–008 là phạm vi cơ sở. Mobile app, thông báo và file (SCP-009–011)
  chờ chốt gói; AI phát hiện nội dung nhạy cảm vẫn là đề xuất riêng.
- Backup/khôi phục từ backup để sau v1. Phần online của vòng đời dữ liệu,
  migration và rollback ứng dụng vẫn bắt buộc. DEC-105 chưa đặt hạn xóa nội dung phòng đã xóa.
- Ca chưa có chức năng hoặc môi trường được ghi **Bị chặn/Chưa chạy**.
  Không dùng “Không áp dụng” để bỏ một nghĩa vụ Must.

<a id="strategy"></a>

## Chiến lược theo mức — kim tự tháp

| Mức | Đối tượng và ví dụ | Môi trường, cách chạy | Vai trò |
|---|---|---|---|
| Đáy: unit/component | Text policy, chuẩn hóa, tính quyền, phân trang, fingerprint, chuyển trạng thái và điều phối Application | Test thuần .NET/Node; thay dependency bằng fake khi kiểm quy tắc thuần | Người phát triển viết; thành viên khác review |
| Giữa: tích hợp | HTTP + DB thật, transaction/rollback/CAS, Redis, worker, gRPC/mTLS, fence, provision và migration | Database/secret thử riêng; test component và test nhiều host được phân biệt trong hồ sơ | Người phụ trách service, kiểm tra chéo |
| Đỉnh: E2E hệ thống | Trình duyệt → Gateway → API → DB/realtime; nhiều người/tab, email, cuộc gọi và thiết bị thật | Build tích hợp xác định, dữ liệu giả; Playwright và thao tác thiết bị/LiveKit thật khi cần | Người kiểm tra chéo với người phụ trách chức năng |
| Nghiệm thu nghiệp vụ: UAT | Người dùng đi hết hành trình thực tế và kết luận có đáp ứng nhu cầu không | Staging với bản candidate, cấu hình gần bản bàn giao, kịch bản tại [UAT](#uat) | Người dùng/đại diện nghiệp vụ được chỉ định; nhóm hỗ trợ |

Ưu tiên nhiều kiểm tra quy tắc nhanh ở đáy, số vừa phải ở tích hợp và ít hành trình
quan trọng ở E2E. Không áp tỷ lệ phần trăm cứng hoặc bắt mọi kiểm tra lên trình duyệt.
UAT dùng bằng chứng từ các mức dưới và cần xác nhận của con người.

Các lỗi về SQL, race, rollback hoặc quyền tới commit phải có test tích hợp thật;
unit test qua không thay bằng chứng đó. Media phải quan sát luồng gửi/nhận thực,
không suy kết quả từ websocket đóng hoặc UI đổi biểu tượng.

**CI:** áp dụng [workflow hiện hành](../../.github/workflows/ci.yml) và
[bộ chọn kiểm tra](../../scripts/ci_plan.py). Markdown chạy kiểm tra tài liệu/script;
backend, frontend và chuyển database chạy khi thay đổi liên quan; thay đổi hợp đồng
chung chọn các bộ kiểm tra tương ứng. Trước bàn giao tích hợp, chạy hồi quy đúng build,
các ca chất lượng và UAT; không coi job bị bỏ qua có chủ đích là một ca đã đạt.

<a id="boundaries"></a>

## Giá trị biên và phân hoạch tương đương

Mỗi dòng dưới là bộ dữ liệu triển khai cho mã TC hiện có, không tạo thêm mã để tăng số lượng.
Đặt tiền điều kiện hợp lệ cho các trường khác, thay một yếu tố mỗi lần; thêm ca kết hợp
Unicode, quyền và đồng thời khi chúng có thể làm thay đổi kết quả.

| Đầu vào và nguồn | Phân hoạch tương đương, mẫu đại diện | Giá trị biên và kỳ vọng | TC |
|---|---|---|---|
| Username — [ACC-008](../features/accounts/registration-verification.md#rules) | ASCII/chữ/số/`_`/`.` hợp lệ; ký tự ngoài tập không hợp lệ; định danh trùng sau chuẩn hóa | Độ dài 2/3/32/33: từ chối/nhận/nhận/từ chối; hai request cùng tên chỉ tạo một tài khoản | TC-ACC-04, 09 |
| Display name — ACC-008 | Chữ/emoji hợp lệ; rỗng, chỉ khoảng trắng/vô hình không hợp lệ; được trùng tên hiển thị | Sau trim: 0/1/64/65 UTF-16; 32 emoji ngoài BMP = 64 | TC-ACC-09, 15 |
| Mật khẩu — [ACC-010](../features/accounts/sessions.md#rules) | Có chữ và số; chỉ chữ; chỉ số; Unicode; khoảng trắng được giữ | 7/8/128/129 UTF-16; kiểm độ dài và thành phần độc lập | TC-ACC-10 |
| Email — ACC-009 | Hợp lệ/sai cấu trúc; đã có/chưa có; khác hoa thường/space; `+tag` và dấu chấm không bị tự gộp | Hai email sau trim/lowercase trùng phải cùng quy tắc; phản hồi khôi phục không lộ tồn tại | TC-ACC-07, 09, 18 |
| Link email và cooldown — [ACC-012](../features/accounts/email-links.md#rules) | Đúng mục đích/sai mục đích; còn hiệu lực/đã dùng/đã thay | Cooldown 59/60/61 giây; hạn 30 phút: trước/đúng/sau hạn; token tại hạn không còn dùng được | TC-ACC-06, 12, 13, 17 |
| Lockout và phiên — ACC-010/011 | Đúng/sai mật khẩu; đang khóa/đã hết khóa; phiên hợp lệ/thu hồi/hết hạn | Sai lần 4/5/6; trước/đúng/sau 15 phút khóa, 15 phút JWT và 30 ngày phiên; ghi clock skew của JWT, refresh không kéo dài phiên | TC-ACC-08, 10, 11, 14 |
| Nội dung tin — [text policy](../features/messaging/text-policy.md#tests) | Văn bản/emoji/nhiều dòng; rỗng/chỉ vô hình; surrogate lỗi/NUL; HTML phải là text | 0/1/1999/2000/2001 UTF-16 sau chuẩn hóa CRLF/CR; 1000 emoji = 2000 nhận, 1001 = 2002 từ chối | TC-TEXT-01–06, TC-DM-21 |
| Tìm người và server | Từ khóa hợp lệ; rỗng; `%`, `_`, dấu tiếng Việt; cursor đúng/sai phạm vi | Người: 1/2/64/65; server: 1/2/100/101; phân trang trước/đúng/sau kích thước trang, không lộ dữ liệu riêng | TC-DM-18, 25; TC-COM-18 |
| Tên server, phòng, vai trò | Unicode có nội dung; trống/vô hình; tên trùng theo khóa chuẩn hóa; server được trùng tên | Server 1/2/100/101; phòng 0/1/100/101; vai trò 0/1/64/65 UTF-16; mô tả/topic 999/1000/1001 | TC-COM-02, 19 |
| Số vai trò | Dưới hạn/tại hạn/quá hạn; @everyone khác vai trò tự tạo | 19/20/21 vai trò tự tạo; hai request tranh chỗ thứ 20 chỉ một thắng | TC-ACL-09 |
| Lời mời | Đúng/sai token; chưa thu hồi/đã thu hồi; thành viên mới/đang là thành viên | Trước/đúng/sau hạn; lượt còn 1/0, hai người tranh lượt cuối; mời đích danh trước/đúng/sau 7 ngày | TC-COM-13, 17, 24 |
| Media — [vòng đời](../features/media/participation-lifecycle.md#acceptance) | Đủ quyền/thiếu quyền; một/hai thiết bị; còn chỗ/đầy | Phòng 9/10/11 người; toàn hệ thống 19/20/21; chia sẻ 1/2/3; reconnect 29/30/31 giây theo deadline server | TC-MEDIA-04–08, 13 |
| Retention — [vòng đời dữ liệu](../system/data-lifecycle.md#inventory) | Bản ghi đang dùng/đã terminal, đã/thiếu ACK; thời gian nguồn UTC | Trước/đúng/sau mốc chính sách; không dọn chuỗi refresh đang dùng, fence, receipt cần giữ hoặc phòng đã xóa | TC-DATA-02, 04, 05, 14 |

Kỳ vọng lấy từ quy tắc được dẫn, không tự đặt ngưỡng mới. Các lần chạy tham số
phải lưu giá trị cụ thể; một dòng bộ dữ liệu không được ghi Đạt khi còn giá trị chưa chạy.

<a id="decisions"></a>

## Bảng quyết định

### Quản lý một phòng đã có

Áp dụng sau điều kiện nền: tài khoản hoạt động/đã xác minh, phiên và membership
hợp lệ, server/phòng đang hoạt động. Kiểm sửa/xóa metadata; ACL dùng quyền
`manage_channel_access` tương ứng. Quy tắc chuẩn tại
[DEC-098 và ACL](../features/community/access-control.md#view-permissions).
`—` nghĩa là điều kiện không làm thay đổi kết quả ở hàng đó.

| Chủ server | Có quyền quản lý thao tác | Xem được phòng | Kết quả | TC đối chiếu |
|---|---|---|---|---|
| Có | — | Có, theo quyền chủ | Cho phép nếu dữ liệu/version hợp lệ | TC-ACL-05, 08 |
| Không | Có | Có | Cho phép nếu dữ liệu/version hợp lệ | TC-ACL-08, 10 |
| Không | Có | Không | 404, không lộ phòng hoặc cho quản lý | TC-ACL-12 |
| Không | Không | Có | Từ chối vì thiếu quyền quản lý | TC-ACL-08 |
| Không | Không | Không | 404, không lộ phòng | TC-ACL-08, 12 |

Thêm các tổ hợp vai trò allow/deny và ngoại lệ cá nhân theo TC-ACL-02–05:
deny vai trò thắng allow vai trò; ngoại lệ cá nhân áp sau; chủ không vượt điều kiện nền.

### Tham gia qua link mời

Người gọi đã đủ điều kiện tài khoản/phiên. “Link dùng được” gồm đúng token,
server hoạt động, chưa hết hạn, chưa thu hồi và còn lượt; kiểm tra lại dưới khóa.
Nguồn: [link mời](../features/community/invitations.md#invite-link-mời-hiệu-lực-và-secret).

| Link dùng được | Đã là thành viên hoạt động | Server chờ duyệt | Kết quả membership | Lượt dùng | TC |
|---|---|---|---|---|---|
| Không | — | — | Không cấp membership mới qua link; không phục hồi epoch cũ | Không tăng | TC-COM-06, 13 |
| Có | Có | — | Trả membership hiện tại, không tạo thêm | Không tăng | TC-COM-13 |
| Có | Không | Không | Tạo/rejoin bằng epoch mới, vai trò mặc định | Tăng đúng một | TC-COM-06, 16 |
| Có | Không | Có | Vào ngay qua link; kết thúc pending `joined_elsewhere` | Tăng đúng một | TC-COM-06, 24 |

Chạy thêm biến thể người tạo còn/rời server hoặc mất quyền: hiệu lực link không
tự thay đổi (TC-COM-21). Hai người cùng tranh lượt cuối, hoặc revoke tranh join,
phải kiểm cả hai thứ tự commit; rollback không tiêu lượt.

<a id="states"></a>

## Test case chuyển trạng thái

| Đối tượng, trạng thái trước | Sự kiện | Trạng thái/kết quả sau | Ca bị cấm hoặc tranh chấp phải thử | TC |
|---|---|---|---|---|
| Tài khoản chưa xác minh | Dùng link xác minh hợp lệ | Đã xác minh; cần đăng nhập để có phiên ứng dụng | Link hết hạn/đã dùng không đổi trạng thái; reset không tự xác minh | TC-ACC-02, 03, 06, 13 |
| Link email còn hiệu lực | Dùng một lần hoặc phát hành link mới cùng loại | Đã dùng hoặc bị thay; không dùng lại được | Dùng/gửi lại đồng thời; token sai mục đích; mật khẩu sai quy tắc không tiêu token reset | TC-ACC-12, 13, 17, 18 |
| Phiên đang hoạt động | Logout/thu hồi/đổi hoặc reset mật khẩu | Phiên tương ứng bị thu hồi | Refresh/response trễ không phục hồi phiên; mở khóa tài khoản không hồi sinh token cũ | TC-ACC-08, 14; TC-DATA-01 |
| Tin đang gửi, kết quả chưa rõ | Timeout rồi người dùng bấm Thử lại | Đối chiếu/gửi lại cùng khóa và nội dung; chỉ một tin | Không tự POST lại sau refresh; cùng khóa khác nội dung phải xung đột | TC-DM-05–08, 23 |
| Tin đã lưu, version n | Sửa hoặc xóa | Version mới, hoặc tombstone `content=null` | CAS cũ không ghi đè; retry gửi ban đầu không phục hồi bản cũ | TC-DM-08–11 |
| Join request pending | Approve/reject/cancel/private switch | Approved/rejected/cancelled; approved gắn membership | Chỉ một chuyển trạng thái thắng; rejected/cancelled muốn xin lại phải tạo ID mới | TC-COM-04, 05, 20 |
| Member invitation pending | Accept/reject/cancel/hết hạn | Accepted/rejected/cancelled/expired | Không mở lại terminal; accept lặp không đưa người đã rời vào lại; joined_elsewhere là cancelled | TC-COM-08, 17, 21 |
| Membership active | Rời rồi tham gia lại | Left → active với membershipId mới | Grant, override, event và request epoch cũ không tác động epoch mới; owner phải chuyển chủ trước rời | TC-COM-14, 16, 22 |
| Channel provision preparing | Đủ dữ liệu/quyền hoặc hết deadline | Completed hoặc cancelled, quyết định terminal bất biến | Cancel trước Prepare; ACK muộn; restart; không công bố phòng từ kết quả một phần | TC-S2-02-16–22 |
| Cuộc gọi ringing | Accept/reject/cancel/hết hạn 30 giây | Đúng một kết quả cuối; chỉ accept hợp lệ mới vào gọi | Hai thiết bị nhận; accept đến sau cancel/hết hạn không bắt đầu cuộc gọi | TC-MEDIA-01, 09, 11 |
| Media connected | Mất mạng/thu hồi quyền/nguồn dừng | Reconnecting, hoặc leaving/ended theo sự kiện | Quá 30 giây không dùng lượt cũ; thu hồi dừng cả gửi/nhận ≤5 giây; không trả chỗ trước bằng chứng đã dừng | TC-MEDIA-07, 08, 14, 17, 18 |

Tên trạng thái chính xác trong API theo hợp đồng owner. Bảng trên nối các chuyển
trạng thái với ca cần chạy, không thay thế giao thức, kiểu dữ liệu hoặc kết quả runtime.

<a id="traceability"></a>

## Ma trận truy vết yêu cầu Must

Mỗi yêu cầu trong phạm vi cần đường nối **REQ/SCP → AC → TC → lần chạy → lỗi/kết quả**.
Ma trận dưới mới xác nhận có ca được lập kế hoạch, không xác nhận đã đạt.

| Phạm vi bắt buộc | REQ tương ứng | Tiêu chí và ca kiểm thử | Bằng chứng phải tổng hợp |
|---|---|---|---|
| SCP-001 Web | REQ-003 | TC-DM-19, 22; các hành trình RLS-SM-02–09 trên ma trận trình duyệt đã chốt | OS/browser/thiết bị, build, bàn phím/bộ gõ/focus và kết quả |
| SCP-002 Tài khoản | REQ-010 và điều kiện dùng ứng dụng | AC-ACC-01–22; TC-ACC-01–19, TC-DATA-01, 04, 06, 13, 14 | API + UI + email thật + phiên/thu hồi, [ACC-W09](../project/tasks/step-4.md#acc-w09--hồi-quy-và-nghiệm-thu-identity-trên-hệ-thống-tích-hợp) |
| SCP-003 Community | REQ-001, 002 | AC-COM và TC-COM liên quan server, membership, lời mời, phòng | API/UI/DB, CAS, request và invitation tranh chấp |
| SCP-004 Phân quyền | REQ-002 | AC-COM-06/11/16/17/21/25–28/36/42; TC-ACL-01–12, TC-S2-02-01–15 | HTTP, Hub, permit/fence, epoch và phép đo thu hồi |
| SCP-005 Nhắn tin | REQ-004, 005 | AC-DM-01–21; AC-COM tin phòng; TC-DM-01–26, TC-TEXT-01–06, TC-COM-09/10/12/25 | Commit, lịch sử, realtime, resend/CAS và không lộ dữ liệu |
| SCP-006 Thoại | REQ-007, 008 | AC-MEDIA và TC-MEDIA liên quan gọi/phòng, quota, reconnect, thu hồi | Luồng LiveKit thật; người gửi và người nhận; không chỉ metadata |
| SCP-007 Camera/chia sẻ | REQ-009 | AC-MEDIA-03–05/08/12/17/18/21/24; TC-MEDIA-03/04/12/13/16/19 | Track/thiết bị/quyền thật, giới hạn 2 màn hình, không âm thanh màn hình |
| SCP-008 Phát hành | REQ-010, 012 | TC-S2-02-01–22, TC-DATA online; RLS-SM-01–10/12; RLS-GATE-01–10 | Bốn service build/database riêng, mTLS, migration/rollback, giám sát, vận hành và UAT |
| Chất lượng v1 | DEC-082/083/085/099 | TC-DM-03/16/26, TC-ACL-07/11, TC-MEDIA-06–10/14; RLS-GATE-04 | Kịch bản [đo chất lượng](#measurements), số mẫu, p95/tỷ lệ lỗi, thu hồi |

REQ-011 (thời gian), REQ-013 (dự toán) được theo dõi trong
[kế hoạch dự án](../project/planning.md), không biến thành kết quả test chức năng.
REQ-014–016 chưa chốt đợt bàn giao. REQ-006 đã loại, không tái sử dụng mã.

### Truy vết chi tiết 119 tiêu chí v1

Bao gồm 22 AC-ACC, 21 AC-DM, 42 AC-COM, 24 AC-MEDIA và 10 AC-DATA online
(01–09, phần log/audit của 14). Các AC-DATA khôi phục 10–13/15/16 ở ngoài v1;
AC-MEDIA-23 chỉ chạy nhánh restart và chặn node cũ, không nghiệm thu backup.
TC-DATA-13/14 được bổ sung trong lần lập kế hoạch này để có ca rõ ràng cho
AC-DATA-01 và thời hạn log/audit của AC-DATA-14.

Mức kiểm thử trong bảng là mức **cần có** khi chạy, không phải xác nhận code test
hiện tại đã đủ. Bảng liệt kê tiêu chí theo nhóm và mã gốc để rà được từng Must.

#### AC-ACC

| Must / tiêu chí gốc | TC được lập kế hoạch | Mức và bằng chứng cần có |
|---|---|---|
| [AC-ACC-01](../features/accounts/registration-verification.md#acceptance) | [TC-ACC-01](../features/accounts/registration-verification.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-02](../features/accounts/sessions.md#acceptance) | [TC-ACC-01](../features/accounts/registration-verification.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-03](../features/accounts/profile.md#acceptance) | [TC-ACC-05](../features/accounts/profile.md#acceptance), [TC-DM-01](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + UI/email thật |
| [AC-ACC-04](../features/accounts/sessions.md#acceptance) | [TC-ACC-08](../features/accounts/sessions.md#acceptance), [TC-DM-12](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + UI/email thật |
| [AC-ACC-05](../features/accounts/registration-verification.md#acceptance) | [TC-ACC-02](../features/accounts/account-state.md#acceptance), [TC-DM-03](../features/messaging/direct-messaging.md#tests), [TC-DM-14](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + UI/email thật |
| [AC-ACC-06](../features/accounts/password-recovery.md#acceptance) | [TC-ACC-06](../features/accounts/email-links.md#acceptance), [TC-ACC-13](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-07](../features/accounts/account-state.md#acceptance) | [TC-ACC-02](../features/accounts/account-state.md#acceptance), [TC-DM-14](../features/messaging/direct-messaging.md#tests), [TC-COM-12](../features/messaging/channel-messaging.md#tc-com-12) | Unit + API/DB + UI/email thật |
| [AC-ACC-08](../features/accounts/profile.md#acceptance) | [TC-ACC-05](../features/accounts/profile.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-09](../features/accounts/registration-verification.md#acceptance) | [TC-ACC-04](../features/accounts/registration-verification.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-10](../features/accounts/password-recovery.md#acceptance) | [TC-ACC-03](../features/accounts/password-recovery.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-11](../features/accounts/registration-verification.md#acceptance) | [TC-ACC-09](../features/accounts/registration-verification.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-12](../features/accounts/sessions.md#acceptance) | [TC-ACC-10](../features/accounts/sessions.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-13](../features/accounts/sessions.md#acceptance) | [TC-ACC-11](../features/accounts/sessions.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-14](../features/accounts/email-links.md#acceptance) | [TC-ACC-12](../features/accounts/email-links.md#acceptance), [TC-ACC-17](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-15](../features/accounts/email-links.md#acceptance) | [TC-ACC-13](../features/accounts/email-links.md#acceptance), [TC-ACC-17](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-16](../features/accounts/sessions.md#acceptance) | [TC-ACC-08](../features/accounts/sessions.md#acceptance), [TC-ACC-14](../features/accounts/sessions.md#acceptance), [TC-DM-26](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + UI/email thật |
| [AC-ACC-17](../features/accounts/profile.md#acceptance) | [TC-ACC-15](../features/accounts/profile.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-18](../features/accounts/password-recovery.md#acceptance) | [TC-ACC-15](../features/accounts/profile.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-19](../features/accounts/email-links.md#acceptance) | [TC-ACC-16](../features/accounts/email-links.md#acceptance), [TC-ACC-18](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-20](../features/accounts/email-links.md#acceptance) | [TC-ACC-17](../features/accounts/email-links.md#acceptance), [TC-ACC-18](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-21](../features/accounts/email-links.md#acceptance) | [TC-ACC-07](../features/accounts/email-links.md#acceptance), [TC-ACC-18](../features/accounts/email-links.md#acceptance) | Unit + API/DB + UI/email thật |
| [AC-ACC-22](../features/accounts/password-recovery.md#acceptance) | [TC-ACC-19](../features/accounts/password-recovery.md#acceptance) | Unit + API/DB + UI/email thật |

#### AC-DM

| Must / tiêu chí gốc | TC được lập kế hoạch | Mức và bằng chứng cần có |
|---|---|---|
| [AC-DM-01](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-01](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-02](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-03](../features/messaging/direct-messaging.md#tests), [TC-DM-16](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-03](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-03](../features/messaging/direct-messaging.md#tests), [TC-DM-15](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-04](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-09](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-05](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-10](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-06](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-05](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-07](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-04](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-08](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-06](../features/messaging/direct-messaging.md#tests), [TC-DM-07](../features/messaging/direct-messaging.md#tests), [TC-DM-08](../features/messaging/direct-messaging.md#tests), [TC-DM-23](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-09](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-14](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-10](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-08](../features/messaging/direct-messaging.md#tests), [TC-DM-09](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-11](../features/messaging/direct-messaging.md#acceptance) | [TC-TEXT-01](../features/messaging/text-policy.md#tests), [TC-TEXT-02](../features/messaging/text-policy.md#tests), [TC-TEXT-03](../features/messaging/text-policy.md#tests), [TC-TEXT-04](../features/messaging/text-policy.md#tests), [TC-TEXT-05](../features/messaging/text-policy.md#tests), [TC-TEXT-06](../features/messaging/text-policy.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-12](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-12](../features/messaging/direct-messaging.md#tests), [TC-DM-13](../features/messaging/direct-messaging.md#tests), [TC-DM-26](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-13](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-02](../features/messaging/direct-messaging.md#tests), [TC-DM-24](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-14](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-11](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-15](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-17](../features/messaging/direct-messaging.md#tests), [TC-DM-25](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-16](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-18](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-17](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-19](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-18](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-20](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-19](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-21](../features/messaging/direct-messaging.md#tests), [TC-TEXT-03](../features/messaging/text-policy.md#tests), [TC-TEXT-04](../features/messaging/text-policy.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-20](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-22](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |
| [AC-DM-21](../features/messaging/direct-messaging.md#acceptance) | [TC-DM-23](../features/messaging/direct-messaging.md#tests), [TC-DM-25](../features/messaging/direct-messaging.md#tests), [TC-DM-26](../features/messaging/direct-messaging.md#tests) | Unit + API/DB + Hub/UI |

#### AC-COM

| Must / tiêu chí gốc | TC được lập kế hoạch | Mức và bằng chứng cần có |
|---|---|---|
| [AC-COM-01](../features/community/servers.md#ac-com-01) | [TC-COM-01](../features/community/servers.md#tc-com-01), [TC-COM-18](../features/community/servers.md#tc-com-18) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-02](../features/community/memberships.md#ac-com-02) | [TC-COM-03](../features/community/memberships.md#tc-com-03) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-03](../features/community/memberships.md#ac-com-03) | [TC-COM-04](../features/community/memberships.md#tc-com-04) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-04](../features/community/invitations.md#ac-com-04) | [TC-COM-06](../features/community/invitations.md#tc-com-06) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-05](../features/community/invitations.md#ac-com-05) | [TC-COM-06](../features/community/invitations.md#tc-com-06), [TC-COM-13](../features/community/invitations.md#tc-com-13) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-06](../features/community/access-control.md#ac-com-06) | [TC-ACL-08](../features/community/access-control.md#tc-acl-08), [TC-ACL-12](../features/community/access-control.md#tc-acl-12) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-07](../features/community/channels.md#ac-com-07) | [TC-ACL-01](../features/community/access-control.md#tc-acl-01), [TC-ACL-08](../features/community/access-control.md#tc-acl-08) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-08](../features/community/servers.md#ac-com-08) | [TC-COM-07](../features/community/invitations.md#tc-com-07) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-09](../features/community/invitations.md#ac-com-09) | [TC-COM-07](../features/community/invitations.md#tc-com-07) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-10](../features/community/memberships.md#ac-com-10) | [TC-COM-04](../features/community/memberships.md#tc-com-04) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-11](../features/community/access-control.md#ac-com-11) | [TC-ACL-01](../features/community/access-control.md#tc-acl-01), [TC-ACL-07](../features/community/access-control.md#tc-acl-07), [TC-COM-25](../features/messaging/channel-messaging.md#tc-com-25) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-12](../features/messaging/channel-messaging.md#ac-com-12) | [TC-COM-10](../features/messaging/channel-messaging.md#tc-com-10) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-13](../features/messaging/channel-messaging.md#ac-com-13) | [TC-COM-10](../features/messaging/channel-messaging.md#tc-com-10), [TC-ACL-12](../features/community/access-control.md#tc-acl-12) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-14](../features/community/channels.md#ac-com-14) | [TC-COM-09](../features/community/channels.md#tc-com-09) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-15](../features/community/channels.md#ac-com-15) | [TC-COM-09](../features/community/channels.md#tc-com-09), [TC-ACL-01](../features/community/access-control.md#tc-acl-01) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-16](../features/community/access-control.md#ac-com-16) | [TC-ACL-08](../features/community/access-control.md#tc-acl-08), [TC-ACL-10](../features/community/access-control.md#tc-acl-10) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-17](../features/community/access-control.md#ac-com-17) | [TC-ACL-01](../features/community/access-control.md#tc-acl-01), [TC-ACL-02](../features/community/access-control.md#tc-acl-02), [TC-ACL-03](../features/community/access-control.md#tc-acl-03), [TC-ACL-04](../features/community/access-control.md#tc-acl-04) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-18](../features/messaging/channel-messaging.md#ac-com-18) | [TC-COM-10](../features/messaging/channel-messaging.md#tc-com-10), [TC-COM-25](../features/messaging/channel-messaging.md#tc-com-25) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-19](../features/community/invitations.md#ac-com-19) | [TC-COM-01](../features/community/servers.md#tc-com-01), [TC-COM-06](../features/community/invitations.md#tc-com-06), [TC-COM-08](../features/community/invitations.md#tc-com-08) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-20](../features/community/invitations.md#ac-com-20) | [TC-COM-06](../features/community/invitations.md#tc-com-06), [TC-COM-07](../features/community/invitations.md#tc-com-07) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-21](../features/community/memberships.md#ac-com-21) | [TC-COM-11](../features/community/memberships.md#tc-com-11), [TC-ACL-07](../features/community/access-control.md#tc-acl-07) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-22](../features/messaging/channel-messaging.md#ac-com-22) | [TC-COM-12](../features/messaging/channel-messaging.md#tc-com-12) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-23](../features/messaging/channel-messaging.md#ac-com-23) | [TC-COM-10](../features/messaging/channel-messaging.md#tc-com-10) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-24](../features/messaging/channel-messaging.md#ac-com-24) | [TC-COM-10](../features/messaging/channel-messaging.md#tc-com-10), [TC-TEXT-01](../features/messaging/text-policy.md#tests), [TC-TEXT-02](../features/messaging/text-policy.md#tests), [TC-TEXT-03](../features/messaging/text-policy.md#tests), [TC-TEXT-04](../features/messaging/text-policy.md#tests), [TC-TEXT-05](../features/messaging/text-policy.md#tests), [TC-TEXT-06](../features/messaging/text-policy.md#tests) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-25](../features/community/access-control.md#ac-com-25) | [TC-ACL-02](../features/community/access-control.md#tc-acl-02) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-26](../features/community/access-control.md#ac-com-26) | [TC-ACL-03](../features/community/access-control.md#tc-acl-03), [TC-ACL-04](../features/community/access-control.md#tc-acl-04) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-27](../features/community/access-control.md#ac-com-27) | [TC-ACL-05](../features/community/access-control.md#tc-acl-05) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-28](../features/community/access-control.md#ac-com-28) | [TC-ACL-06](../features/community/access-control.md#tc-acl-06) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-29](../features/community/servers.md#ac-com-29) | [TC-COM-02](../features/community/servers.md#tc-com-02), [TC-COM-20](../features/community/servers.md#tc-com-20) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-30](../features/community/memberships.md#ac-com-30) | [TC-COM-04](../features/community/memberships.md#tc-com-04), [TC-COM-05](../features/community/memberships.md#tc-com-05) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-31](../features/community/invitations.md#ac-com-31) | [TC-COM-08](../features/community/invitations.md#tc-com-08), [TC-COM-17](../features/community/invitations.md#tc-com-17) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-32](../features/community/invitations.md#ac-com-32) | [TC-COM-13](../features/community/invitations.md#tc-com-13), [TC-COM-24](../features/community/invitations.md#tc-com-24) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-33](../features/community/servers.md#ac-com-33) | [TC-COM-14](../features/community/servers.md#tc-com-14) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-34](../features/community/channels.md#ac-com-34) | [TC-COM-15](../features/community/channels.md#tc-com-15), [TC-COM-25](../features/messaging/channel-messaging.md#tc-com-25), [TC-ACL-12](../features/community/access-control.md#tc-acl-12) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-35](../features/community/memberships.md#ac-com-35) | [TC-COM-16](../features/community/memberships.md#tc-com-16), [TC-COM-17](../features/community/invitations.md#tc-com-17), [TC-COM-22](../features/community/memberships.md#tc-com-22) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-36](../features/community/access-control.md#ac-com-36) | [TC-ACL-08](../features/community/access-control.md#tc-acl-08), [TC-ACL-09](../features/community/access-control.md#tc-acl-09) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-37](../features/community/servers.md#ac-com-37) | [TC-COM-18](../features/community/servers.md#tc-com-18) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-38](../features/community/servers.md#ac-com-38) | [TC-COM-19](../features/community/servers.md#tc-com-19), [TC-COM-26](../features/community/mechanics.md#tc-com-26) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-39](../features/community/servers.md#ac-com-39) | [TC-COM-27](../features/community/servers.md#tc-com-27), [TC-DATA-13](../system/data-lifecycle.md#acceptance) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-40](../features/community/servers.md#ac-com-40) | [TC-COM-20](../features/community/servers.md#tc-com-20) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-41](../features/community/invitations.md#ac-com-41) | [TC-COM-21](../features/community/invitations.md#tc-com-21) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |
| [AC-COM-42](../features/community/access-control.md#ac-com-42) | [TC-ACL-08](../features/community/access-control.md#tc-acl-08), [TC-ACL-10](../features/community/access-control.md#tc-acl-10), [TC-ACL-12](../features/community/access-control.md#tc-acl-12), [TC-COM-22](../features/community/memberships.md#tc-com-22), [TC-COM-25](../features/messaging/channel-messaging.md#tc-com-25) | Unit + API/DB + UI; Hub/Media khi AC yêu cầu |

#### AC-MEDIA

| Must / tiêu chí gốc | TC được lập kế hoạch | Mức và bằng chứng cần có |
|---|---|---|
| [AC-MEDIA-01](../features/media/direct-calls.md#acceptance) | [TC-MEDIA-01](../features/media/direct-calls.md#acceptance), [TC-MEDIA-12](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-02](../features/media/voice-rooms.md#acceptance) | [TC-MEDIA-02](../features/media/voice-rooms.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-03](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-03](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-04](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-04](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-05](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-03](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-06](../features/media/direct-calls.md#acceptance) | [TC-MEDIA-01](../features/media/direct-calls.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-07](../features/media/direct-calls.md#acceptance) | [TC-MEDIA-01](../features/media/direct-calls.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-08](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-04](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-09](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-07](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-10](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-05](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-11](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-06](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-12](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-04](../features/media/video-screen-sharing.md#acceptance), [TC-MEDIA-13](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-13](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-07](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-14](../features/media/direct-calls.md#acceptance) | [TC-MEDIA-01](../features/media/direct-calls.md#acceptance), [TC-MEDIA-09](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-15](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-08](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-16](../features/media/direct-calls.md#acceptance) | [TC-MEDIA-11](../features/media/direct-calls.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-17](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-12](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-18](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-13](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-19](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-14](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-20](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-15](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-21](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-13](../features/media/video-screen-sharing.md#acceptance), [TC-MEDIA-16](../features/media/video-screen-sharing.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-22](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-17](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-23](../features/media/participation-lifecycle.md#acceptance) | [TC-MEDIA-18](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |
| [AC-MEDIA-24](../features/media/video-screen-sharing.md#acceptance) | [TC-MEDIA-19](../features/media/participation-lifecycle.md#acceptance) | API/DB + LiveKit/thiết bị thật; unit bổ trợ |

#### AC-DATA

| Must / tiêu chí gốc | TC được lập kế hoạch | Mức và bằng chứng cần có |
|---|---|---|
| [AC-DATA-01](../system/data-lifecycle.md#acceptance) | [TC-DATA-13](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-02](../system/data-lifecycle.md#acceptance) | [TC-DATA-01](../system/data-lifecycle.md#acceptance), [TC-S2-02-06](../system/access-revocation.md) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-03](../system/data-lifecycle.md#acceptance) | [TC-DATA-01](../system/data-lifecycle.md#acceptance), [TC-S2-02-08](../system/access-revocation.md) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-04](../system/data-lifecycle.md#acceptance) | [TC-DATA-02](../system/data-lifecycle.md#acceptance), [TC-COM-15](../features/community/channels.md#tc-com-15) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-05](../system/data-lifecycle.md#acceptance) | [TC-DATA-03](../system/data-lifecycle.md#acceptance), [TC-DM-08](../features/messaging/direct-messaging.md#tests), [TC-DM-10](../features/messaging/direct-messaging.md#tests) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-06](../system/data-lifecycle.md#acceptance) | [TC-DATA-02](../system/data-lifecycle.md#acceptance), [TC-DATA-05](../system/data-lifecycle.md#acceptance), [TC-DATA-14](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-07](../system/data-lifecycle.md#acceptance) | [TC-DATA-04](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-08](../system/data-lifecycle.md#acceptance) | [TC-DATA-04](../system/data-lifecycle.md#acceptance), [TC-DATA-05](../system/data-lifecycle.md#acceptance), [TC-DATA-14](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-09](../system/data-lifecycle.md#acceptance) | [TC-DATA-06](../system/data-lifecycle.md#acceptance), [TC-DATA-14](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |
| [AC-DATA-14](../system/data-lifecycle.md#acceptance) (log/audit v1) | [TC-DATA-14](../system/data-lifecycle.md#acceptance) | API/DB/job/log thật; kiểm cấu hình/route ở 01 |

Mỗi mã TC dẫn tới định nghĩa gốc. Với tiêu chí có nhiều vế, chạy đủ các ca và
biến thể cho mọi vế; liên kết trong bảng không tự chứng minh đủ assertion tự động.
Trước bàn giao, điền lần chạy/build/bằng chứng/lỗi cho từng AC vào
[mẫu hồ sơ](../records/templates/release-record.md#test-results).

<a id="measurements"></a>

## Chất lượng, môi trường và dữ liệu

- Unit dùng dữ liệu/fake cục bộ; tích hợp dùng PostgreSQL/Redis và secret thử riêng.
  Không chạy ca phá dữ liệu trên database dev cần giữ hoặc dùng tài khoản thật của người dùng.
- E2E/staging dùng Gateway và các host thật. Đóng băng commit/digest, migration,
  cấu hình, hợp đồng, danh sách browser/thiết bị và bộ dữ liệu trước khi chạy.
- Theo [phương pháp đo đã ghi](../system/quality.md#measurement-readiness):
  chat 100 người online trong 60 phút sau warm-up 5 phút, tải/dataset theo tài liệu;
  API/gửi→commit p95 ≤500 ms, commit→hiển thị p95 ≤1 giây, lỗi chat <1%.
- Ca thu hồi đo từ commit tới khi ngừng nhận chat hoặc ngừng cả gửi/nhận media,
  hạn ≤5 giây. Chạy riêng với race, lỗi mạng/worker và quyền đã thay đổi.
- Media: 10 người/phòng, 20 toàn hệ thống, 2 màn hình/phòng; ≥100 lần join hợp lệ,
  p95 ≤5 giây, thành công ≥99%; audio p95 ≤300 ms, video/share ≤500 ms.
  Camera 720p/30fps và share 720p/15fps được đo trong điều kiện mạng đã chốt.
  Quy tắc kết luận tỷ lệ thời gian đạt chất lượng hình còn OQ-007; thiếu đầu vào thì chưa kết luận Đạt.
- Ghi số mẫu, p50/p95/p99, lỗi và timeout, clock skew, dữ liệu bị loại và lý do.
  Không gộp ca 4xx cố ý sai vào tỷ lệ lỗi request hợp lệ; vẫn báo lỗi bất thường.
- Khi đổi build/schema/cấu hình, chạy lại phần bị ảnh hưởng. Mỗi lần chạy lưu
  actual result, thời gian, người chạy và bằng chứng đã lọc secret.

<a id="dod"></a>

## Definition of Done

### Một task/gói chức năng

- [ ] Quy tắc, AC, ngoại lệ, quyền và API đã rõ; contract/code/client/migration nhất quán.
- [ ] Code được review bởi người khác theo thẻ; chức năng chính, sai quyền,
  biên, rollback, race và retry liên quan có kết quả phù hợp ở đúng mức kiểm thử.
- [ ] CI bắt buộc đạt; không có test fail bị che bằng retry, skip hoặc xóa assertion.
- [ ] Ma trận AC→TC có build, lần chạy, bằng chứng và lỗi; ca chưa chạy/blocked được ghi rõ.
- [ ] Tài liệu hiện trạng, cách cấu hình/vận hành và task được cập nhật; không có secret trong hồ sơ.

### Bàn giao v1

Dùng nguyên [điều kiện hoàn tất và phát hành](../releases/acceptance.md#v1-completion),
không tự đặt tỷ lệ coverage mới. Mọi Must trong scope có bằng chứng đạt; không còn
lỗi bảo mật/sai quyền/mất hoặc trùng dữ liệu/lỗi hành trình chính, hoặc chỉ tiêu
bắt buộc chưa kiểm chứng. Lỗi giao diện nhỏ chỉ được giữ theo DEC-110, có người
chấp nhận, ảnh hưởng và hạn sửa. Cần UAT, hồ sơ, người nhận vận hành và người có
quyền ký nghiệm thu/phát hành; các vai trò đó chưa được tự gán cho người viết code.

Task hoàn thành nội bộ không tự đồng nghĩa v1 được nghiệm thu hoặc được mở công khai.

<a id="uat"></a>

## UAT — Kiểm thử chấp nhận người dùng

**Người thực hiện:** người dùng nghiệp vụ hoặc đại diện nghiệp vụ được chỉ định,
đóng vai thành viên, chủ cộng đồng và người nhắn tin/gọi. Trong đồ án có thể đề cử
đại diện phù hợp với người hướng dẫn, nhưng chưa có quyết định chỉ định người ký.
Người phát triển chuẩn bị dữ liệu và hỗ trợ xử lý lỗi; không tự lấy kết quả tự kiểm
trên máy mình làm xác nhận của người dùng.

**Môi trường:** staging tách dữ liệu/secret dev, dùng build candidate và cấu hình
gần bản bàn giao; email, thiết bị và các tích hợp cần có hoạt động thật.
[Staging hiện chưa được xác nhận sẵn sàng](../system/environments.md);
máy phát triển/demo không mặc nhiên là staging đã nghiệm thu.
Kịch bản công việc thật dùng tài khoản/nội dung giả, không cần dữ liệu cá nhân thật.

### Kịch bản người dùng

Dùng lại mã [RLS-SM](../releases/acceptance.md#smoke) để liên kết kết quả kỹ thuật
và xác nhận nghiệp vụ. Đây là bước chạy/xác nhận riêng, không lấy lần smoke tự động
để điền sẵn Đạt cho UAT. Các biến thể dưới triển khai cùng ca, không cộng mã lần nữa.

| Mã dùng lại | Vai người dùng, tiền điều kiện | Công việc thực hiện | Điều kiện người dùng xác nhận |
|---|---|---|---|
| RLS-SM-02 | Người mới, có hộp thư thử | Đăng ký → đọc email → xác minh → đăng nhập bằng email/tên tài khoản; sửa hồ sơ | Biết cách hoàn tất đăng ký; trước xác minh bị chặn; sau xác minh dùng đúng tài khoản; hồ sơ/định danh đúng |
| RLS-SM-03 | Thành viên quên mật khẩu, đang mở hai phiên | Yêu cầu khôi phục → email → đặt lại → đăng nhập mới; thử lại link và phiên cũ | Khôi phục được; link dùng một lần; phiên cũ ngừng; trợ giúp không hứa kênh ngoài email |
| RLS-SM-04 | Hai người có tài khoản đã xác minh | Tìm đúng người, gửi trao đổi, đóng/mở lại; gửi lúc người kia offline | Đúng người/nội dung, lịch sử còn, người kia đọc được khi trở lại; gõ tiếng Việt và thao tác trên điện thoại đúng |
| RLS-SM-05 | Hai người đang trao đổi, nhóm hỗ trợ mô phỏng mất phản hồi | Người gửi kiểm tra/thử lại, sửa rồi xóa một tin | Không phải gửi tự động ngoài ý muốn; không có tin trùng; thấy nội dung mới hoặc dòng đã xóa |
| RLS-SM-06 | Chủ cộng đồng, người duyệt và thành viên | Tạo server/phòng; public join và xin duyệt; private/invite; chuyển chủ, rời và rejoin | Hiểu trạng thái chờ/từ chối/hết hạn; lời mời dùng được đúng điều kiện; membership/quyền sau rejoin đúng |
| RLS-SM-07 | Chủ, thành viên được xem, người bị ẩn phòng và người ngoài | Cấp/thu hồi quyền, mở phòng, thử thao tác quản lý | Chỉ thấy và làm đúng phần mình được phép; phòng bị ẩn không lộ qua link/ID; owner không mất khả năng quản lý hợp lệ |
| RLS-SM-08 | Hai người gọi riêng, sau đó thành viên vào phòng thoại | Nhận/từ chối gọi; vào nghe trước; bật/tắt mic/camera; hai người share rồi dừng; rời | Nghe/xem đúng người, trạng thái thiết bị khớp thực tế; không tự xin quyền; không phát âm thanh màn hình; kết thúc rõ ràng |
| RLS-SM-09 | Người đang chat/gọi, người có quyền thu hồi | Thu hồi phiên/quyền hoặc xóa phòng trong lúc đang dùng | Nội dung/luồng ngừng đúng phạm vi; không dùng lại phiên/epoch cũ. Nhóm đính kèm phép đo ≤5 giây |
| RLS-SM-10 | Người hỗ trợ được cấp quyền và tài khoản thử | Theo quy trình có audit: khóa → kiểm hành vi → mở khóa → đăng nhập lại | Lịch sử hợp lệ còn; tương tác mới bị chặn khi khóa; mở khóa không khôi phục phiên cũ; không dùng SQL tay bỏ qua guard |

RLS-SM-01 và phần v1 của RLS-SM-12 là kiểm tra kỹ thuật/vận hành hỗ trợ buổi UAT;
RLS-SM-11 chỉ dùng sau v1. Người dùng không phải tự thực hiện fault injection,
đo p95, soi DB hoặc kiểm mTLS; nhóm kỹ thuật cung cấp các bằng chứng đó.

### Trình tự và kết luận

1. Chọn người tham gia/người ký, scope, build, staging và các tình huống phù hợp.
2. Nhóm chạy kiểm tra kỹ thuật, chuẩn bị vai/tài khoản thử; công bố chỗ bị chặn.
3. Người dùng thực hiện công việc, ghi actual result và nhận xét; nhóm hỗ trợ khi cần.
4. Lỗi có bước tái hiện, mức M1/M2/M3, người xử lý và build kiểm tra lại.
5. Người có quyền ghi Đạt/Chưa đạt **theo đúng phạm vi**, ngày và chữ ký/xác nhận.
   Ca bắt buộc bị chặn thì chưa đạt điều kiện bàn giao; không tự ký thay hoặc coi CI xanh là UAT qua.

<a id="inventory"></a>

## Tổng số ca và cách kiểm kê

Đơn vị đếm là **mã kịch bản logic duy nhất** trong bảng định nghĩa hiện hành.
Một mã TC có thể chứa nhiều bộ dữ liệu/nhánh; cần chạy đủ trước khi kết luận.
Số này không phải số method xUnit, số theory được mở rộng, số assertion hoặc số
test đã chạy đạt. Không cộng lại cùng mã xuất hiện ở ma trận và hồ sơ cũ.

| Nhóm v1 | Mã | Số lượng |
|---|---|---:|
| Tài khoản | TC-ACC-01–19 | 19 |
| DM | TC-DM-01–26 | 26 |
| Community | TC-COM-01–27 | 27 |
| ACL | TC-ACL-01–12 | 12 |
| Media | TC-MEDIA-01–19; chỉ nhánh v1 của 18 | 19 |
| Text policy | TC-TEXT-01–06 | 6 |
| Permit/fence và provision liên service | TC-S2-02-01–22 | 22 |
| Dữ liệu online | TC-DATA-01–06 và 13–14; chỉ nhánh v1 của 03 | 8 |
| **Tổng TC v1** | | **139** |
| Smoke, dùng lại cho các bước UAT phù hợp | RLS-SM-01–10, phần v1 của 12 | 11 |
| **Tổng kế hoạch v1** | 139 + 11 | **150** |

Trước lần bổ sung này, tài liệu hiện hành có **155 mã TC**: 137 thuộc v1,
6 TC-DATA khôi phục sau v1 và 12 TC-SENS của đề xuất AI. Lần này thêm
TC-DATA-13/14, nên toàn bộ tài liệu có **157 mã TC**. Có 12 RLS-SM,
nhưng SM-11 thuộc sau v1; vì vậy không cộng cả 12 vào kế hoạch v1.
UAT dùng lại mã đã nêu, không tăng tổng lên lần nữa.

Có thể kiểm kê lại từ root repo bằng Python 3, không khởi động hệ thống:

```python
from collections import Counter
from pathlib import Path
import re

codes = set()
for root in ("docs/features", "docs/system", "docs/releases"):
    for path in Path(root).rglob("*.md"):
        for line in path.read_text().splitlines():
            if not line.startswith("|"):
                continue
            first_cell = line.split("|")[1]
            match = re.search(r"\b(TC-(?:[A-Z0-9]+-)+\d+|RLS-SM-\d+)\b", first_cell)
            if match:
                codes.add(match[1])
excluded = {f"TC-DATA-{i:02}" for i in range(7, 13)}
excluded |= {code for code in codes if code.startswith("TC-SENS-")}
excluded.add("RLS-SM-11")
v1 = codes - excluded
print(Counter(re.sub(r"-\d+$", "", code) for code in v1))
print("TC v1:", sum(code.startswith("TC-") for code in v1))
print("Tổng kế hoạch v1:", len(v1))
```

Nếu thêm/bỏ ca hoặc đổi scope, cập nhật bảng, mã loại trừ và ngày kiểm kê cùng nhau.
Fixture JSON có nhiều hàng và các ca trong archive không được tự cộng vào tổng này.

### Kiểm tra bản kế hoạch

- `make docs-check`: 147 trang Markdown hiện hành, 3634 liên kết nội bộ, 0 lỗi.
- Đã chạy đoạn kiểm kê ở trên: 139 mã TC v1, 11 smoke v1, tổng 150.
- Đã đối chiếu ma trận: 119 mã AC duy nhất, mọi AC/TC được dẫn có định nghĩa gốc.
- `git diff --check` đạt; đây là kiểm tra tài liệu, chưa chạy 150 kịch bản sản phẩm.

<a id="open-items"></a>

## Việc còn mở trước khi thực hiện

- Nhóm cần review kế hoạch; chọn người dùng/đại diện UAT và người có quyền ký
  theo DEC-111/OQ-011. Chưa có người được chỉ định hoặc kết quả UAT trong lần viết này.
- Chuẩn bị staging, build tích hợp, email thử, thiết bị/browser và owner vận hành.
  Chưa cấp cấu hình, tài khoản vận hành hoặc chạy test bằng việc viết tài liệu.
- Hoàn thiện các chức năng Community/Messaging/Media còn thiếu và tổng hợp
  kết quả theo task. ACC-W09 do người dùng tự làm; tài liệu này không thực hiện task đó.
- Chốt cách kết luận chất lượng hình tại OQ-007 trước nghiệm thu Media; giữ
  giới hạn tần suất bổ sung và AI ở trạng thái đề xuất, backup sau v1.
- Kiểm tra tài liệu, kiểm kê và ma trận trong PR chỉ xác nhận kế hoạch nhất quán.
  Chưa được điền Đạt cho 150 ca từ việc đã có tài liệu hoặc CI kiểm Markdown qua.

Nguồn: [phạm vi](../project/overview.md), [quy trình](../project/workflow.md#review),
[nghiệm thu](../releases/acceptance.md), [chất lượng](../system/quality.md),
[Community E4-06](../records/planning/community-e4-06-audit-2026-11-30.md),
DEC-082/083/085/099/105/110/111/114/116/156.
