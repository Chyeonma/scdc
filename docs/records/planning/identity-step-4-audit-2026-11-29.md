# Identity — Phần việc bổ sung STEP-4

Ngày 2026-11-29; đối chiếu source trên `main@3814db5` sau [PR #66](https://github.com/Chyeonma/scdc/pull/66).
Đây là rà code, hợp đồng, test hiện có và hồ sơ đã ghi; không phải một lần chạy
lại chức năng hay nghiệm thu Identity. Đầu ra là 9 task mới trong [STEP-4](../../project/tasks/step-4.md).

## Phần đã có và được giữ lại

- Identity có host/database riêng, JWT/Redis và coordinator thu hồi bền.
  Các lần tách có [hồ sơ S3-02](../verification/architecture/s3-02-2026-11-25.md)
  và [S3-03](../verification/architecture/s3-03-2026-11-25.md).
- [E4-01](../verification/authentication/e4-01-2026-11-26.md) đã đưa queue,
  worker, gửi lại xác minh, cooldown, token độc lập và key ring email vào main.
  [S3-04](../verification/authentication/s3-04-2026-11-29.md) đã kiểm chứng hai
  email Gmail nhận thật, token dùng một lần và thu hồi phiên sau reset qua API.
- [IdentityEmailWorkerTests](../../../tests/SCDC.Api.Tests/Identity/IdentityEmailWorkerTests.cs)
  đã có các ca tài khoản chưa xác minh đặt lại mật khẩu, xác minh đồng thời,
  biên hạn/cooldown, hai loại token, retry/lease và restart với key ring cũ.
  [IdentityConcurrencyTests](../../../tests/SCDC.Api.Tests/Identity/IdentityConcurrencyTests.cs)
  đã kiểm tra đăng nhập tranh với đổi/reset mật khẩu và token dùng một lần.
- [api.test.js](../../../clients/WebClient/tests/api.test.js) đã có phối hợp
  refresh giữa tab, response cũ, 503 và 202 đang fencing. Các task mới bổ sung
  luồng còn thiếu, giữ các kiểm tra này; không yêu cầu viết lại cơ chế hiện có.

Các bảng ghi nền `900e226` trong tài liệu tài khoản là snapshot MVP. Những dòng
“chưa ghép worker/gửi lại”, “chưa hỗ trợ reset trước xác minh” hoặc “chưa có test
đồng thời/hết hạn” trong snapshot không được dùng làm căn cứ tạo lại việc đã xong.

## Khoảng trống có căn cứ và task xử lý

| Task | Căn cứ hiện tại | Phần việc còn lại |
|---|---|---|
| ACC-W01 | [AuthScreen](../../../clients/WebClient/src/components/AuthScreen.jsx) tự gọi verify khi có token Development, rồi về login; [App](../../../clients/WebClient/src/App.jsx) chưa xử lý đường dẫn link email; [API client](../../../clients/WebClient/src/api.js) chưa có gửi lại xác minh | Chờ xác minh, trang mở link có thao tác xác nhận, gửi lại và điều hướng từ lỗi chưa xác minh |
| ACC-W02 | Client đã có hàm reset, nhưng AuthScreen chỉ có login/register/forgot và App chưa có trang `/auth/reset` | Giao diện reset, vòng đời token URL, validation và xử lý kết quả chưa xác định |
| ACC-W03 | [UserSettingsModal](../../../clients/WebClient/src/components/UserSettingsModal.jsx) gửi lại locale cũ, chưa cho sửa locale hoặc hiện email chỉ đọc; [IdentityV1FlowTests](../../../tests/SCDC.Api.Tests/Identity/IdentityV1FlowTests.cs) kiểm PATCH 200 nhưng chưa đối chiếu đầy đủ giá trị đọc lại | Hoàn thiện form và kiểm chứng lưu/đọc lại, riêng tư, quyền sở hữu |
| ACC-W04 | Đổi mật khẩu trong UserSettingsModal chỉ báo thành công/xóa input; [changePassword](../../../clients/WebClient/src/api.js) chưa chủ động xóa phiên. Client đã phân biệt 202 fencing nhưng chưa có hành trình đối chiếu đầy đủ | Dọn phiên/giao diện sau đổi mật khẩu, thu hồi phiên hiện tại/khác, pending và đa tab; giữ phân biệt 401/503 |
| ACC-W05 | [IdentityRequests](../../../services/Identity/SCDC.Identity.Api/Accounts/IdentityRequests.cs) validate raw input bằng DataAnnotations trước khi [IdentityValidation](../../../services/Identity/SCDC.Identity.Application/Accounts/IdentityValidation.cs) trim; [schema owner](../../../database/postgres/identity/schema.sql) dùng `char_length` cho display name trong khi .NET dùng UTF-16 | Đồng nhất thứ tự chuẩn hóa/validation và fixture biên, migration nếu cần |
| ACC-W06 | [AccountStatus](../../../services/Identity/SCDC.Identity.Application/Accounts/IdentitySecurityPorts.cs) và nhánh áp trạng thái trong [IdentityRevocations](../../../services/Identity/SCDC.Identity.Infrastructure/Access/IdentityRevocations.cs) là nền kỹ thuật; chưa có ca sử dụng/công cụ khóa–mở có phân quyền theo [UC-ACC-12](../../features/accounts/account-state.md#flows) | Chốt đầu vào quyền/trạng thái, công cụ vận hành, audit và kiểm chứng thu hồi; không coi enum hoặc sửa SQL thử là tính năng hoàn tất |
| ACC-W07 | [IdentityModule](../../../services/Identity/SCDC.Identity.Infrastructure/IdentityModule.cs) đăng ký worker access và [email](../../../services/Identity/SCDC.Identity.Infrastructure/Email/IdentityEmailModule.cs); chưa có worker retention tổng quát. Xóa envelope đã có khác với dọn session/token/outbox/audit theo [chính sách](../../system/data-lifecycle.md#inventory) | Dọn theo loại dữ liệu và sự kiện gốc, giữ refresh chain/cooldown/fence/ledger, kiểm chứng lô lỗi và chạy lại |
| ACC-W08 | [IdentityEmailModule](../../../services/Identity/SCDC.Identity.Infrastructure/Email/IdentityEmailModule.cs) đã yêu cầu certificate ngoài Development và bảo vệ key ring; hồ sơ E4-01/S3-04 chưa nghiệm thu thay certificate với envelope cũ | Kiểm chứng cấu hình ngoài Development, restart/thay certificate và runbook giữ khóa cũ, sửa đúng phần thiếu nếu có |
| ACC-W09 | Hồ sơ SMTP chứng minh backend; bảng test MVP và test từng lớp chưa thay cho hành trình WebClient và nghiệm thu bốn service. [AC-ACC-22/TC-ACC-19](../../features/accounts/password-recovery.md#acceptance), đăng nhập bằng email, biên lockout, ownership và tổng hợp thu hồi còn cần đối chiếu | Ma trận tiêu chí/test, hồi quy có chọn lọc và bằng chứng end-to-end trên build tích hợp |

Chưa chạy fixture để tái hiện mọi ca validation/phiên trong lần rà này. Các kết
luận từ đọc code được phân biệt với kết quả runtime đã có trong E4-01/S3-04;
task phải bổ sung bằng chứng trước khi ghi hoàn tất.

## Phụ thuộc và phạm vi

- ACC-W01, W03, W04, W05, W07, W08 đã đủ đầu vào để bắt đầu. ACC-W02 dùng cơ
  chế mở link của W01. Không buộc các việc này chờ Media hoặc toàn STEP-3.
- ACC-W06 có thể chuẩn bị thiết kế, nhưng mô hình quyền vận hành, chuyển trạng
  thái và audit thuộc [OQ-011](../../project/open-questions.md#oq-011) cần xác
  nhận trước khi làm phần ghi. Phân công người phát triển không tự cấp quyền
  vận hành hoặc chọn người ký nghiệm thu.
- ACC-W09 là điểm nghiệm thu xuyên bốn service, chờ các task Identity,
  S3-12, COM-W05 và V1-MEDIA-05. Mỗi thẻ có tiêu chí và người review riêng;
  thêm thẻ không tự chuyển chúng sang đang làm/hoàn tất.
- Không thêm yêu cầu tự xóa tài khoản, trang quản trị, avatar, đổi username/email,
  provider email công khai, callback delivered/bounced, AI hoặc dịch vụ mới.
  Backup/khôi phục giữ sau v1 theo DEC-156.
- `expectedVersion` hồ sơ, whitelist locale/timezone và giới hạn tần suất bổ
  sung vẫn là đề xuất/câu hỏi hiện có; không tự chuyển thành điều kiện bắt buộc.

## Nối với mã gap cũ

| Gap/tiêu chí | Cách theo dõi sau rà soát |
|---|---|
| ACC-GAP-01/02/05 | Phần API/worker đã có E4-01/S3-04; UI theo W01/W02, nghiệm thu phần còn thiếu theo W09 |
| ACC-GAP-03 | Dùng link đã có API; phần trình duyệt theo W01/W02 |
| ACC-GAP-04/07 | W05, phối hợp hồ sơ W03 |
| ACC-GAP-06 | Giới hạn tần suất bổ sung vẫn hoãn theo DEC-089 |
| UC-ACC-12, DATA-GAP-02 | W06; bằng chứng tin phòng/Media bổ sung ở W09 |
| DATA-GAP-03/06 | W07 chỉ xử lý dữ liệu/audit thuộc Identity; phần service khác và log hạ tầng cần theo dõi riêng |
| Key ring/certificate email | W08; không lặp lại kiểm chứng SMTP/backend đã đạt ở S3-04 |
