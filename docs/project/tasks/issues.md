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

**Mục tiêu của đồ án**

Nhóm chỉ duy trì hai môi trường. **Development** dùng chung cho lập trình và demo trên máy cá nhân, giữ dữ liệu qua các lần chạy. **Testing** dùng cho kiểm thử cục bộ và CI, tách dữ liệu khỏi Development. Không xây dựng hạ tầng Staging hay Production. Giữ các bài kiểm thử mô phỏng hai cấu hình này để phát hiện lỗi bảo mật.

**Hiện tượng ghi nhận ngày 30/12/2026**

Qua cổng 3000, Nginx trả 200 ở `/healthz` nhưng `/api/v1/health/identity/access` trả 502. Identity khởi động lại liên tục. Kiểm tra quyền của Community và Messaging trả 503. Khi chẩn đoán cần kiểm tra cả ba API vì `/healthz` chỉ xác nhận Nginx đang phục vụ.

**Đối chiếu cấu hình trên [main tại 4db677f](https://github.com/Chyeonma/scdc/commit/4db677f046e7a49d2af7069c52a950717b3af01a)**

- Khi chỉ nạp `compose.yaml`, .NET mặc định chạy Production. Identity dùng `http://localhost:3000` cho liên kết email và thiếu chứng thư bảo vệ khóa email. Cấu hình này [khiến Identity từ chối khởi động](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/services/Identity/SCDC.Identity.Infrastructure/Email/IdentityEmailModule.cs#L20-L34) kể cả khi tắt SMTP. Cổng HTTPS `3443` mới của gateway không thay đổi cấu hình email. Luồng dev nạp thêm `compose.dev.yaml` để chọn Development.
- [Vite](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/clients/WebClient/vite.config.js#L4-L20) mặc định dùng cùng cổng 3000 với gateway và chuyển API chung tới `5026`. Compose dev đã bỏ cổng này. Lỗi định tuyến Vite có thể xảy ra ngay cả khi Identity chạy bình thường.
- Tại thời điểm phát hiện, `DEV` chi phối build, cổng debug và token thử. Development tự bật Moderation và có thể tải mô hình khi chạy lần đầu. Media dùng LiveKit Cloud khi bật riêng. Identity và Community còn nhận thêm `messaging_database_password` trong [Compose](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/compose.yaml#L20-L48).
- Đã có `python ops/compose.py init` cho Windows. Tuy vậy, `make config` và `make preflight` vẫn gọi `init`. Trong [luồng khởi động](https://github.com/Chyeonma/scdc/blob/4db677f046e7a49d2af7069c52a950717b3af01a/ops/compose.py#L158-L189), `up` dừng ứng dụng trước khi kiểm tra schema. `setup` và `migrate` còn mã hóa nội dung tin nhắn và lịch sử chỉnh sửa cũ.

**Phạm vi xử lý**

1. Dùng chung [bộ điều phối Python](../../../ops/compose.py) cho Make và PowerShell. Các lệnh khởi chạy nạp Development, kể cả khi dùng lại image. Tách lệnh `test` sang trình chạy gateway riêng. Ghi rõ thứ tự ghi đè cấu hình và cách thay thế cờ `DEV=0` cũ.
2. Development mặc định chạy chín dịch vụ. Chỉ bật kiểm duyệt và gửi ảnh khi chọn `SCDC_MODERATION=1`. Media, SMTP thật, token thử, Sample và Community preview là các tùy chọn cho demo. Tài liệu hướng dẫn bật từng tính năng và giữ dữ liệu demo.
3. Testing dùng project Compose, database, secret và volume riêng cho từng lần chạy tích hợp. Kiểm tra gateway và Vite qua `make test` hoặc `python ops/compose.py test`. Giữ các bộ test chuyên biệt và quy trình chọn job CI. Không dùng cờ tính năng, secret hay file nội suy của phiên dev để dựng stack gateway thử.
4. Đặt Vite ở `5173`, chuyển tiếp API, Swagger và WebSocket qua gateway `3000`, kể cả Media khi bật. Gateway chờ Identity sẵn sàng. Mỗi API chỉ nhận mật khẩu database của mình.
5. Phân biệt khởi tạo mới và nâng cấp. Với hệ thống đang chạy, kiểm tra cấu hình, khóa và phiên bản schema trước khi dừng dịch vụ. Kiểm tra lại sau migration trước khi cho phép ghi. Tách khởi tạo secret, tải mô hình, migration và rollback khỏi các lệnh kiểm tra.
6. Tinh gọn cấu hình Development. Dùng [`.env.example`](../../../.env.example) làm mẫu cho `.env` ở gốc. Chuyển các biến của ba API khi chạy Development, WebClient khi bật Sample và hai trường hợp rollback vào đúng file Compose. Giữ cấu hình riêng cho từng dịch vụ, công cụ quản trị, preview và thông tin xác thực.

**Tiêu chí hoàn thành**

- Development chạy được trên máy mới mà không cần tải mô hình, cấu hình LiveKit hay SMTP. Demo dùng lại stack này. Qua gateway, `/api/v1/health/identity/access`, `/api/v1/health/community/access` và `/api/v1/health/access` đều trả 200. Đăng nhập, refresh cookie HttpOnly và SignalR hoạt động qua cả gateway và Vite.
- Gộp sáu file env nhỏ của Development, Sample và rollback vào YAML. Người chạy chín dịch vụ mặc định chỉ cần một file `.env` cá nhân. Trên máy mới, `init` tạo `.env` theo mẫu và lưu khóa Community ngoài repo. Chạy lại không ghi đè file, đổi khóa hay làm mất khả năng dùng `COMMUNITY_OPERATION_KEY` cũ.
- Đặt cờ Moderation, Media, Sample, token thử và địa chỉ kiểm tra một lần trong `.env` dùng được cho cả Make và Python. Lệnh hoặc biến terminal được ưu tiên, kể cả khi tắt bằng `0` hoặc `false`. SMTP luôn tắt token thử. Hai cấu hình rollback vẫn chọn đúng image và database nguồn.
- Testing chạy khi Development đang phục vụ, không thay đổi các container hay volume dev. Lệnh `test` tự dọn project và volume thử. Bộ kiểm thử thông thường không cần mô hình, SMTP hay LiveKit thật. Có ca bật riêng Moderation, bật riêng Media và tắt cả hai.
- Token thử chỉ được bật rõ ràng trên host .NET Development khi SMTP tắt. Ngoài Development, Identity từ chối HTTP và chứng thư bị thiếu. Kiểm thử bảo mật vẫn chạy trong Testing.
- `config` và `preflight` không tạo secret, tải mô hình, sửa dữ liệu, dừng dịch vụ hay in giá trị nhạy cảm. Test xác nhận quyền truy cập secret của từng API và phát hiện cấu hình hoặc checksum sai trước khi dừng.
- Nâng cấp trên bản sao dữ liệu cũ giữ nguyên volume và khóa `content-v1.key` nếu đã có. Đọc được tin nhắn và lịch sử chỉnh sửa sau migration. Nếu migration thất bại, các dịch vụ ghi vẫn dừng.

**Kết quả trên nhánh `fix/issue-003-dev-environment`**

- Dùng `doctor` để kiểm tra máy, `setup` để tự tạo cấu hình còn thiếu, dựng stack và kiểm tra kết nối. Make và Python dùng chung luồng này. `check` chờ tối đa 45 giây cho mỗi URL và yêu cầu HTTP 200.
- Có thể build hoặc xem log riêng một dịch vụ, chạy `test-backend` và `test-frontend` độc lập. `preview-up` và `preview-down` quản lý Community trên project riêng. Đã sửa lỗi khởi tạo database preview từ volume trống.
- Xem [hướng dẫn Development và Testing](../../guides/development.md#setup), [kết quả ban đầu về dữ liệu và nâng cấp](../../records/verification/environment/issue-003-2027-01-01.md) và [lần kiểm tra lại cùng ISSUE-004](../../records/verification/environment/issue-004-2027-01-01.md).

## ISSUE-004 · Chuẩn hóa cấu hình dịch vụ và hạ tầng

**Tiếp nối [ISSUE-003 tại 7d4121a](https://github.com/Chyeonma/scdc/commit/7d4121a672aff0f46d7b04015c38582b906f91ab)**

ISSUE-003 đã thống nhất cách chạy Development và Testing. Khi lập trình hoặc demo, thành viên có thể lưu tùy chọn trong một file `.env` ở gốc. ISSUE-004 giúp người sửa code biết mỗi tham số được khai báo ở đâu, dịch vụ nào đọc nó và giá trị nào có hiệu lực khi chạy.

**Hiện trạng trước khi xử lý**

- Identity, Community và Messaging dùng cả `appsettings.json` và `compose.env`. Một số giá trị JWT xuất hiện ở nhiều nơi. Riêng Messaging có `appsettings.Development.json` cho CORS và Redis khi debug trực tiếp.
- Media đặt một số giá trị mặc định trong C#. Moderation đọc cấu hình từ Dockerfile và mã Python. WebClient nhận cờ Media khi build, còn Nginx đọc địa chỉ dịch vụ khi container khởi động.
- File env của PostgreSQL nằm cạnh SQL và script trong `database/`, tham số Redis nằm trong `compose.yaml`, còn Collector và OpenObserve đã có thư mục riêng trong `ops/`.

**Phạm vi xử lý**

1. Lập bảng tra cứu cấu hình cho từng API, WebClient, Moderation, Sample và hạ tầng. Ghi nơi khai báo chính, giá trị mặc định, cách ghi đè, nơi sử dụng và khi nào cần build lại hoặc tạo lại container. Chỉ ghi tên và đường dẫn của secret.
2. Giữ `.env.example` làm mẫu chung cho Development. Chuẩn hóa tên và nhóm biến trong `compose.env` của từng dịch vụ theo xác thực, database, Redis, RPC, lưu trữ và telemetry. Giữ chính sách nghiệp vụ trong cấu hình ứng dụng. Với Media và Moderation, chỉ tách các tham số thực sự cần điều chỉnh sang `appsettings.json` hoặc `config.py`.
3. Rà soát các giá trị lặp giữa JSON, YAML, Dockerfile và code. Trước khi bỏ một khai báo, kiểm tra cả chạy qua Compose và debug trực tiếp, đặc biệt là JWT, CORS và Redis. Giữ cách bật Media khi build WebClient và định tuyến qua gateway.
4. Chuyển cấu hình vận hành PostgreSQL sang `ops/postgres/`, tách tham số Redis vào `ops/redis/redis.conf`. Giữ schema, migration, seed và phân quyền dữ liệu trong `database/`. Cập nhật các đường dẫn trong Compose, script, test và tài liệu. Giữ riêng quyền của API, công cụ quản trị, preview và rollback.
5. Cập nhật [hướng dẫn cấu hình](../../../ops/README.md#service-configuration) và [hướng dẫn phát triển](../../guides/development.md#setup). Giữ hai môi trường, các lệnh Make và Python hiện có, tên project, volume và khóa đã cấp. Việc tổ chức lại các tầng mã nguồn và hợp đồng thuộc ISSUE-002.

**Tiêu chí hoàn thành**

- Có thể tra được nơi đổi thời hạn token, endpoint Redis, cổng gateway, giới hạn bộ nhớ Redis và cờ Media. Các biến đổi tên có hướng dẫn chuyển đổi. Không cần thêm file cấu hình cá nhân để chạy chín dịch vụ mặc định.
- Có kiểm thử đối chiếu cấu hình trước và sau khi sắp xếp lại cho stack mặc định, Moderation, Media, Sample, SMTP, preview và rollback. Giá trị terminal vẫn ghi đè `.env`, kể cả `0` và `false`. SMTP vẫn tắt token thử.
- Trên Docker, `init`, `config`, `setup`, `preflight`, `up` và `check` đạt với dữ liệu mới và khi dùng lại volume. Ba API kiểm tra quyền trả 200. Đăng nhập, refresh cookie và SignalR hoạt động qua gateway và Vite.
- Testing chạy độc lập, tự dọn tài nguyên thử và giữ nguyên dữ liệu Development. Mỗi API chỉ nhận mật khẩu database của mình. Kiểm thử xác nhận cấu hình sai bị chặn trước khi dừng dịch vụ và đầu ra không lộ secret.

**Kết quả triển khai trên cùng nhánh**

- [Bảng tra cứu cấu hình](../../../ops/README.md#service-configuration) ghi rõ nơi sửa, cách ghi đè và khi nào cần build. Thành viên dùng lại `.env` hiện có. Các biến trong mẫu giữ nguyên tên.
- Tách JWT, phiên Redis và telemetry theo nhóm dịch vụ sử dụng. Media đọc thời gian chờ từ [appsettings.json](../../../services/Media/SCDC.Media.Api/appsettings.json). Moderation đọc giới hạn xử lý từ [config.py](../../../services/Moderation/config.py).
- Chuyển cấu hình container PostgreSQL sang [ops/postgres](../../../ops/postgres) và tham số Redis sang [redis.conf](../../../ops/redis/redis.conf). Giữ SQL, migration, seed và phân quyền trong `database/`. Xem [đường dẫn thay thế cho các file cũ](../../../ops/README.md#khởi-chạy-và-cập-nhật) nếu có override riêng.
- Đã kiểm tra chín tổ hợp Compose, khởi tạo mới, dùng lại dữ liệu, chạy Testing song song và preview. Xem [kết quả và giới hạn kiểm thử](../../records/verification/environment/issue-004-2027-01-01.md).
