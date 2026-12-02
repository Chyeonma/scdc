# Màu giao diện sau đăng nhập

**Cài đặt tài khoản > Giao diện** cho chọn đủ 10 bảng màu từ PDF thiết kế người dùng
cung cấp: Midnight Community, Graphite Inbox, Neon Workspace, Carbon Discover,
Obsidian Minimal, Aurora Social, Slate Focus, Eclipse Call, Matrix Threads, Cosmos Home.
Số 01-10 và tên giữ đúng PDF; trang PDF tương ứng là số mẫu + 1.
Màu được lấy mẫu từ ảnh raster, ánh xạ vào các vai trò chung của ứng dụng.
Đây là lựa chọn bảng màu; bố cục và các tính năng hiện có vẫn dùng chung.

## Nền và chiều sâu

Mỗi mẫu có một nền riêng bám theo họa tiết PDF: quỹ đạo xanh, graphite, neon,
carbon, obsidian, aurora, slate, nhật thực, Matrix và vũ trụ. Khung nổi, viền sáng,
bóng đổ và các bảng có độ trong tạo chiều sâu; hình trong PDF là ảnh tĩnh nên
chuyển động chậm được dựng thêm, không phải animation trích từ PDF.

`backdrops.js` ánh xạ mẫu sang ảnh nền và màu ánh sáng. `backgrounds/` chứa 7 SVG
dựng bằng mã và 3 WebP cảnh tạo bằng built-in image_gen; mô tả tạo ảnh nằm ở
`backgrounds/ASSETS.md`. `backdrop.css` điều khiển khung nổi, lớp sáng và chuyển động.
`ThemeBackdrop.jsx` chỉ trang trí (`aria-hidden`, không nhận chuột/bàn phím).

Nút **Hiệu ứng nền chuyển động** lưu riêng với bảng màu, mặc định bật. Tắt nút chỉ
dừng chuyển động, giữ nguyên nền và chiều sâu. `prefers-reduced-motion: reduce`
luôn dừng animation. Khi mở Cài đặt, lớp nền phía sau tạm dừng; chỉ lớp nền nhìn
thấy trong Cài đặt chuyển động. Dùng scale cố định, chỉ dịch chuyển một lớp ảnh
và giới hạn nhịp cập nhật thay vì vẽ lại toàn màn hình liên tục hoặc dùng WebGL.

## Sửa bảng màu

**Tất cả bảng màu và tên/mô tả nằm trong `palette.js`, tại `THEME_PRESETS`.**
`DEFAULT_PRESET_ID` chọn mẫu mặc định khi chưa có lựa chọn; hiện là `slate-focus` (07).
`theme.css` ánh xạ bảng màu sang biến ngữ nghĩa cho thanh điều hướng, DM, nhóm,
Community, biểu mẫu, cài đặt và cuộc gọi. Các trang đăng nhập giữ cách trình bày cũ.

Chọn mẫu hoặc chỉnh màu áp dụng ngay, không tải lại và không sửa trạng thái đăng nhập,
hội thoại, bản nháp hay kết nối cuộc gọi. Màu tự chỉnh lưu riêng theo từng mẫu;
chuyển sang mẫu khác rồi quay lại vẫn giữ lựa chọn. **Khôi phục màu mẫu XX** chỉ
khôi phục mẫu đang chọn, không chuyển về 07 hoặc xóa tùy chỉnh của mẫu khác.

Tùy chọn lưu trên trình duyệt bằng khóa `scdc.appearance.v1`, định dạng JSON version 2.
Tên khóa giữ nguyên để đọc được màu Slate đã tự chỉnh ở bản xem trước đầu tiên
(version 1). Version 2 chứa `preset`, `customizations` theo id mẫu và boolean `motion`.
Version 2 cũ không có `motion` vẫn đọc được, mặc định bật chuyển động. Chỉ id mẫu
hợp lệ và màu HEX của các trường cho phép được đọc; dữ liệu hỏng quay về mặc định.
Các tab cùng nguồn/localStorage cập nhật qua sự kiện `storage`; phiên ẩn danh độc lập.
Không có token hoặc dữ liệu tài khoản trong tùy chọn giao diện. Nếu storage bị chặn,
mẫu/màu vẫn áp dụng trong trang hiện tại và có thông báo chưa lưu được.

## Chạy thử

Dùng gateway backend đang phục vụ ở cổng 3000:

```sh
VITE_MEDIA_ENABLED=true \
SCDC_DEV_API_TARGET=http://127.0.0.1:3000 \
SCDC_DEV_MEDIA_TARGET=http://127.0.0.1:3000 \
npm --prefix clients/WebClient run dev -- --host 127.0.0.1 --port 3001 --strictPort
```

Máy ít RAM có thể build bằng `VITE_MEDIA_ENABLED=true npm --prefix clients/WebClient run build`,
rồi thay `run dev` bằng `run preview` trong lệnh trên. Preview vẫn proxy API/SignalR
đến gateway. Sau khi sửa code, build lại và tải lại trang preview.

## Kiểm tra

`npm --prefix clients/WebClient test` kiểm tra bảng màu, độ tương phản mặc định,
chuyển/lưu/khôi phục riêng từng mẫu, dữ liệu cũ/hỏng, storage bị chặn, sự kiện tab
và các bộ xử lý hiện có. Project Playwright `theme` kiểm tra 10 mẫu qua UI thật,
giữ bản nháp/nội dung sửa, gửi/nhận tin giữa hai người, lưu qua tải lại, tùy chỉnh riêng,
reset, đồng bộ tab, thao tác bàn phím, màn hình nhỏ và hồi quy chat/nhóm/Community/tài khoản.

Project `media` kiểm tra cuộc gọi LiveKit Cloud, gồm đổi cả 10 mẫu ngay giữa một
cuộc gọi, kiểm tra RTP video vẫn tăng và trạng thái micro/loa không đổi.
Project `theme` còn giải mã từng ảnh nền để kiểm tra đường dẫn/nội dung ảnh hợp lệ,
kiểm tra nền không chặn nhập tin, tắt/lưu chuyển động và `prefers-reduced-motion`.
Chỉ chạy trên stack test riêng, với `SCDC_MEDIA_URL` trỏ tới preview và
`SCDC_MEDIA_TEST_PROJECT` là tên project `scdc-media-cloud-*` tương ứng:

```sh
npm --prefix clients/WebClient run test:e2e -- theme
npm --prefix clients/WebClient run test:e2e -- media
```

Những widget ý tưởng trong PDF chưa có backend không được thêm làm nút giả.
