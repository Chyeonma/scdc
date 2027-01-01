# Kiểm tra nội dung SCDC

Dịch vụ dùng CPU, chạy trên máy hoặc trong mạng nội bộ Docker. WebClient gửi tin qua Messaging như cũ. Messaging gọi API nội bộ trước khi mở giao dịch ghi. API chỉ trả tín hiệu nhận diện. Quyết định hiển thị nằm ở `SCDC.Messaging.Application/Moderation.cs`.

## Giới hạn xử lý

[config.py](config.py) giữ mặc định cho một tiến trình. `SCDC_AI_MAX_CONCURRENT_CHECKS` cho phép 1 lượt kiểm tra cùng lúc. `SCDC_AI_QUEUE_TIMEOUT_SECONDS` giới hạn thời gian chờ nhận việc ở 2 giây. Khi cần đổi, truyền số nguyên dương qua môi trường của tiến trình Python hoặc `environment` của container `moderation` trong file Compose bổ sung. Khởi động lại tiến trình hoặc tạo lại container. Các giới hạn kích thước và nhãn phân loại vẫn theo hợp đồng với Messaging.

## Kết quả đo ngày 28/12/2026

Giữ nguyên ba nhãn văn bản và ba nhãn ảnh. SVM được huấn luyện lại. SwiftFormer-S và PP-OCRv5 dùng lại trọng số cũ. Xem [kết quả đầy đủ](evaluation.json).

| Phép đo | Số mẫu | Bản trước | Bản mới |
|---|---:|---:|---:|
| Phân loại văn bản ViHSD | 5.791 | 87,05% | 87,15% |
| Macro-F1 văn bản | 5.791 | 65,80% | 65,80% |
| SwiftFormer-S với ảnh SFW và NSFW | 200 | 96,50% | Giữ trọng số, chưa đo lại |
| Phân loại chữ trong ảnh qua OCR và SVM | 270 | 65,19% | 65,93% |

Mô hình SVM đúng 5.047/5.791 câu. Khi tính năm trường hợp ứng dụng trả UNCERTAIN vì không có đặc trưng, luồng xử lý văn bản đúng 5.042/5.791 câu (87,07%). Số câu nhạy cảm bị bỏ sót giảm từ 371 xuống 365. Recall HATE tăng từ 52,51% lên 54,86%, còn OFFENSIVE giảm từ 43,97% xuống 41,46%. Số câu CLEAN bị gán HATE tăng từ 131 lên 136. Cần cân nhắc rủi ro từ chối nhầm tin nhắn.

**Dữ liệu huấn luyện.** Dùng 24.046 mẫu ViHSD và 36.288 mẫu từ tập train của [ViHatePhoBERT-TDTU](https://huggingface.co/datasets/BonTori/ViHatePhoBERT-TDTU), gồm 19.741 mẫu YouTube và 16.547 mẫu VOZ được gán nhãn tự động. Bộ bổ sung dùng giấy phép CC BY-NC 4.0. Loại phần ViHSD của nguồn bổ sung, lọc trùng với cả ba tập ViHSD, bỏ nhãn xung đột trên cùng chuỗi chuẩn hóa và nâng giới hạn mẫu CLEAN bổ sung từ 10.000 lên 32.000. Số mẫu hai lớp còn lại giữ nguyên. Tập test đã được dùng ở nhiều vòng phát triển, nên cần thêm tin nhắn độc lập để đánh giá khả năng áp dụng thực tế.

**Chọn mô hình.** Giữ nguyên tập validation gồm 2.347 câu và tập test. Dùng tập validation để chọn C, trọng số lớp, trọng số nguồn và độ lệch từng lớp theo 50% Macro-F1, 30% accuracy và 20% trung bình recall ba lớp trên câu dài 10–42 ký tự. Giới hạn 102 câu CLEAN bị đánh dấu nhầm, trong đó tối đa 73 câu bị gán HATE. Thử sáu cấu hình dùng thêm đặc trưng không dấu và sáu cấu hình khác dùng trọng số từ theo lớp kèm 4.287 biến thể mô phỏng lỗi OCR. Nhóm đầu đạt điểm cao hơn. Tệp `tune.py` chạy lại sáu cấu hình của nhóm này. Mô hình đã chọn dùng 60.334 mẫu, không gồm các biến thể mô phỏng.

**Đánh giá ảnh.** Lấy ngẫu nhiên theo hạt giống 20261228 trên hai tập test của Lumina Moon, gồm 100 ảnh SAFE của [Image Moderation Dataset](https://huggingface.co/datasets/cloverx-id/image-moderation-dataset) và 100 ảnh NSFW của [Image Moderation Specialist](https://huggingface.co/datasets/cloverx-id/unsafe-image-dataset). Chỉ tính ảnh tĩnh ứng dụng chấp nhận. Sau khi chuyển sang JPEG như lúc gửi tin, mô hình dự đoán đúng 95 ảnh SFW và 98 ảnh NSFW. Một ảnh NSFW bị dự đoán NSFL được tính là sai. Chưa có nhãn chuẩn đủ sát với NSFL để đo recall lớp này. Không dùng nhóm hình gây khó chịu nói chung thay cho ảnh thương tích nặng. Chỉ lưu số liệu, không phân phối ảnh.

**Đánh giá chữ trong ảnh.** Dựng 90 ảnh cũ và 180 ảnh bổ sung từ các câu ngắn thuộc tập test ViHSD, chia đều ba nhãn. Trên cùng kết quả OCR, SVM cũ đúng 176/270, SVM mới đúng 178/270. Ảnh tổng hợp dùng hai phông, ba cỡ chữ và nền sáng hoặc tối. Thử riêng 36 ảnh chữ nhỏ, tương phản thấp từ các câu test khác, đúng 23/36 nhãn cuối. Không gộp bộ này vào 270 ảnh so sánh. Ảnh nhỏ có một dòng, tương phản thấp được khử nhiễu và tăng tương phản rồi đọc lại ở kích thước gấp 1,5 lần. Chỉ dùng lần đọc lại khi độ tin cậy cao hơn và giữ ít nhất 85% độ dài. Các kết quả này chưa đại diện cho ảnh chụp thực tế.

## Thử bổ sung bình luận Facebook

Mô hình v3 vẫn chạy trong ứng dụng. Lần thử với 63.314 mẫu tăng độ chính xác trên tập Facebook nhưng giảm trên cả văn bản và ảnh của bộ kiểm thử chính. Xem [kết quả so sánh](facebook-evaluation.json).

| Tập kiểm thử | v3 | Bản thêm Facebook |
|---|---:|---:|
| Văn bản ViHSD | 5.047/5.791 (87,15%) | 5.038/5.791 (87,00%) |
| Phân loại chữ trong ảnh ViHSD | 178/270 (65,93%) | 175/270 (64,81%) |
| Văn bản Facebook | 525/800 (65,63%) | 562/800 (70,25%) |
| Phân loại chữ trong ảnh Facebook | 27/45 | 27/45 |
| Ảnh ViHSD tương phản thấp | 23/36 | 23/36 |

Dữ liệu bổ sung lấy từ [Hate Speech Detection Vietnamese, ĐứcThắng123, bản 1](https://www.kaggle.com/datasets/cthng123/hate-speech-detection-vietnamese), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Loại câu ngắn dưới bốn ký tự sau chuẩn hóa, câu không có chữ, câu trùng sau khi chuẩn hóa cách viết và bỏ dấu, cùng các câu có nhãn xung đột trong từng tập. Ưu tiên giữ mẫu test rồi đến validation khi lọc trùng giữa các tập Facebook. Đối chiếu với cả ba tập ViHSD và phần TDTU đang dùng. Còn 1.253 câu CLEAN, 963 OFFENSIVE và 764 HATE để huấn luyện, 431 câu để chọn cấu hình và 800 câu để kiểm thử. Lọc theo chuỗi chưa loại hết các câu gần giống nhau về nghĩa.

Sáu cấu hình đầu dùng 80% điểm tổng hợp trên validation ViHSD và 20% Macro-F1 trên validation Facebook. Khi kiểm thử, số câu ViHSD thuộc lớp OFFENSIVE được phân loại đúng giảm từ 165 xuống 158, HATE tăng từ 350 lên 363. Số câu CLEAN bị gán HATE tăng từ 136 lên 142. Hai bản SVM dùng chung kết quả PP-OCRv5 trên từng ảnh tổng hợp. Mỗi tập ảnh được báo cáo riêng.

Thử tiếp năm cấu hình hiệu chỉnh theo nguồn. Chỉ một cấu hình giữ được cả accuracy, Macro-F1 và trung bình recall trên câu ngắn của validation ViHSD, đồng thời giữ được Macro-F1 trên validation Facebook. Cấu hình đó đúng 5.035/5.791 văn bản ViHSD, 176/270 ảnh ViHSD, 532/800 văn bản Facebook và 25/45 ảnh Facebook. Các phép đo ảnh dùng lại chữ đã trích xuất từ cùng ảnh bằng PP-OCRv5. Không có bản nào tăng đồng thời độ chính xác của hai chức năng trên bộ kiểm thử chính.

Để chạy lại từ thư mục dịch vụ sau khi chuẩn bị v3, dùng môi trường Python của dự án. Các lệnh này lưu mô hình thử trong thư mục round4 và giữ nguyên mô hình đang phục vụ ứng dụng.

```sh
../../.local/ai-venv/bin/python expand.py
../../.local/ai-venv/bin/python benchmark.py --facebook
../../.local/ai-venv/bin/python expand.py --source-weights
../../.local/ai-venv/bin/python benchmark.py --source-weights
```

## Chạy thử độc lập

Thực hiện từ thư mục gốc của repo trên Linux với Python 3.12. Nếu đã có môi trường và trọng số trong `.local`, chỉ cần chạy `services/Moderation/demo.sh` rồi mở http://127.0.0.1:8091. Có thể thử một câu, một ảnh hoặc cả hai.

Lần đầu trên máy khác, chạy các lệnh sau để chuẩn bị dữ liệu, chuyển trọng số OCR sang ONNX và huấn luyện SVM.

```sh
python3 -m venv .local/ai-venv
. .local/ai-venv/bin/activate
python -m pip install -r services/Moderation/requirements-prepare.txt
services/Moderation/prepare.sh
services/Moderation/demo.sh
```

Tệp mô hình, dữ liệu và môi trường Python được Git bỏ qua. Tệp `assets.py` cố định phiên bản và kiểm tra SHA-256. Chỉ sử dụng `svm.joblib` tự huấn luyện hoặc do nguồn tin cậy cung cấp. Chạy kiểm thử trên máy đã có phông DejaVu Sans và Liberation Sans. Lệnh benchmark đo văn bản và chữ trong ảnh. Phép đo ảnh nhạy cảm được thực hiện riêng trên bộ dữ liệu nghiên cứu.

```sh
cd services/Moderation
../../.local/ai-venv/bin/python -m unittest -v
../../.local/ai-venv/bin/python benchmark.py
```

## Chạy cùng SCDC ở cổng 3000

Đặt `SCDC_MODERATION=1` trong `.env` ở gốc theo [mẫu](../../.env.example) rồi chạy `make setup ENGINE=docker`. Các lần tiếp theo dùng `make up ENGINE=docker`. Có thể truyền `SCDC_MODERATION=1` cho từng lệnh nếu chỉ bật tạm thời. Khi cập nhật máy đã có dữ liệu, giữ nguyên project và các tệp môi trường, làm theo [hướng dẫn cập nhật](../../README.md#khởi-chạy).

Development mặc định tắt AI. Khi chọn `SCDC_MODERATION=1`, Compose bật dịch vụ này cho chat riêng, nhóm và phòng cộng đồng. Nếu thiếu tệp mô hình, công cụ chuẩn bị tải dữ liệu công khai, kiểm tra mã băm và chạy `prepare.sh` trong container riêng. Cần Internet và dung lượng đĩa cho bước này. Khi đủ năm tệp trong `.local/ai/models`, bước chuẩn bị được bỏ qua. Messaging đợi dịch vụ AI sẵn sàng mới khởi động.

Dùng nút **Đính kèm ảnh** để gửi ảnh tĩnh JPG, PNG hoặc WebP tối đa 2 MB, có thể kèm chú thích. Tin nhạy cảm cần người gửi xác nhận. Người nhận có thể mở nội dung bị che hoặc gửi phản hồi. Hệ thống từ chối tin ở mức chặn. Khi kiểm thử riêng các dịch vụ khác, có thể đặt `SCDC_MODERATION=0`. Chế độ đó từ chối gửi ảnh và bỏ qua kiểm duyệt văn bản.

## Chạy SCDC có AI ở cổng 3001

Dùng Docker Compose hỗ trợ `!override` và `!reset`. Từ gốc repo, chạy lệnh sau cho lần đầu.

```sh
./scripts/ai-local.sh setup
```

Mở http://localhost:3001. Để tạo tài khoản thử khi không gửi email thật, chạy `SCDC_DEV_TOKENS=true ./scripts/ai-local.sh up` trước khi đăng ký. Bản này dùng project Docker `scdc-ai` riêng, có database, volume, khóa và image riêng. Tài khoản ở cổng 3000 không tự chuyển sang. LiveKit Cloud tắt ở cấu hình này. Website gọi dịch vụ AI trong mạng nội bộ Docker nên không cần khởi động demo độc lập ở cổng 8091.

| Thao tác | Lệnh |
|---|---|
| Bật lại sau khi đã setup | `./scripts/ai-local.sh up` |
| Kiểm tra hạ tầng và gateway | `./scripts/ai-local.sh check` |
| Xem trạng thái | `./scripts/ai-local.sh status` |
| Xem log AI | `SERVICE=moderation ./scripts/ai-local.sh logs` |
| Build lại sau khi sửa mã | `./scripts/ai-local.sh build && ./scripts/ai-local.sh up` |
| Dừng bản AI và giữ dữ liệu | `./scripts/ai-local.sh down` |

Chỉ thử trong hội thoại giữa hai tài khoản thử. Với trọng số v3, “Chúc bạn một ngày tốt lành” được cho qua, “chán vl” yêu cầu xác nhận và “mày là thằng ngu” bị từ chối.

## Chạy AI cùng gọi nhóm

Chuẩn bị mô hình như hướng dẫn ở trên. Tạo `.env.livekit-cloud` tại thư mục gốc theo [hướng dẫn LiveKit Cloud](../Media/README.md). Giữ khóa và trọng số ở máy cục bộ.

```sh
export MEDIA_CLOUD=1
./scripts/ai-local.sh setup
```

Mở http://localhost:3001. Chọn **Chat nhóm**, mở nhóm rồi nhấn **Gọi nhóm**. Web chuyển yêu cầu gọi qua cổng 3001 nên không chiếm cổng debug 5029 của bản chạy riêng. Chế độ này dùng chung tài khoản và dữ liệu với bản AI ở cổng 3001.

Giữ `MEDIA_CLOUD=1` cho lệnh `up`, `check` và `down` của bản kết hợp. Trong terminal mới, chạy lại `export MEDIA_CLOUD=1` trước khi dùng các lệnh đó. Khi đổi chế độ, chạy lại `setup` để build giao diện với nút gọi tương ứng. Để về bản chỉ có AI, dùng `MEDIA_CLOUD=0 ./scripts/ai-local.sh setup`.

## Bật trong SCDC

Dùng lệnh Development để nạp cấu hình AI, kiểm tra database và khóa trước khi bật dịch vụ. Giữ nguyên tên project và các tệp môi trường của nhóm.

```sh
make setup ENGINE=docker SCDC_MODERATION=1
```

Khi chạy trực tiếp backend trên máy, đặt `Moderation__Url=http://127.0.0.1:8091/` cho tiến trình Messaging. Nếu thiếu cấu hình, hệ thống giữ luồng văn bản cũ và từ chối ảnh. Nếu đã bật mà dịch vụ lỗi hoặc quá hạn, tin mới không được lưu. Dịch vụ suy luận không có đăng nhập, chỉ dùng ở loopback hoặc mạng nội bộ. Không công bố cổng ra Internet.

## Luồng kiểm tra

- `GET /health` chỉ trả sẵn sàng sau khi tải đủ mô hình. `POST /v1/check` nhận JSON gồm `text` và/hoặc `image` dạng base64 thuần. Các trường kết quả là `text`, `image`, `ocr` và `jpeg`. Không ghi nội dung vào log.
- Mỗi tin hỗ trợ một ảnh JPG, PNG hoặc WebP tĩnh tối đa 2 MiB, 8 triệu điểm ảnh, cạnh tối đa 6.000 px. Máy chủ chuyển ảnh sang JPEG bỏ metadata và xử lý đúng bản ảnh sẽ hiển thị. Ảnh không có chú thích dùng chuỗi `[Ảnh]` để tương thích với tin văn bản.
- WebClient nhận `CONFIRMATION_REQUIRED` khi có cảnh báo. Nếu người dùng xác nhận, máy chủ kiểm tra lại và trả `WARN` với văn bản hoặc `HIDE` với ảnh. Nhãn HATE ở văn bản hoặc OCR và NSFL ở ảnh dẫn tới `CONTENT_REJECTED`, kể cả khi xác nhận. Đây là chính sách thử nghiệm, có thể chặn nhầm.
- Màn hình hiện nút xem và gửi phản hồi ở tin cảnh báo. Ảnh bị ẩn chỉ tải khi chọn xem. API của tin nhắn có thêm `GET .../messages/{id}/image` và `POST .../messages/{id}/feedback?version=...`. Cả hai kiểm tra thành viên hội thoại. Phản hồi chỉ đánh dấu phiên bản cần xem xét, chưa tự huấn luyện lại.
- Ảnh được lưu tạm theo thiết kế đồ án trong cột JSONB metadata hiện có của tin nhắn. API lịch sử chỉ lấy trạng thái hiển thị. Khi xóa tin, ứng dụng gỡ ảnh. Muốn thay chú thích cần gửi ảnh mới. Cần tách kho ảnh và bổ sung hạn mức trước khi triển khai lớn.

## Dữ liệu và giới hạn

- [ViHSD](https://huggingface.co/datasets/uitnlp/vihsd) dùng [bản CSV công khai](https://huggingface.co/datasets/htdung167/ViHSD). Nhóm tự huấn luyện một LinearSVC với TF-IDF từ 1–2 và ký tự 3–5. Giữ thứ tự train, validation, test, bỏ mẫu trống và mẫu đã có ở tập trước sau chuẩn hóa. Chuẩn hóa cách viết tắt, chữ kéo dài và một số từ bị chèn dấu phân cách. Kết hợp thêm đặc trưng từ không dấu. Xem [kết quả](metrics.json) để biết số mẫu, điểm từng lớp và ma trận nhầm lẫn. Nhãn OFFENSIVE còn bỏ sót nhiều trường hợp. Đây là dữ liệu mạng xã hội, cần kiểm tra riêng với tin nhắn thực tế.
- [SwiftFormer-S](https://huggingface.co/OwenElliott/image-safety-classifier-s) có ba nhãn SFW, NSFW và NSFL. Dùng trọng số ONNX được huấn luyện sẵn. Điểm đầu ra không đảm bảo tính đúng đắn.
- [PP-OCRv5 mobile det](https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_det_onnx) tìm vùng chữ và [PP-OCRv5 Vietnamese/Latin v4](https://huggingface.co/meomeo163/PP-OCRv5-vi-latin-rec-v4) đọc chữ. Bản nhận dạng của meomeo163 dùng giấy phép **CC BY-NC 4.0**, phù hợp mục đích nghiên cứu phi thương mại của đồ án. Giới hạn 24 vùng chữ, đánh dấu chưa chắc chắn khi vượt mức hoặc có vùng điểm dưới 0,65. Dùng lại SVM để phân loại chữ. Ảnh nghiêng, chữ nhỏ, chữ viết tay hoặc nền phức tạp có thể gây lỗi.
