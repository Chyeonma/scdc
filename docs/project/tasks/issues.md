# Các vấn đề phát sinh

File này giữ nội dung các thẻ `ISSUE-…`, đồng bộ một chiều bằng cùng công cụ với task STEP. Thẻ mới vào cột **Issue (Vấn đề phát sinh)**, cấu hình qua `TRELLO_ISSUE_LIST_ID`; cột, người nhận và hạn của thẻ đã có tiếp tục quản lý trên Trello. Không tạo nhãn STEP cho file này.

## ISSUE-001 · CI chạy test quá lâu cho thay đổi nhỏ

- Phát hiện: 2026-11-28, khi đưa riêng một tài liệu Markdown lên main qua [PR #57](https://github.com/Chyeonma/scdc/pull/57).
- Hiện tượng: Backend chạy 6 phút 25 giây, riêng test 5 phút 21 giây; chuyển database 1 phút 7 giây, Frontend 9 giây. Tác giả chỉ sửa tài liệu vẫn phải chờ toàn bộ trước khi merge. [Lần chạy làm bằng chứng](https://github.com/Chyeonma/scdc/actions/runs/46132372510).
- Nguyên nhân: workflow chưa chọn job theo file thay đổi; check tổng hợp CI bắt buộc cả ba job thành công ở mọi PR và main push.
- Ảnh hưởng: phản hồi chậm cho thay đổi tài liệu/giao diện, sử dụng runner cho các kiểm tra không liên quan; chạy lại sau merge tiếp tục phát sinh công việc dư.
- Hướng xử lý: phân loại bằng Git diff đầy đủ; Markdown thuần chỉ chạy kiểm tra nhẹ; frontend chạy test/build frontend; backend chạy toàn bộ backend hiện có; database/migrator chạy thêm chuyển dữ liệu. Hợp đồng dùng chung, fixture, workflow và đường dẫn không xác định chạy đầy đủ. Giữ check CI bắt buộc và từ chối khi job cần thiết thất bại, bị hủy hoặc bị bỏ qua sai.
- Xong khi: kiểm thử bộ phân loại và cổng CI đạt; chứng minh PR tài liệu không chạy các job nặng, thay đổi backend vẫn cần backend và lỗi bắt buộc vẫn chặn merge. Đo thời gian trước/sau trên GitHub, giữ lệnh chạy đầy đủ thủ công.
- Kết quả: đang triển khai và kiểm chứng; chưa tự chuyển thẻ sang Hoàn tất. Hướng dẫn cập nhật tại [CI](../../guides/continuous-integration.md).

## ISSUE-002 · Thống nhất cách tổ chức code, hợp đồng và test giữa các service

**Hiện trạng trên [main tại 4db677f](https://github.com/Chyeonma/scdc/commit/4db677f046e7a49d2af7069c52a950717b3af01a)**

Các service chia thư mục theo những quy ước khác nhau. Khi sửa một tính năng, người làm khó xác định nơi đặt nghiệp vụ, mã truy cập dữ liệu và test tương ứng.

- Identity gom đăng ký, đăng nhập, phiên và hồ sơ vào `Application/Accounts`. Controller nằm ở cả `Api/Accounts` và `Api/Controllers`. `IdentityDbContext` nằm trong `Infrastructure/Accounts` dù còn quản lý email và outbox. Ở Community, các lớp điều phối tạo kênh nằm rải rác.
- Messaging đặt thêm 10 file về tin nhắn trong phòng và biểu cảm ngay tại thư mục gốc `SCDC.Messaging.Application`. [Hàm kiểm tra trạng thái của Messaging](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/services/Messaging/SCDC.Messaging.Api/InternalRpc/MessagingControlEndpoints.cs#L16-L26) vẫn mở kết nối PostgreSQL và chạy SQL trong API.
- `IdentityAccessMigrationTests.cs` và `IdentityEmailMigrationTests.cs` cùng thuộc lớp `CommunityMigrationTests` trong namespace `SCDC.Api.Tests.Community`. [CI phân nhóm theo tên đầy đủ của test](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/scripts/test_backend.py#L39-L49), nên chỉ đổi thư mục vẫn để hai nhóm test này chạy cùng Community.
- Build còn đọc `.proto` từ `docs/contracts/grpc/` và nhúng `docs/fixtures/text-policy.json`. WebClient gộp quản lý phiên, làm mới token bằng cookie HttpOnly, đồng bộ giữa các tab và API tài khoản, tin nhắn trong `src/api.js`.

**Phạm vi xử lý**

1. Lập bảng vị trí hiện tại và vị trí đích cho từng tính năng, namespace, test và tài nguyên build. Dùng Identity làm mẫu cho các tầng Api, Application, Domain và Infrastructure của .NET. Áp dụng cho Community, Messaging và Media. Ghi riêng cách tổ chức API, mô hình và test của Moderation theo Python.
2. Chuyển truy vấn của `Probe` sang Infrastructure. Nhóm các ca sử dụng theo tính năng và giữ rõ trách nhiệm khi gửi tin phòng. Identity xác nhận phiên, Community cấp quyền truy cập kênh, Moderation phân loại nội dung khi được bật, Messaging áp dụng chính sách và lưu tin. Giữ mã hóa và chuyển đổi dữ liệu trong Infrastructure của Messaging.
3. Tách quản lý phiên và lớp gọi HTTP của WebClient khỏi API từng tính năng. Rà nơi sử dụng trước khi bỏ mã cũ. Xác định nơi quản lý hợp đồng, chính sách văn bản, dữ liệu test và mã dùng chung. Chia thành các PR nhỏ, cập nhật Dockerfile, đường dẫn build, script và tài liệu trong cùng PR với phần di chuyển.

**Tiêu chí hoàn thành**

- Chạy được hai bộ test migration trong nhóm Identity mà không cần chạy nhóm Community. Đối chiếu danh sách test với kết quả CI để xác nhận mỗi test chạy đúng một lần và đúng nhóm.
- Build từng service và WebClient thành công. Test hợp đồng, tích hợp và CI đạt, bao gồm cấp quyền qua gRPC, gửi tin phòng, kiểm duyệt ảnh, cập nhật qua SignalR và làm mới phiên giữa các tab.
- API, dữ liệu, khóa mã hóa và cursor cũ vẫn dùng được. Identity, Community, Messaging và Media tiếp tục dùng database riêng. Các thay đổi về cách chạy và cấp secret thuộc ISSUE-003.

## ISSUE-003 · Đơn giản hóa môi trường chạy và ngăn lỗi 502 của Identity trên máy phát triển

**Hiện tượng ghi nhận ngày 30/12/2026**

Qua cổng 3000, Nginx trả 200 ở `/healthz` nhưng `/api/v1/health/identity/access` trả 502. Identity khởi động lại liên tục. Kiểm tra quyền của Community và Messaging trả 503. Khi chẩn đoán cần kiểm tra cả ba API vì `/healthz` chỉ xác nhận Nginx đang phục vụ.

**Đối chiếu cấu hình trên [main tại 4db677f](https://github.com/Chyeonma/scdc/commit/4db677f046e7a49d2af7069c52a950717b3af01a)**

- Khi chỉ nạp `compose.yaml`, .NET mặc định chạy Production. Identity dùng `http://localhost:3000` cho liên kết email và thiếu chứng thư bảo vệ khóa email. Cấu hình này [khiến Identity từ chối khởi động](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/services/Identity/SCDC.Identity.Infrastructure/Email/IdentityEmailModule.cs#L20-L34) kể cả khi tắt SMTP. Cổng HTTPS `3443` mới của gateway không thay đổi cấu hình email. Luồng dev nạp thêm `compose.dev.yaml` để chọn Development.
- [Vite](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/clients/WebClient/vite.config.js#L4-L20) mặc định dùng cùng cổng 3000 với gateway và chuyển API chung tới `5026`. Compose dev đã bỏ cổng này. Lỗi định tuyến Vite có thể xảy ra ngay cả khi Identity chạy bình thường.
- `DEV` vẫn chi phối build, cổng debug và token thử. Dev mặc định bật Moderation và có thể tải mô hình khi chạy lần đầu. Media dùng LiveKit Cloud khi được bật riêng. Identity và Community vẫn nhận thêm `messaging_database_password` trong [Compose](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/compose.yaml#L20-L48).
- Đã có `python ops/compose.py init` cho Windows. Tuy vậy, `make config` và `make preflight` vẫn gọi `init`. Trong [luồng khởi động](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/ops/compose.py#L158-L189), `up` dừng ứng dụng trước khi kiểm tra schema. `setup` và `migrate` còn mã hóa nội dung tin nhắn và lịch sử chỉnh sửa cũ.

**Phạm vi xử lý**

1. Thống nhất hướng dẫn Development và Testing/CI cho Make và Python. Ghi rõ nguồn và thứ tự ghi đè cấu hình, loại bỏ biến đã xác nhận không còn dùng. Tài liệu hóa yêu cầu Production và giữ kiểm thử Staging. Nêu cách tắt AI (`SCDC_MODERATION=0`), bật Media (`MEDIA_CLOUD=1` với Make, `SCDC_MEDIA_CLOUD=1` với Python) và chọn SMTP, token thử, Sample, preview. Tách chuẩn bị mô hình, khởi tạo secret, migration và rollback khỏi các lệnh kiểm tra.
2. Dùng gateway làm đầu vào chung. Đặt Vite ở `5173`, chuyển tiếp API và WebSocket qua gateway `3000`, kể cả Media khi bật. Cập nhật hướng dẫn còn dùng `5026`. Kiểm tra đăng nhập và làm mới phiên với cookie HttpOnly qua cả hai đường truy cập.
3. Với hệ thống đang chạy, kiểm tra cấu hình, khóa cần thiết và phiên bản schema trước khi dừng dịch vụ. Phân biệt máy mới với máy đã có dữ liệu. Giữ bước kiểm tra sau migration trước khi cho phép ghi lại. Cập nhật [test thứ tự thao tác](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/scripts/tests/test_compose_operations.py#L93-L140) cho cả trường hợp kiểm tra sớm thất bại và migration thất bại.

**Tiêu chí hoàn thành**

- Máy mới chạy được theo hướng dẫn dev. Qua gateway, `/api/v1/health/identity/access`, `/api/v1/health/community/access` và `/api/v1/health/access` đều trả 200. Đăng nhập, làm mới phiên và kết nối SignalR qua gateway và Vite thành công.
- `config` và `preflight` không tạo secret, tải mô hình, sửa dữ liệu, dừng dịch vụ hay in giá trị nhạy cảm. Test xác nhận mỗi API chỉ nhận secret database của mình. Cấu hình hoặc schema không phù hợp được báo trước khi dừng hệ thống đang phục vụ.
- Nâng cấp trên bản sao dữ liệu cũ giữ nguyên volume và khóa `content-v1.key` nếu đã có. Sau migration, đọc được tin nhắn và lịch sử chỉnh sửa cũ. Nếu migration thất bại, các dịch vụ ghi dữ liệu vẫn dừng.
- CI dùng database và volume riêng, chạy được các test thông thường mà không cần tải mô hình hay dùng LiveKit Cloud thật. Có ca kiểm tra bật/tắt Moderation và bật Media riêng. SMTP thật và token thử chỉ bật khi được chọn rõ ràng. Ngoài Development, Identity vẫn từ chối địa chỉ HTTP hoặc thiếu chứng thư.
