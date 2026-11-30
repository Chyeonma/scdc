# STEP-4 — Tính năng trên kiến trúc mới

Thẻ Trello của [STEP-4](../planning.md#step-4). Cách đồng bộ xem [README](README.md).

Đã công bố 15 thẻ Community/Media theo yêu cầu ngày 2026-11-25. Bổ sung 9 thẻ Identity `ACC-W01` đến `ACC-W09` ngày 2026-11-29 theo [hồ sơ rà soát](../../records/planning/identity-step-4-audit-2026-11-29.md); tổng cộng 24 thẻ. Nội dung được đồng bộ lên Trello sau khi merge vào main; chưa tự chuyển trạng thái thẻ.

Mã `COM-W` và `V1-MEDIA` dùng lại trong [kế hoạch](../planning.md#community-work-items); `ACC-W` theo [đặc tả tài khoản](../../features/accounts/README.md). Community/Media áp dụng phụ thuộc ghi trên từng thẻ; [E4-06](../../records/planning/community-e4-06-audit-2026-11-30.md) làm rõ backend COM-W09/W10 không phải chờ tích hợp Media. Các thẻ Identity ghi phụ thuộc riêng: phần đủ đầu vào có thể làm ngay sau S3-02/S3-03, không chờ Media; nghiệm thu xuyên bốn service nằm ở ACC-W09, người dùng tự thực hiện theo yêu cầu riêng. Giao diện với dữ liệu giả và rà hợp đồng Community/Media nằm ở [việc làm sớm](step-4-early.md). Mobile, thông báo, gửi file và AI chưa có task triển khai trong file này.

Rà lại ở buổi S3-12: đối chiếu phụ thuộc trong [kế hoạch](../planning.md#step-4) với các task hiện hành, dùng permit, fence và transaction cục bộ theo STEP-2; không khôi phục transaction xuyên service.

## ACC-W01 · Đăng ký, mở link xác minh và gửi lại email trên WebClient
- Nhãn: feat, UI/UX
- Người làm: Vg · Review: Thái
- Đầu ra: hoàn thiện ACC-S01/S03 và `/auth/verify#token=…` theo [đăng ký](../../features/accounts/registration-verification.md#flows) và [link trình duyệt](../../features/accounts/email-links.md#browser-links). Đăng ký chuyển tới trạng thái chờ xác minh; đăng nhập gặp `Identity.EmailNotVerified` có đường tới gửi lại/xác minh/khôi phục. Nối endpoint gửi lại đã có, không viết lại worker hoặc tự xác minh bằng token Development.
- Xong khi: mở link chỉ hiển thị trang, bấm Xác minh mới POST; token được đọc vào RAM rồi xóa khỏi URL, không vào storage/log/analytics, áp dụng `no-referrer`. Link thiếu, sai, hết hạn, đã dùng hoặc bị thay có thông báo và đường yêu cầu lại. Gửi lại có trạng thái chờ 60 giây, phản hồi chung theo API, không suy đoán hộp thư đã nhận. Thành công về đăng nhập, chưa tự cấp phiên. Có kiểm thử trình duyệt với token Development tắt; AC-ACC-01, 05, 07, 14, 19–21 được đối chiếu theo phạm vi.
- Phụ thuộc: S3-02/S3-03, E4-01, S3-04 đã hoàn tất. Có thể bắt đầu ngay; không chờ Media. Bằng chứng API/SMTP cũ không thay cho nghiệm thu giao diện này.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #68.** Bỏ tự xác minh Development, thêm chờ/gửi lại và trang xác minh có thao tác xác nhận; xử lý link mới cùng tab, response cũ và phiên của tài khoản khác. 11/11 browser qua gateway/API/database thử với token Development tắt; 89/89 unit frontend, 96/96 test công cụ và build đạt. [Hồ sơ ACC-W01](../../records/verification/authentication/acc-w01-2026-11-29.md) phân biệt fixture token với nhận Gmail thật; nghiệm thu tích hợp toàn bộ ở ACC-W09.

## ACC-W02 · Hoàn thiện khôi phục và trang đặt lại mật khẩu
- Nhãn: feat, UI/UX
- Người làm: Vg · Review: Thái
- Đầu ra: nối form quên mật khẩu hiện có và `/auth/reset#token=…` với API Identity theo [khôi phục mật khẩu](../../features/accounts/password-recovery.md#flows). Dùng cùng cơ chế đọc/xóa token URL của ACC-W01; có nhập/xác nhận mật khẩu, validation theo trường, đang gửi, thành công, link không dùng được và yêu cầu lại.
- Xong khi: GET không reset; chỉ POST khi người dùng gửi mật khẩu hợp lệ; lỗi validation không làm mất token còn dùng được. Xử lý 202 đang fencing và lỗi mạng theo trạng thái thực, không báo hoàn tất hoặc tự phát lại mutation khi chưa rõ kết quả. Reset xong không tự xác minh hay đăng nhập; về đăng nhập, phiên cũ không được dùng lại, bao gồm phiên đang mở trên trang reset. Kiểm chứng tài khoản đã/chưa xác minh, link sai mục đích/hết hạn/dùng lại và hai loại token độc lập; AC-ACC-10, 14, 15, 19–21.
- Phụ thuộc: ACC-W01 (cơ chế mở link), E4-01, S3-04; không chờ Media. API đặt lại và gửi Gmail đã có, công việc chính là nối và kiểm chứng luồng trình duyệt.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #68.** Trang reset xử lý token, validation, phiên cũ và kết quả 202/không rõ; không tự POST lại hoặc xóa login mới từ response cũ. 23/23 browser Identity (12 ca reset), 96/96 unit frontend và build đạt. [Hồ sơ ACC-W02](../../records/verification/authentication/acc-w02-2026-11-29.md) ghi rõ API thật/fixture và ca lỗi mô phỏng; nghiệm thu tích hợp ở ACC-W09.

## ACC-W03 · Hoàn thiện hồ sơ riêng và kiểm chứng thông tin công khai
- Nhãn: feat, UI/UX
- Người làm: Vg · Review: Sáng
- Đầu ra: hoàn thiện [ACC-S06](../../features/accounts/profile.md#contracts): cho sửa `locale`, hiển thị username/email chỉ đọc, giữ bản đang sửa khi lưu lỗi và cập nhật giá trị server trả về. Giữ phạm vi trường hiện hành; không thêm đổi email/username hoặc avatar.
- Xong khi: đọc lại sau PATCH và reload xác nhận đúng displayName/bio/locale/timezone; hai tài khoản trùng tên vẫn phân biệt bằng ID/username. Tìm người, public summary và tác giả trong DM/Community không lộ email riêng; sửa chỉ tác động tài khoản của người gọi. Có kiểm thử qua API và trình duyệt cho AC-ACC-03, 08, 17 và TC-ACC-05/15.
- Phụ thuộc: S3-02/S3-03 và hợp đồng hồ sơ hiện tại. Có thể bắt đầu ngay; ca biên validation phối hợp ACC-W05.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #68.** Form có locale, username/email chỉ đọc, giữ draft lỗi và áp giá trị server; PATCH gắn actor và không tự replay. 29/29 browser Identity (6 ca hồ sơ), 98/98 unit frontend và build đạt, gồm riêng tư trên tìm người/DM/Community và đổi actor khi lưu. [Hồ sơ ACC-W03](../../records/verification/authentication/acc-w03-2026-11-29.md); validation biên tiếp tục ACC-W05.

## ACC-W04 · Hoàn thiện giao diện đổi mật khẩu và quản lý phiên
- Nhãn: feat, UI/UX
- Người làm: Vg · Review: Sáng
- Đầu ra: hoàn thiện [ACC-S05/S07 và trạng thái phiên](../../features/accounts/sessions.md#contracts): sau đổi mật khẩu thành công chủ động kết thúc phiên client, đóng kết nối/dọn dữ liệu của tài khoản cũ và yêu cầu đăng nhập lại. Thu hồi phiên hiện tại, phiên khác, đăng xuất và đăng xuất tất cả có trạng thái rõ, giữ cơ chế đồng bộ giữa tab và không tự phát lại mutation nhạy cảm.
- Xong khi: nhiều tab/thiết bị không khôi phục phiên đã thu hồi; response cũ không ghi đè phiên đăng nhập mới. 202 chỉ báo đang xử lý, có cách đối chiếu kết quả khi còn đủ quyền; 503/lỗi mạng không bị diễn giải thành đã thu hồi hoặc token chắc chắn sai. Không xóa phiên khác khỏi danh sách trước khi có kết quả xác nhận. Có kiểm thử UI và API cho thu hồi đúng/sai chủ, phiên hiện tại, lỗi mạng, đổi mật khẩu sai/trùng và AC-ACC-04, 12, 13, 16, 22. Giữ các test refresh đa tab và pending revocation đã có.
- Phụ thuộc: S3-02/S3-03, coordinator và hợp đồng thu hồi hiện hành. Có thể bắt đầu ngay; đo tác động tin phòng/Media đầy đủ thuộc ACC-W09.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #68.** Đổi mật khẩu/thu hồi/logout-all dọn đúng phiên sau xác nhận; pending/503 không báo hoàn tất hoặc tự phát lại mutation; có GET đối chiếu, thu hồi phiên hiện tại và guard response cũ. 41/41 browser Identity (12 ca phiên/bảo mật), 109/109 unit frontend và build đạt. [Hồ sơ ACC-W04](../../records/verification/authentication/acc-w04-2026-11-29.md) phân biệt ca nghiệp vụ và fault injection; nghiệm thu tin phòng/Media ở ACC-W09.

## ACC-W05 · Thống nhất chuẩn hóa và validation tài khoản từ HTTP tới database
- Nhãn: tech
- Người làm: Vg · Review: Sáng
- Đầu ra: xử lý ACC-GAP-04/07 theo [quy tắc đăng ký](../../features/accounts/registration-verification.md#rules) và [hồ sơ](../../features/accounts/profile.md#rules): chuẩn hóa rồi kiểm tra nhất quán ở HTTP/Application/database, dùng chung fixture cho định danh và UTF-16. Rà `IdentityRequests`, `IdentityValidation` và constraint schema owner; có migration owner nếu cần, không sửa riêng bootstrap rồi coi volume cũ đã được nâng.
- Xong khi: cùng dữ liệu cho kết quả thống nhất qua HTTP và Application; có ca khoảng trắng đầu/cuối, khác hoa thường, trùng định danh đồng thời, tiếng Việt tổ hợp, emoji và biên 64 UTF-16. Kiểm tra giá trị đã lưu, không tự chuẩn hóa/cắt mật khẩu hoặc mở rộng tập ký tự username. Migration giữ dữ liệu/unique hiện có và quyền runtime riêng. AC-ACC-09, 11, TC-ACC-04/09 có bằng chứng.
- Phụ thuộc: S3-03 và hợp đồng ACC-008/009/013 đã chốt. Có thể bắt đầu ngay. Danh sách locale/timezone hợp lệ và `expectedVersion` hồ sơ còn là đề xuất, không tự thêm vào tiêu chí bắt buộc.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #68.** Chuẩn hóa trước HTTP/Application validation, cùng fixture UTF-16 và constraint owner; mật khẩu không cắt, dữ liệu cũ không tự sửa. Migration có checksum, rollback và chờ drain, được nối vào setup/migrate/preflight/CI. 513/513 backend, 44/44 browser Identity, 109/109 unit frontend và 96/96 test công cụ đạt. [Hồ sơ ACC-W05](../../records/verification/authentication/acc-w05-2026-11-29.md).

## ACC-W06 · Công cụ khóa và mở khóa tài khoản theo quy trình kỹ thuật
- Nhãn: feat, tech
- Người làm: Vg · Review: Sáng, Thái
- Đầu ra: công cụ giới hạn quyền cho [UC-ACC-12](../../features/accounts/account-state.md#flows) và [RB-ACCOUNT](../../guides/operations.md#account-support), dùng ca sử dụng Identity và coordinator thu hồi hiện hành. Nhận user ID, môi trường/phạm vi, quyết định/lý do và trạng thái/version kỳ vọng; phân quyền, audit và từ chối sai phạm vi trước khi ghi. Không xây trang quản trị hoặc công cụ cập nhật SQL bỏ qua coordinator.
- Xong khi: khóa chặn truy cập, thu hồi phiên/token, đổi stamp và ghi audit nhất quán với protocol bền; commit/timeout/restart không để trạng thái nửa chừng. Mở khóa yêu cầu đăng nhập lại, không tự xác minh, không khôi phục phiên/token cũ. Hồ sơ, lịch sử, membership và chủ server được giữ; thử sai quyền/version, gửi lại thao tác và khóa đồng thời với đăng nhập/refresh/gửi tin. Bằng chứng Identity–Community–DM đạt AC-DATA-02/03 và TC-DATA-01; tin phòng và Media được đối chiếu bổ sung ở ACC-W09 theo ngưỡng 5 giây.
- Phụ thuộc: S3-02/S3-03. Ngày 2026-11-29 người dùng đã duyệt quy trình CLI với quyền riêng, bắt buộc ghi người thực hiện/lý do; khóa thu hồi mọi phiên, mở khóa phải đăng nhập/xác minh nếu thiếu. Chỉ chốt phần quy trình của OQ-011; không tự chỉ định người vận hành hoặc đóng phần nhân sự/nghiệm thu còn lại.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-29; đã merge qua PR #69.** Application điều phối CLI/mTLS với quyền ghim chứng thư, giới hạn môi trường/target/action và trạng thái/version; ghi audit, thu hồi phiên/link và đổi stamp qua coordinator bền. Đạt ca gửi trùng, mất ACK, timeout/restart, khóa đồng thời login/refresh/send, giữ chủ server/lịch sử và mở khóa không tự xác minh. 521/521 backend, 44/44 browser Identity, 97/97 test công cụ đạt. [Hồ sơ ACC-W06](../../records/verification/authentication/acc-w06-2026-11-29.md). Quyền mặc định tắt, chưa cấp người thật; tin phòng/Media đủ các đường tiếp tục ACC-W09.

## ACC-W07 · Dọn dữ liệu kỹ thuật và audit do Identity sở hữu
- Nhãn: tech
- Người làm: Vg · Review: Thái
- Đầu ra: worker/batch dọn của Identity theo [ma trận thời hạn](../../system/data-lifecycle.md#inventory), migration/index và quyền runtime tối thiểu nếu cần. Rà dependency của session/refresh, account token/policy, delivery/outbox, audit và ledger thu hồi trước khi xóa; tiếp tục cơ chế xóa envelope đã có.
- Xong khi: dữ liệu kỹ thuật đã kết thúc dọn nội dung sau 7 ngày, audit theo 90 ngày và bỏ IP/user-agent sau 7 ngày, tính từ sự kiện gốc. Không xóa token đã dùng trong chuỗi refresh còn hoạt động, cooldown, stamp, fence/epoch, dấu chống trùng hoặc bản ghi coordinator chưa hoàn tất. Có ca trước/đúng/sau mốc, chạy lại, hai worker, chết giữa lô và FK; sau dọn vẫn phát hiện reuse, từ chối token cũ, gửi lại đúng cooldown và phục hồi tác vụ thu hồi. Không tự xóa tài khoản hoặc dữ liệu Community/Messaging; AC-DATA-06–09, phần v1 của DATA-GAP-03/06.
- Phụ thuộc: S3-03, E4-01 và schema coordinator hiện tại. Có thể bắt đầu ngay; backup/khôi phục và lưu giữ log toàn hệ thống nằm ngoài thẻ này.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-30; chờ review/merge.** Worker/function owner dọn chi tiết hết hạn theo lô, giữ session ID, chuỗi active, cooldown, stamp/fence và biên nhận; view audit che IP/UA đúng hạn, quyền sửa/xóa trực tiếp vẫn bị chặn. 533/533 backend đạt; sau khi cố định thời hạn UTC, 9/9 ca retention/migration đạt, gồm DST. Kiểm tra API xác nhận reuse, phiên cũ bị chặn, cooldown và replay operator sau khi bỏ payload. [Hồ sơ ACC-W07](../../records/verification/authentication/acc-w07-2026-11-30.md). Chỉ đóng phạm vi Identity; owner khác và log/backup toàn hệ thống còn riêng.

## ACC-W08 · Kiểm chứng cấu hình và vòng đời khóa email ngoài Development
- Nhãn: tech
- Người làm: Thái · Review: Vg
- Đầu ra: đối chiếu cấu hình email và triển khai thử Identity ngoài Development theo [email](../../features/accounts/email-links.md#status) và [hướng dẫn host](../../../services/Identity/README.md#email-worker). Kiểm chứng origin HTTPS, token Development tắt, App Password/certificate qua file ngoài repo, key ring bền và chỉ Identity được mount; bổ sung hỗ trợ thay certificate nếu ca kiểm chứng phát hiện thiếu.
- Xong khi: cấu hình thiếu/sai bị từ chối rõ; restart và thay certificate có chủ đích vẫn đọc được envelope cũ còn hạn và tạo/đọc được envelope mới. Runbook giữ khả năng đọc khóa cũ tới khi không còn dữ liệu cần chúng; không phát lại link hết hạn/đã dùng, không lộ credential/token trong log hay response. Dùng môi trường/key/certificate thử riêng; bằng chứng sender thử và SMTP thật được ghi tách biệt, không gửi email thật khi chưa có đầu vào được cấp.
- Phụ thuộc: E4-01, S3-04. Có thể bắt đầu ngay với môi trường thử; không chọn nhà cung cấp công khai, thêm callback delivered/bounced hoặc thay khóa JWT/cursor trong thẻ này.
- Kết quả: **Hoàn tất triển khai và kiểm chứng cục bộ — 2026-11-30; chờ review/merge.** Startup kiểm HTTPS, secret/certificate qua file và ring mã hóa bền, từ chối thiếu cert cũ hoặc ring plaintext; hỗ trợ certificate giải mã cũ và lệnh tạo key mới có chủ đích, không đổi JWT/cursor. 553/553 backend và 44/44 browser Identity đạt; sau rà DI key-management kiểm lại 20/20 ca liên quan, gồm CLI Development/Staging, host Staging thật, old/new envelope và không replay link hết hạn/đã dùng. 97/97 test công cụ đạt. [Hồ sơ ACC-W08](../../records/verification/authentication/acc-w08-2026-11-30.md), [runbook](../../guides/email-key-rotation.md). Dùng sender thử, không gửi Gmail thật; ACC-W09 và nghiệm thu xuyên service còn riêng.

## ACC-W09 · Hồi quy và nghiệm thu Identity trên hệ thống tích hợp
- Nhãn: tech, docs
- Người làm: Vg · Review: Sáng, Thái
- Đầu ra: ma trận UC-ACC-01–12, AC-ACC-01–22 và TC-ACC liên quan đối chiếu test/code hiện tại; bổ sung đúng phần thiếu, chạy qua gateway và WebClient với bốn host thật. Ghi [hồ sơ nghiệm thu](../../records/templates/release-record.md), commit/build/môi trường và lỗi còn tồn; cập nhật các trang tài khoản, không dùng bảng MVP làm trạng thái hiện tại.
- Xong khi: đăng nhập bằng email/username; biên khóa 15 phút, token 30 phút/cooldown 60 giây; token hai loại độc lập; đổi/reset về mật khẩu hiện tại đúng AC-ACC-22; quyền hồ sơ/phiên và các luồng ACC-W01–08 có kết quả. Đo thu hồi do logout/đổi/reset/khóa tài khoản trên HTTP, chat riêng, tin phòng và Media theo ngưỡng 5 giây, kể cả lỗi/restart đã quy định; phiên và phản hồi cũ không sống lại. Luồng trình duyệt dùng token Development tắt và có bằng chứng nhận thư; không suy từ unit test/sender giả thành Gmail thật hoặc ngược lại. Tách ca chưa đạt/bị chặn, không tự xác nhận toàn bộ v1 hoặc phát hành công khai.
- Phụ thuộc: ACC-W01–08, S3-12, COM-W05 và V1-MEDIA-05 cho phạm vi nghiệm thu xuyên service. Có thể lập ma trận/test plan trước; không chặn triển khai các thẻ Identity độc lập phía trên.

## COM-W01 · Tin phòng: nền dữ liệu và đọc lịch sử
- Nhãn: feat
- Người làm: Sáng · Review: Vg
- Đầu ra: model tin phòng, thứ tự theo không gian, cursor, đọc lịch sử có kiểm tra quyền (UC-COM-17).
- Xong khi: thử phân trang, phòng ẩn, khác server, phiên sai, epoch cũ trên database thật.
- Phụ thuộc: STEP-3.

## COM-W02 · Tin phòng: gửi và gửi lại
- Nhãn: feat
- Người làm: Sáng · Review: Vg
- Đầu ra: ghi tin có hàng rào quyền tới lúc commit; chống trùng; tin, sequence, outbox ghi cùng lúc (UC-COM-23).
- Xong khi: thử gửi lại, gửi đồng thời, khởi động lại, đổi quyền đúng lúc gửi.
- Phụ thuộc: COM-W01.

## COM-W03 · Tin phòng: giao diện với API thật
- Nhãn: feat, UI/UX
- Người làm: Sáng · Review: Vg
- Đầu ra: nối giao diện ở E4-02 với API thật: mở phòng → lịch sử → gửi → tải lại.
- Xong khi: trạng thái đã lưu, lỗi rõ ràng; gửi lại do người dùng bấm.
- Phụ thuộc: COM-W01, COM-W02, E4-02.

## COM-W04 · Tin phòng: nhận realtime
- Nhãn: feat
- Người làm: Sáng · Review: Vg
- Đầu ra: outbox worker, Chat Hub, đăng ký phòng có kiểm soát (UC-COM-25).
- Xong khi: hai tài khoản nhận tin; loại trùng; đối chiếu sau kết nối lại.
- Phụ thuộc: COM-W02.

## COM-W05 · Tin phòng: mất quyền
- Nhãn: feat
- Người làm: Sáng · Review: Vg
- Đầu ra: HTTP, gửi, đăng ký, bù tin đều theo quyền hiện tại (UC-COM-20 đến 22, 25).
- Xong khi: đo được kết nối ngừng trong 5 giây từ lúc commit, cho cả thu hồi phiên và đổi vai trò, ACL (DEC-083).
- Phụ thuộc: COM-W04.

## COM-W06 · Toàn luồng Community và tin phòng
- Nhãn: feat
- Người làm: Vg · Review: Sáng
- Đầu ra: tạo → tìm → tham gia → phòng chữ → lịch sử, gửi, nhận → mất quyền, chạy trên bốn service thật.
- Xong khi: hồi quy các chức năng cũ qua; ghi commit, môi trường, kết quả.
- Phụ thuộc: COM-W03, COM-W04, COM-W05.

## COM-W07 · Tích hợp và hồ sơ kiểm thử Community
- Nhãn: docs
- Người làm: Vg · Review: Sáng
- Đầu ra: chạy lại theo [hướng dẫn](../../guides/development.md#community); hồ sơ đối chiếu [tiêu chí chuyển tiếp](../../releases/mvp.md#community-acceptance).
- Xong khi: có hồ sơ trong `records/verification/community`.
- Phụ thuộc: COM-W06.

## COM-W08 · Xóa phòng
- Nhãn: feat
- Người làm: Vg · Review: Sáng
- Đầu ra: xóa phòng và không gian chat; chống trùng; chặn HTTP và Hub (UC-COM-19).
- Xong khi: chứng minh được trường hợp đang gửi tin đúng lúc xóa.
- Phụ thuộc: COM-W06.

## COM-W09 · Thông tin server, cách tham gia, duyệt
- Kết quả 2026-11-30: đã triển khai trên `feat/community-w09-w10`, chờ review/merge; [kiểm chứng API/UI, migration và ranh giới service](../../records/verification/community/admission-invitations.md). Không tự xác nhận reviewer hoặc chuyển cột Trello. ACC-W09 giữ riêng cho người dùng.
- Nhãn: feat
- Người làm: Vg · Review: Sáng
- Đầu ra: use case/API sửa metadata và visibility chỉ chủ; đổi join mode theo quyền riêng; tạo/xem trạng thái/list duyệt/approve/reject/cancel yêu cầu (UC-COM-04, 05, 07, 08); migration owner và nối giao diện E4-04. Dùng [đầu vào E4-06](../../records/planning/community-e4-06-audit-2026-11-30.md#đầu-vào-com-w09), giữ quy tắc DEC-072/073/096, không coi API mục tiêu là code đã có.
- Thiết kế cần xử lý: Vg theo dõi Q01, Sáng review permit/fence tài khoản đích qua Identity trước khi bàn giao approve; không dùng RPC dưới transaction hoặc đọc DB Identity. Dùng chung hành vi membership với direct join và COM-W10, gồm `joined_elsewhere`; không viết lại quyền/epoch đã có.
- Xong khi: chỉ một chuyển trạng thái pending thắng khi duyệt/từ chối/hủy/join đồng thời; người đích hợp lệ tới commit, version cũ không ghi đè; đổi sang riêng tư hủy pending cùng commit, sender đọc được lý do, giữ thành viên và lời mời hợp lệ. API/UI có bằng chứng cho AC-COM-03/08/10/29/30/40 và TC-COM-02/04/05/20, hồi quy tìm kiếm/direct join. Không thêm limiter thành gate v1.
- Phụ thuộc: host/database Community và Identity từ S3-02/S3-03/S3-04/S3-09/S3-10 đã có; E4-06 cung cấp bản rà chờ review. Backend có thể bắt đầu độc lập Media; nối UI cần E4-04 được review. Nghiệm thu tin/realtime, Media và bốn service vẫn ở các task tương ứng.

## COM-W10 · Lời mời
- Kết quả 2026-11-30: đã triển khai trên `feat/community-w09-w10`, chờ review/merge; [kiểm chứng](../../records/verification/community/admission-invitations.md) ghi envelope/key ring, counter chính xác, race, retry và giao diện thật. Ca người tạo rời thật vẫn phối hợp COM-W11; không đóng task tin/realtime/thông báo.
- Nhãn: feat
- Người làm: Vg · Review: Sáng
- Đầu ra: create/list/copy/revoke link, preview/join, mời đích danh private-only, inbox HTTP và accept/reject/cancel (UC-COM-09 đến 13); migration, chống trùng và nối UI E4-04 theo [đầu vào E4-06](../../records/planning/community-e4-06-audit-2026-11-30.md#đầu-vào-com-w10). Hạn/lượt/hiệu lực theo DEC-074/075/087/097 giữ nguyên; component tự sinh link không phải triển khai.
- Thiết kế cần xử lý: Vg theo dõi Q02 bảo vệ/lấy lại secret và Q03 counter không giới hạn, Sáng review; dùng permit/fence đích Q01 từ COM-W09 cho gửi mời đích danh. Thống nhất contract, migration, adapter và kiểm thử trước bàn giao, không mượn purpose DM hoặc biến trần counter thành giới hạn lượt mới.
- Xong khi: chứng minh tranh lượt cuối, revoke/join và accept/reject/cancel chỉ có kết quả hợp lệ; membership/lượt/trạng thái/outbox cùng commit Community; rollback không tiêu lượt, preview không giữ chỗ, retry không hồi sinh epoch cũ. Lời mời vẫn hiệu lực khi người tạo rời/mất quyền; token không vào log, storage trình duyệt hoặc danh sách, thiếu khóa không tự đổi token, restart giữ link cũ. Đối chiếu AC-COM-04/05/09/19/20/31/32/35/41 và TC-COM-06/07/08/13/17/21/23/24; giới hạn tần suất bổ sung vẫn là đề xuất.
- Phụ thuộc: host/database Community và Identity từ S3-02/S3-03/S3-04/S3-09/S3-10 đã có; E4-06 cung cấp bản rà chờ review. Phối hợp hành vi membership/Q01 với COM-W09; nối UI cần E4-04 được review. Không chờ Media hoặc dịch vụ thông báo để làm backend/inbox HTTP; ca người tạo rời thật phối hợp COM-W11.

## COM-W11 · Chuyển chủ sở hữu và rời server
- Nhãn: feat
- Người làm: Vg · Review: Sáng
- Đầu ra: chuyển chủ, rời, dọn vai trò và ngoại lệ theo epoch (UC-COM-14, 15).
- Xong khi: chủ không tự rời được; epoch cũ bị từ chối; thu hồi HTTP và realtime.
- Phụ thuộc: COM-W05.

## COM-W12 · Sửa và xóa tin phòng
- Nhãn: feat
- Người làm: Sáng · Review: Vg
- Đầu ra: sửa, xóa tin theo quyền tác giả, placeholder, version, outbox (UC-COM-24).
- Xong khi: chứng minh tranh chấp sửa và xóa, dùng quyền hiện tại.
- Phụ thuộc: COM-W04.

## V1-MEDIA-03 · Phòng thoại (gồm COM-W13)
- Nhãn: feat
- Người làm: Thái · Review: Vg
- Đầu ra: phòng thoại từ backend tới giao diện theo [phòng thoại](../../features/media/voice-rooms.md); dùng quyền và vòng đời phòng của Community; nối giao diện E4-03.
- Xong khi: thử vào, rời, hạn mức, mất quyền, xóa phòng.
- Phụ thuộc: STEP-3, E4-03.

## V1-MEDIA-04 · Micro, camera, chia sẻ màn hình
- Nhãn: feat
- Người làm: Thái · Review: Sáng
- Đầu ra: thiết bị, nguồn phát, hiển thị nguồn theo [camera và chia sẻ](../../features/media/video-screen-sharing.md).
- Xong khi: thử từ chối quyền thiết bị, dừng nguồn từ trình duyệt, kết nối lại.
- Phụ thuộc: V1-MEDIA-03.

## V1-MEDIA-05 · Kiểm soát vào phòng, hạn mức, thu hồi
- Nhãn: feat, tech
- Người làm: Thái · Review: Vg
- Đầu ra: kiểm soát vào, hạn mức, thu hồi, dừng khi lỗi (MEDIA-GAP-02, 04).
- Xong khi: chứng minh ngắt cả phát và nhận trong 5 giây, kể cả khi worker hay mạng lỗi; thử tải theo MEDIA-GAP-06.
- Phụ thuộc: V1-MEDIA-03.
