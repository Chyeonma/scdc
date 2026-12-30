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

**Hiện trạng ngày 30/12/2026**

Cùng một tính năng đang được sắp xếp theo nhiều cách. Identity dồn đăng ký, đăng nhập, phiên và hồ sơ vào `Application/Accounts`. Community chia theo tính năng nhưng các lớp điều phối tạo kênh nằm rải rác. Messaging đặt các ca sử dụng ngay ở thư mục gốc của Application.

- Trong Identity, controller nằm ở cả `Api/Accounts` và `Api/Controllers`. `IdentityDbContext` quản lý cả tài khoản, phiên, email và outbox nhưng nằm trong `Infrastructure/Accounts`.
- [Probe của Messaging](https://github.com/Chyeonma/scdc/blob/22382f3fd819a0882ad8f28117242729bc0ce6a5/services/Messaging/SCDC.Messaging.Api/InternalRpc/MessagingControlEndpoints.cs#L16-L26) mở kết nối PostgreSQL và chạy SQL ngay trong API.
- Hai file test migration Identity nằm trong `tests/SCDC.Api.Tests/Community`. Bản build phụ thuộc trực tiếp vào `.proto` và chính sách văn bản trong `docs/`. WebClient gộp quản lý phiên, API tài khoản và tin nhắn trong `src/api.js`.

**Phạm vi đề xuất**

1. Thống nhất quy ước thư mục, namespace và trách nhiệm từng tầng. Lập bảng vị trí hiện tại và vị trí đích, dùng Identity làm mẫu rồi đối chiếu với Community, Messaging, Media và Moderation theo đặc thù từng dịch vụ.
2. Tách phần truy cập dữ liệu khỏi API. Quy định nơi quản lý hợp đồng, tài nguyên dùng khi build, dữ liệu test và code dùng chung. Sắp xếp WebClient theo tính năng và kiểm tra các thành phần cũ trước khi loại bỏ.
3. Chia thay đổi thành từng PR nhỏ sau khi thống nhất phương án. Việc cấu hình môi trường theo dõi ở ISSUE-003.

**Tiêu chí hoàn thành**

- Mỗi tính năng có nơi quản lý rõ ràng. Nhóm test Identity bao gồm cả migration quyền truy cập và email, chạy được độc lập với nhóm test Community.
- Build từng service và WebClient, test hợp đồng, test tích hợp và CI đều đạt. Cập nhật đường dẫn Dockerfile, script và tài liệu cùng đợt di chuyển.
- Giữ tương thích API, dữ liệu, khóa và cursor hiện có. Các service tiếp tục sở hữu database riêng.

## ISSUE-003 · Đơn giản hóa môi trường chạy và ngăn lỗi 502 của Identity trên máy phát triển

**Hiện tượng ngày 30/12/2026**

Qua cổng 3000, Nginx trả 200 ở `/healthz` nhưng `/api/v1/health/identity/access` trả 502. Identity khởi động lại liên tục. Kiểm tra quyền truy cập của Community và Messaging trả 503.

**Nguyên nhân và các điểm dễ cấu hình nhầm**

- Khi chỉ nạp [compose.yaml](https://github.com/Chyeonma/scdc/blob/22382f3fd819a0882ad8f28117242729bc0ce6a5/compose.yaml#L19-L52), Identity dùng HTTP local và thiếu chứng thư bảo vệ khóa email. .NET mặc định chạy Production nên từ chối khởi động, kể cả khi SMTP tắt. Make mặc định nạp thêm cấu hình Development.
- Cờ `DEV` đồng thời chi phối cách build, cổng debug và token thử. Vite mặc định chuyển API tài khoản và cộng đồng đến cổng Messaging. `make config` và `make preflight` cùng gọi `init`, có thể tạo file hoặc secret.
- Compose cấp thêm secret database Messaging cho Identity và Community. Stack kiểm thử gateway cấp riêng theo từng service.

**Phạm vi đề xuất**

1. Chuẩn hóa hai luồng sử dụng hằng ngày là Development và Testing/CI với dữ liệu cô lập. Tài liệu hóa yêu cầu Production và giữ các ca kiểm thử Staging. Tách SMTP, Media, Moderation, Sample, preview, migration và rollback thành tùy chọn hoặc công cụ có mục đích rõ ràng.
2. Quy định nguồn và thứ tự ghi đè cho từng nhóm cấu hình. Bỏ biến lỗi thời sau khi đối chiếu, chỉ cấp secret cần thiết cho từng service và tách bước khởi tạo khỏi bước kiểm tra.
3. Cung cấp một cách chạy local thống nhất qua gateway. Phát hiện cấu hình hoặc phiên bản schema không phù hợp trước khi dừng ứng dụng đang phục vụ.

**Tiêu chí hoàn thành**

- Từ máy mới, làm theo hướng dẫn dev để chạy được stack. Ba endpoint kiểm tra quyền truy cập trả 200. Đăng nhập qua gateway và Vite tới đúng Identity, không còn 502.
- Kiểm tra cấu hình và schema không tạo secret, không sửa dữ liệu, không dừng service và không in giá trị nhạy cảm. Test tự động xác nhận mỗi API chỉ nhận secret database của mình.
- CI dùng database và volume riêng. Các ca thử ngoài Development vẫn từ chối HTTP hoặc thiếu chứng thư. SMTP thật và token thử chỉ bật theo lựa chọn được ghi rõ.
