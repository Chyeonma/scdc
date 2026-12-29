<a id="scdc--quản-lý-rủi-ro-dự-án"></a>

# SCDC — Tài liệu quản lý rủi ro dự án

Tài liệu này nhận diện, đánh giá, lập kế hoạch ứng phó và giám sát các sự kiện không chắc chắn có thể ảnh hưởng tới tiến độ, chất lượng, bảo mật, chi phí hoặc mục tiêu bàn giao của SCDC.

**Trạng thái:** phiên bản khởi tạo ngày 2026-12-29 (theo thẻ Trello `[109]`). Các mục `RSK-001`–`RSK-005` kế thừa từ [kế hoạch và nguồn lực](planning.md#rủi-ro); các mục `RSK-006`–`RSK-012` phản ánh rủi ro kỹ thuật, bảo mật và vận hành hiện hữu tại giai đoạn STEP-3/STEP-4 hướng tới v1.

---

<a id="scope"></a>

## 1. Mục tiêu và phạm vi

- **Mục tiêu:** phát hiện sớm các rủi ro chặn đường găng, phân công người theo dõi rõ ràng, giảm xác suất/tác động trước khi sự cố xảy ra, và giữ sẵn phương án ứng phó khi rủi ro kích hoạt.
- **Phạm vi:**
  - Hoàn tất chuyển đổi bốn service (`Identity`, `Community`, `Messaging`, `Media control`) trong [STEP-3 và STEP-4](planning.md#roadmap) để đạt [điều kiện hoàn tất v1](../releases/acceptance.md#v1-completion).
  - Các ràng buộc vận hành, bảo mật và tương thích trình duyệt trên desktop (`DEC-082`).
  - Theo dõi rủi ro phát sinh từ chủ trương mở rộng mới ([DEC-173](../records/decisions/README.md#dec-173): mobile, thông báo, gửi file) và các hạng mục hoãn sau v1 (backup/restore theo [DEC-156](../records/decisions/README.md#dec-156)).
- **Không bao gồm:** thay đổi chính sách sản phẩm đã chốt hoặc tự đặt cam kết lịch/ngân sách mới khi chưa thống nhất với nhóm.

---

<a id="process"></a>

## 2. Quy trình quản lý rủi ro

1. **Nhận diện:** bất kỳ thành viên nào phát hiện yếu tố có thể làm chậm tiến độ, lỗi quyền/bảo mật, mất/trùng dữ liệu hoặc vượt chi phí đều nêu trong buổi họp tuần ([DEC-172](../records/decisions/README.md#dec-172)) hoặc báo ngay nếu đang chặn người khác.
2. **Đánh giá:** chấm **Xác suất** và **Tác động** theo thang dưới đây để xác định **Mức độ rủi ro**.
3. **Lập kế hoạch ứng phó:** chọn hướng xử lý phù hợp (*Giảm thiểu*, *Chấp nhận có kiểm soát*, *Tránh/Hoãn*, hoặc *Dự phòng*) kèm dấu hiệu kích hoạt và người theo dõi.
4. **Giám sát và rà soát:** cập nhật trạng thái trong sổ đăng ký mỗi tuần; rủi ro đã kiểm soát xong chuyển sang *Đã đóng* kèm liên kết bằng chứng kiểm chứng, không xóa lịch sử.

<a id="matrix"></a>

### Thang đánh giá và ma trận rủi ro

- **Xác suất xảy ra:**
  - **Thấp:** ít khả năng xảy ra trong chu kỳ STEP hiện tại (<20%).
  - **Trung bình:** có thể xảy ra nếu không kiểm tra/xử lý chủ động (20–60%).
  - **Cao:** khả năng lớn xảy ra hoặc đang có dấu hiệu xuất hiện (>60%).
- **Tác động (nếu xảy ra):**
  - **Thấp:** trễ nhẹ trong phạm vi một task, không chặn người khác hoặc hỏng dữ liệu.
  - **Trung bình:** trễ một gói chức năng hoặc cần làm lại cục bộ, chưa làm hỏng mốc phát hành.
  - **Cao:** chặn đường găng STEP-3/STEP-4, ảnh hưởng nhiều service hoặc phá vỡ tiêu chí chất lượng bắt buộc.
  - **Nghiêm trọng:** vi phạm bảo mật/phân quyền, mất/trùng dữ liệu người dùng, hoặc buộc dừng phát hành theo [DEC-110](../records/decisions/README.md#dec-110).

| Xác suất \ Tác động | Thấp | Trung bình | Cao | Nghiêm trọng |
|---|---|---|---|---|
| **Cao** | Trung bình | Cao | Cao | Nghiêm trọng |
| **Trung bình** | Thấp | Trung bình | Cao | Cao |
| **Thấp** | Thấp | Thấp | Trung bình | Cao |

---

<a id="register"></a>

## 3. Sổ đăng ký rủi ro (Risk Register)

| Mã | Nhóm | Mô tả rủi ro | Xác suất | Tác động | Mức độ | Dấu hiệu kích hoạt (Trigger) | Biện pháp phòng ngừa (Mitigation) | Kế hoạch dự phòng (Contingency) | Người theo dõi | Tham chiếu |
|---|---|---|---|---|---|---|---|---|---|---|
| <a id="rsk-001"></a>RSK-001 | Phạm vi / Media | Phòng thoại và gọi riêng có video, chia sẻ màn hình; yêu cầu chất lượng chưa đủ rõ nên dễ tăng công tích hợp và kiểm thử. | Trung bình | Cao | **Cao** | Phát sinh yêu cầu mới giữa chừng khi làm `V1-MEDIA-03`–`05` hoặc không chốt được ngưỡng nghiệm thu hình. | Làm rõ chức năng, giới hạn 10/20/2 (`DEC-079`), điều kiện nghiệm thu (`DEC-085`) và rà hợp đồng qua `E4-05` trước khi khóa code. | Tách hạng mục nâng cao sang đợt sau v1; giữ nguyên lõi âm thanh + quyền + thu hồi `< 5s`. | Thái, QA | [planning.md#rủi-ro](planning.md#rủi-ro), [OQ-006](open-questions.md#oq-006), [OQ-007](open-questions.md#oq-007) |
| <a id="rsk-002"></a>RSK-002 | Chi phí / Hạ tầng | Giới hạn media đã chốt nhưng lưu lượng thật, tỷ lệ qua TURN, bitrate và giá hạ tầng còn thiếu nên chi phí có thể vượt dự trù. | Trung bình | Trung bình | **Trung bình** | Tổng băng thông thử tải 20 người vượt mức ước tính 20 triệu hoặc chi phí Cloud/TURN tăng nhanh. | Tính chi phí theo thời lượng gọi, GB ra thực tế (`TC-MEDIA-10`), bật đo đạc băng thông và cảnh báo ngưỡng trước khi mở công khai. | Hạ độ phân giải/FPS mặc định, tối ưu simulcast hoặc giới hạn quy mô thử nghiệm nội bộ trong lúc chốt ngân sách mới. | Vận hành, Thái | [planning.md#budget](planning.md#budget), [OQ-010](open-questions.md#oq-010) |
| <a id="rsk-003"></a>RSK-003 | Kiến trúc | Chuyển từ modular monolith sang bốn microservice có thể vượt ước lượng, phát sinh lỗi giao tiếp, transaction và lệch dữ liệu. | Trung bình | Cao | **Cao** | Cutover hoặc migration một service làm hỏng luồng cũ, phải quay lui hoặc chặn toàn nhóm trên nhánh chính. | Tách ranh giới và hàng rào ghi ngay trong monolith trước (`STEP-2`), tách từng service một (`STEP-3`), chạy lại hồi quy MVP sau mỗi bước. | Giữ khả năng rollback ứng dụng về bản chạy ổn định trước đó; tạm dừng mở rộng tính năng mới cho tới khi xanh kiểm chứng. | Vg chủ trì; Sáng, Thái | [planning.md#roadmap](planning.md#roadmap), [OQ-008](open-questions.md#oq-008) |
| <a id="rsk-004"></a>RSK-004 | Nguồn lực | Gói fullstack, review, hướng dẫn và công cụ có công sức khác nhau; tỷ lệ phân bổ kế hoạch chưa có số liệu thực chứng. | Cao | Trung bình | **Cao** | Một thành viên bị dồn nhiều thẻ `Đang làm` hoặc thành viên khác phải chờ hợp đồng/review quá 1 tuần. | Giới hạn mỗi người tối đa một gói chính, giữ 20% dự phòng công suất (`DEC-088`), rà ngày công và điểm nghẽn hằng tuần. | Điều phối lại các thẻ làm sớm không phụ thuộc (`step-4-early.md`) hoặc chia nhỏ PR/review chéo để giải tỏa tắc nghẽn. | Vg, Sáng, Thái | [planning.md#team](planning.md#team), [OQ-009](open-questions.md#oq-009) |
| <a id="rsk-005"></a>RSK-005 | Năng lực | Thời gian học công nghệ mới, hướng dẫn, sửa lại và rà soát của thành viên mới chưa được lượng hóa đầy đủ. | Trung bình | Trung bình | **Trung bình** | Tốc độ hoàn thành thẻ thực tế thấp hơn nhiều so với ước lượng ban đầu hoặc PR phải sửa lại nhiều vòng. | Giao gói có hợp đồng máy đọc, AC và fixture rõ ràng; tính thời gian học và review vào công suất; đánh giá bằng đầu ra chạy được. | Ghép cặp (pair/review sớm) ở bước thiết kế và trước khi mở PR lớn để giảm vòng sửa muộn. | Vg, Sáng, Thái | [planning.md#rủi-ro](planning.md#rủi-ro) |
| <a id="rsk-006"></a>RSK-006 | Bảo mật / Media | Trên LiveKit tự host, lệnh xóa người tham gia không tự vô hiệu JWT cũ; nếu không có admission proxy và kiểm soát lease/hạn mức trước khi phát, người mất quyền hoặc client bị sửa vẫn có thể truyền/nhận media. | Cao | Nghiêm trọng | **Nghiêm trọng** | `MEDIA-GAP-03`/`04` chưa đạt, thử nghiệm vẫn cho token cũ/đã làm mới vào lại hoặc phát vượt 2 màn hình chia sẻ/ngắt quá 5 giây. | Thiết kế admission proxy, lease ngắn hạn (`≤ 3s` + watchdog `≤ 1s`), fail-close khi authority lỗi (`DEC-099`), chặn route signaling trực tiếp và kiểm soát track trước khi phát. | Không phát hành Media công khai cho tới khi có bằng chứng `TC-MEDIA-08/14/15/16` đạt; giữ cờ tắt Media hoặc cô lập node SFU lỗi ngay lập tức. | Thái chủ trì; Vg review | [participation-lifecycle.md](../features/media/participation-lifecycle.md#admission), [DEC-084](../records/decisions/README.md#dec-084), [DEC-099](../records/decisions/README.md#dec-099) |
| <a id="rsk-007"></a>RSK-007 | Tích hợp / CI | Nhánh tính năng song song (tin phòng, gọi nhóm, AI moderation, migration nhiều DB) dễ gây xung đột hợp nhất và làm đỏ job CI `Backend` do cấu hình giới hạn tốc độ, kết nối hoặc môi trường kiểm thử. | Cao | Cao | **Cao** | PR mở bị chặn bởi branch protection do test `Backend` fail hoặc schema migration lệch giữa các service (ví dụ nhánh PR `#74`, `#75`). | Bắt buộc đồng bộ `main` định kỳ, chạy kiểm thử tích hợp theo service và kiểm tra migration `--check` trước khi hợp nhất; tách rõ cấu hình test so với rate limit runtime. | Tạm đóng băng merge tính năng mới khi nhánh chính/PR tích hợp đỏ CI; cô lập và sửa dứt điểm từng ca test fail trước khi tiếp tục demo. | Vg, Sáng, Thái | [step-4.md](tasks/step-4.md), [development.md](../guides/development.md) |
| <a id="rsk-008"></a>RSK-008 | Bảo mật / Dữ liệu | Lộ nội dung tin nhắn, khóa mã hóa, token phiên qua XSS (`localStorage`), lưu lượng không TLS hoặc lạm dụng API Messaging/Realtime không có giới hạn. | Trung bình | Nghiêm trọng | **Cao** | Rà soát phát hiện plaintext trong DB, refresh token đọc được từ JS, cổng DB/API mở `0.0.0.0` không TLS hoặc thiếu rate limit. | Duy trì mã hóa nội dung AES-256-GCM ở tầng Messaging, thu hẹp cổng host và bật PostgreSQL TLS/HTTPS+WSS/CSP, đưa refresh token vào HttpOnly cookie, áp rate limit theo tài khoản và cập nhật gói có CVE. | Thu hồi phiên/xoay khóa ngay khi nghi lộ; chặn truy cập cổng nội bộ bằng firewall/Docker network; tạm siết CSP và hạn mức API. | Sáng, Vg | [messaging-hardening-2026-12-29.md](../records/verification/security/messaging-hardening-2026-12-29.md) |
| <a id="rsk-009"></a>RSK-009 | Hạ tầng / Vận hành | Cấu hình v1 ban đầu chạy một bản/service, hai instance PostgreSQL và LiveKit cùng một máy vật lý; backup/restore hoãn sau v1 nên hỏng máy hoặc mất ổ đĩa có thể gây gián đoạn toàn bộ và mất dữ liệu. | Trung bình | Cao | **Cao** | Máy demo/vật lý quá tải CPU/RAM, restart kéo dài, hoặc mất ổ đĩa trước khi chuyển sang hạ tầng công khai có backup. | Tách volume bền ngoài vòng đời container, theo dõi tài nguyên qua Collector/OpenObserve (`DEC-151`–`153`), giữ ghi chú rõ đây chỉ là môi trường phát triển/demo (`DEC-142`–`144`). | Khôi phục từ bản mã nguồn/migration gần nhất cho môi trường demo; khóa yêu cầu phải triển khai backup/PITR và diễn tập restore trước khi mở công khai chính thức. | Vg | [environments.md](../system/environments.md), [DEC-156](../records/decisions/README.md#dec-156), [data-lifecycle.md](../system/data-lifecycle.md) |
| <a id="rsk-010"></a>RSK-010 | Phạm vi / Tiến độ | Chủ trương bổ sung ứng dụng mobile, thông báo và gửi file (`DEC-173`) chưa khóa phạm vi chi tiết, đợt bàn giao và công sức, có nguy cơ kéo dài mốc v1. | Cao | Trung bình | **Cao** | Thành viên bắt đầu code mobile/thông báo/file khi `COM-W08`, `COM-W11`, `ACC-W09` hoặc `V1-MEDIA-03`–`05` chưa xong. | Giữ `OQ-014`–`016` ở trạng thái thiết kế; yêu cầu thống nhất phạm vi, hợp đồng và ước lượng với Vg trước khi đưa vào Sprint Backlog. | Đẩy các hạng mục mobile, thông báo nâng cao và gửi file sang mốc sau v1; bảo vệ ưu tiên hoàn tất web v1. | Vg chủ trì; Sáng, Thái | [open-questions.md#oq-014](open-questions.md#oq-014), [DEC-173](../records/decisions/README.md#dec-173) |
| <a id="rsk-011"></a>RSK-011 | Nghiệm thu / Vận hành | Chưa chốt người ký nghiệm thu/mở công khai (`DEC-111`), lịch trực vận hành (`OQ-011`), ngôn ngữ/khu vực (`OQ-001`), môi trường public và nhà cung cấp email thật ngoài Gmail cá nhân. | Trung bình | Cao | **Cao** | Đến giai đoạn nghiệm thu tổng (`ACC-W09`, `COM-W06/07`) vẫn không có người duyệt chính thức hoặc thiếu SMTP/domain công khai. | Khóa danh sách đầu vào bắt buộc ở [open-questions.md#v1-decisions](open-questions.md#v1-decisions) và mẫu hồ sơ phát hành trước khi chạy đợt nghiệm thu cuối. | Dừng ở mốc bàn giao nội bộ/demo có ghi rõ giới hạn; không tự gắn nhãn đã nghiệm thu hoặc phát hành công khai. | Vg | [DEC-111](../records/decisions/README.md#dec-111), [operations.md](../guides/operations.md), [OQ-011](open-questions.md#oq-011) |
| <a id="rsk-012"></a>RSK-012 | Tương thích / UX | Khác biệt API trình duyệt desktop (`getDisplayMedia`, nhãn thiết bị, `devicechange`, `BroadcastChannel`, tự động chặn audio màn hình) giữa Chrome, Edge, Firefox và Safari có thể gây lỗi trải nghiệm hoặc báo sai trạng thái nguồn phát. | Trung bình | Trung bình | **Trung bình** | Hành vi bật/tắt/rút thiết bị hoặc dừng chia sẻ khác nhau giữa trình duyệt, hoặc giao diện hiện sai "đang phát". | Kiểm thử sớm bằng prototype `E4-03` (`MEDIA-GAP-05`), tách trạng thái mong muốn và đã xác nhận, dừng track audio màn hình thừa theo `DEC-102`, ghi bảng khác biệt trình duyệt. | Giới hạn ma trận hỗ trợ ban đầu theo trình duyệt đã kiểm chứng thật và hiển thị hướng dẫn thao tác dự phòng rõ ràng trên UI. | Thái | [video-screen-sharing.md](../features/media/video-screen-sharing.md), [DEC-082](../records/decisions/README.md#dec-082) |

---

<a id="monitoring"></a>

## 4. Cơ chế giám sát, báo cáo và leo thang

- **Rà soát định kỳ:** xem lại các rủi ro mức **Cao** và **Nghiêm trọng** trong mỗi buổi họp tuần ([biên bản họp tuần](../records/templates/weekly-meeting.md)) theo `DEC-172`:
  - Cập nhật xác suất, tác động và dấu hiệu kích hoạt mới phát sinh.
  - Ghi nhận bằng chứng kiểm chứng khi rủi ro được giảm mức hoặc đóng lại.
- **Ngưỡng leo thang (Escalation):**
  - Rủi ro **Nghiêm trọng** (ví dụ `RSK-006`, lộ dữ liệu/sai quyền ở `RSK-008`) hoặc rủi ro chặn công việc của thành viên khác phải báo ngay cho Vg trong ngày, không chờ tới họp tuần.
  - Mọi quyết định chấp nhận rủi ro còn tồn trước phát hành phải tuân thủ [DEC-110](../records/decisions/README.md#dec-110) và do người có thẩm quyền xác nhận ([DEC-111](../records/decisions/README.md#dec-111)).
- **Quan hệ với tài liệu khác:**
  - Bảng tóm tắt nguồn lực/ngân sách và `RSK-001`–`RSK-005` gốc: [planning.md#rủi-ro](planning.md#rủi-ro).
  - Các câu hỏi mở đang chi phối rủi ro: [open-questions.md](open-questions.md).
  - Rủi ro/bằng chứng bảo mật chi tiết: [messaging-hardening-2026-12-29.md](../records/verification/security/messaging-hardening-2026-12-29.md).

---

Nguồn: thẻ Trello `[109]`, [planning.md](planning.md#rủi-ro), [open-questions.md](open-questions.md), [DEC-082 đến 173](../records/decisions/README.md).

