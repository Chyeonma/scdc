# STEP-4 — Việc làm sớm

Việc của [STEP-4](step-4.md) (và một việc dọn nhánh cho STEP-3) **không phụ thuộc kiến trúc mới**, nên ai rảnh có thể nhận ngay, kể cả khi đang ở STEP-1 hoặc STEP-2. File này không phải nháp: thẻ được đồng bộ lên Trello. Cách đồng bộ xem [README](README.md).

Quy tắc khi nhận việc ở đây:

- Ưu tiên việc của bước hiện tại. Chỉ nhận thẻ ở đây khi không có thẻ nào của bước hiện tại đang chờ mình.
- Giao diện làm với **dữ liệu giả** theo [hợp đồng](../../contracts/README.md); không viết backend. Hợp đồng đổi thì giao diện phải sửa theo.
- Người review là người phụ trách service tương ứng; họ quyết định thẻ có còn đúng hướng không.

**Cập nhật — 2026-11-30:** E4-01 đã tích hợp worker vào Identity hiện tại. E4-06 đã có bản rà tài liệu và nguồn, chờ Sáng review; E4-02 đến E4-05 còn đủ phụ thuộc để nhận việc trong phạm vi ghi trên thẻ. [S3-04](../../records/verification/authentication/s3-04-2026-11-29.md) đã kiểm chứng Gmail thật và API trong môi trường phát triển cô lập; đã vào main qua PR #66. Giao diện email và các khoảng trống Identity đã có [ACC-W01 đến 09](step-4.md#acc-w01--đăng-ký-mở-link-xác-minh-và-gửi-lại-email-trên-webclient); áp dụng phụ thuộc ghi trên từng thẻ.

## E4-01 · Ghép hoặc bỏ nhánh worker email
- Nhãn: tech
- Người làm: Thái · Review: Vg
- Đầu ra: đối chiếu nhánh `feat/identity` (worker gửi email, 1 commit, bỏ ngỏ từ 2026-10-05) với Identity hiện tại; tích hợp phần email còn phù hợp vào nhánh chính, hoặc ghi lý do bỏ và cách cung cấp worker mà S3-04 cần. Giữ các thay đổi phiên, permit và thu hồi của STEP-2; ưu tiên xử lý trước S3-04.
- Xong khi: không còn nhánh treo; test Identity qua; [email](../../features/accounts/email-links.md) cập nhật hiện trạng.
- Phụ thuộc: không.
- Kết quả: **Hoàn tất tích hợp và kiểm thử — 2026-11-26**. Chọn lọc queue, worker, SMTP adapter, policy/cooldown và API gửi lại từ `feat/identity@60f4db3` vào các project Identity hiện tại; reset mật khẩu dùng coordinator thu hồi bền hiện hành. Có migration owner, key ring riêng, App Password qua file và kiểm chứng host Identity độc lập bằng sender giả. [Hồ sơ E4-01](../../records/verification/authentication/e4-01-2026-11-26.md) ghi phần lấy/bỏ và kết quả. Migration v2 [nhận diện schema legacy đã rà](../../records/verification/authentication/e4-01-legacy-adoption-2026-11-26.md), giữ dữ liệu và cooldown cũ. PR #28 được thay bằng bản tích hợp này; [S3-04](../../records/verification/authentication/s3-04-2026-11-29.md) đã bổ sung kiểm chứng Gmail thật và API ngày 2026-11-29, giao diện mở link còn riêng.

## E4-02 · Giao diện tin phòng với dữ liệu giả
- Nhãn: UI/UX
- Người làm: ai rảnh · Review: Sáng
- Đầu ra: màn hình tin phòng trong WebClient dùng dữ liệu giả: lịch sử có phân trang, ô gửi, trạng thái đang gửi, lỗi, gửi lại, mất quyền, phòng bị xóa. Dùng lại thành phần DM nếu được ([tin phòng](../../features/messaging/channel-messaging.md), [thiết kế chung](../../experience/design-system.md)).
- Xong khi: chuyển được giữa dữ liệu giả và API bằng một chỗ cấu hình; Sáng review xong giao diện.
- Phụ thuộc: không.
- Khả năng bắt đầu: **Có thể làm ngay — 2026-11-24**. Chỉ làm giao diện và dữ liệu giả theo hợp đồng; nối API thật thuộc COM-W03 sau STEP-3.
- Kết quả: **Đã triển khai và kiểm chứng cục bộ — 2026-12-26; chờ Sáng review giao diện.** Thêm công tắc cấu hình duy nhất `channelChatConfig.js` (`VITE_CHANNEL_CHAT_MODE=mock|api`), dữ liệu giả 5 phòng/65 tin phân trang, thanh kịch bản lỗi/thử lại/timeout/409/403, lỗi tải lịch sử, nhận tin mẫu, mất quyền và xóa phòng trực tiếp trên `ChannelChat` tái sử dụng thành phần DM. 133/133 unit test, 3/3 Playwright E2E `e4-02-mock` (Edge, gồm mobile `390×844`) và cả hai bản build mock/api đạt. [Hồ sơ E4-02](../../records/verification/messaging/e4-02-2026-12-26.md).

## E4-03 · Prototype phòng thoại trên trình duyệt (MEDIA-GAP-05)
- Nhãn: UI/UX
- Người làm: ai rảnh · Review: Thái
- Đầu ra: giao diện phòng thoại và gọi riêng với dữ liệu giả: danh sách người trong phòng, micro, camera, chia sẻ màn hình; thiết bị bị từ chối, bị rút, đổi thiết bị; nhiều tab; kết nối lại ([phòng thoại](../../features/media/voice-rooms.md), [gọi riêng](../../features/media/direct-calls.md)).
- Xong khi: chạy trên các trình duyệt máy tính đã chọn; ghi lại hành vi khác nhau giữa trình duyệt.
- Phụ thuộc: không.
- Khả năng bắt đầu: **Có thể làm ngay — 2026-11-24**. Prototype dùng dữ liệu giả, không chờ S1-07 hoặc service Media; kết nối LiveKit và kiểm chứng media thật thuộc các task Media tương ứng.
- Kết quả: **Đã triển khai và kiểm chứng cục bộ trên Microsoft Edge `159.0.4402.78` — 2026-12-29; chờ Thái review (chưa chạy trực tiếp Chrome/Firefox/Safari).** Thêm `clients/WebClient/src/media/` (`VITE_MEDIA_PROTOTYPE_MODE=mock`, mặc định `off`), 142/142 unit test đạt, cả hai bản build (`off`/`mock`) đạt, 3/3 Playwright E2E `e4-03-mock` đạt (gồm tranh chấp 2 tab qua `BroadcastChannel` và xác nhận `localStorage` rỗng). Bảng khác biệt trình duyệt ghi tại [hồ sơ E4-03](../../records/verification/media/e4-03-2026-12-29.md).

## E4-04 · Giao diện lời mời và duyệt tham gia với dữ liệu giả
- Nhãn: UI/UX
- Người làm: ai rảnh · Review: Vg
- Đầu ra: màn hình tạo và quản lý link mời, mời đích danh, hộp lời mời, yêu cầu tham gia và duyệt, đổi server sang riêng tư ([lời mời](../../features/community/invitations.md), [thành viên](../../features/community/memberships.md)).
- Xong khi: đủ trạng thái trống, lỗi, hết hạn, hết lượt; Vg review xong giao diện.
- Phụ thuộc: không.
- Khả năng bắt đầu: **Có thể làm ngay — 2026-11-24**. Chỉ làm giao diện với dữ liệu giả; backend và nối API thật thuộc COM-W09, COM-W10 sau STEP-3.
- Kết quả: **Đã được bao phủ bởi giao diện API thật của COM-W09/COM-W10 (PR #73 đã vào `main`); chờ Vg xác nhận đóng thẻ E4-04.** Hồ sơ [kiểm chứng lời mời và duyệt tham gia](../../records/verification/community/admission-invitations.md) ghi nhận các màn hình thật (`CommunityAdmission.jsx`, `AdmissionList.jsx`, `InvitationLanding.jsx`) và 60/60 ca trình duyệt đạt; không tạo thêm bản mock trùng lặp.

## E4-05 · Review hợp đồng và giao diện Media (MEDIA-GAP-01)
- Nhãn: docs
- Người làm: ai rảnh · Review: Thái
- Đầu ra: rà OpenAPI Media, danh mục sự kiện realtime và giao diện theo DEC-099 đến 102; ghi chỗ thiếu hoặc mâu thuẫn vào mục "Còn mở" của [vòng đời tham gia](../../features/media/participation-lifecycle.md).
- Xong khi: Thái xác nhận danh sách chỗ cần sửa.
- Phụ thuộc: không.
- Khả năng bắt đầu: **Có thể làm ngay — 2026-11-24**. Đầu vào là đặc tả, OpenAPI và sự kiện realtime đã có; không cần backend Media hoặc phiên LiveKit thật.
- Kết quả: **Đã hoàn tất rà soát tĩnh — 2026-12-29; chờ Thái xác nhận danh sách cần sửa.** Đã đối chiếu 16 thao tác công khai + 3 nội bộ trong `media.openapi.json`, 8 biến thể trong `media-realtime.schema.json`, 4 tài liệu tính năng Media theo `DEC-099`–`102`; ghi nhận 8 nhóm thiếu/mâu thuẫn (`E4-05-01`–`08`) vào [vòng đời tham gia](../../features/media/participation-lifecycle.md#còn-mở) và xác minh 4/4 vector HMAC-SHA256 `F01`–`F04` đạt. [Hồ sơ E4-05](../../records/verification/media/e4-05-2026-12-29.md).

## E4-06 · Rà quy tắc Community theo các quyết định đã chốt
- Nhãn: docs
- Người làm: Vg · Review: Sáng
- Đầu ra: đối chiếu trang thành viên, lời mời và phòng với các quyết định hiện hành; lập danh sách phần đã chốt, phần còn phải triển khai và câu hỏi thật sự chặn COM-W09, COM-W10. Giữ [DEC-105](../../records/decisions/README.md#dec-105): nội dung phòng đã xóa được giữ online, chưa đặt thời hạn xóa. Giới hạn tần suất bổ sung tiếp tục là đề xuất theo [câu hỏi còn mở](../open-questions.md#v1-decisions), không thêm điều kiện nghiệm thu v1.
- Xong khi: các trang liên quan và đầu vào COM-W09, COM-W10 nhất quán; mỗi câu hỏi chặn có người theo dõi và task xử lý. Không đóng toàn bộ OQ-003/OQ-004 khi tính năng và bằng chứng còn thiếu; không tạo DEC mới cho quy tắc đã được xác nhận.
- Phụ thuộc: không.
- Khả năng bắt đầu: **Có thể làm ngay — 2026-11-24**. Rà tài liệu và tách phần việc theo chính sách đã chốt, không chờ backend STEP-4.
- Kết quả: **Đã rà tài liệu và nguồn — 2026-11-30; chờ Sáng review.** [Hồ sơ E4-06](../../records/planning/community-e4-06-audit-2026-11-30.md) đối chiếu `main@7b6824c`, tách phần đã chốt/chưa triển khai và Q01–Q03 có Vg theo dõi, Sáng review trong COM-W09/W10. Đã cập nhật trang thành viên, lời mời, phòng, server, cơ chế và truy vết; sửa mô tả transaction cũ và đầu vào hai task. Giữ DEC-105, không đặt hạn purge hoặc limiter bắt buộc; OQ-003/OQ-004 và các task chức năng vẫn mở. Đây không phải lần nghiệm thu runtime; chưa có xác nhận review của Sáng.
