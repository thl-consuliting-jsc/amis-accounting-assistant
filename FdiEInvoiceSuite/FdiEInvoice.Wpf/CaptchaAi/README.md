# Tự nhận diện captcha Cổng TCT

Ứng dụng lưu ảnh captcha dạng PNG vào `%LOCALAPPDATA%\FdiEInvoice\CaptchaDataset`. Khi đăng nhập thành công, đáp án được cổng TCT xác thực và ảnh được lưu dạng `CB99YC--a1b2....png`. Công cụ lấy ảnh hàng loạt bên dưới lưu cả ảnh chưa gán nhãn. Dataset không chứa mật khẩu, token hay khóa captcha.

## Tự điền mã bằng OCR Python

Trong cửa sổ **Đồng bộ dữ liệu thuế điện tử**, captcha của `dichvucong.gdt.gov.vn` được gửi tới RapidOCR bằng chế độ riêng `--profile dvc`. Chế độ này chỉ tự điền kết quả gồm 5 chữ thường hoặc số khi độ tin cậy từ **0,97**. Nếu OCR chưa chắc chắn, ứng dụng lưu ảnh chưa gán nhãn vào `%LOCALAPPDATA%\FdiEInvoice\DvcCaptchaDataset`, chờ 5 giây rồi đổi mã; tối đa 6 lượt để tránh gọi dồn dập khi cổng giới hạn tần suất. Sau 6 lượt vẫn chưa đọc được thì có thể nhập tay. Khi đăng nhập thành công, ảnh và mã đã được cổng xác thực được lưu trong cùng thư mục. Model Cổng hóa đơn 6 ký tự không được dùng cho captcha Dịch vụ công. Ảnh chưa gán nhãn không thể tự train thành model đọc chữ vì không có đáp án đúng.

Hai cổng `thuedientu.gdt.gov.vn` và `canhan.gdt.gov.vn` cũng được tự điền bằng RapidOCR với hai chế độ `--profile thuedientu` và `--profile canhan`. Cả hai nhận dạng chuỗi 5 chữ in hoa hoặc số. Chế độ Thuế điện tử xử lý nền vàng qua ba ngưỡng màu và chỉ nhận kết quả nhất quán ở ít nhất hai lần đọc, với điểm tốt nhất từ 0,96. Chế độ Thuế cá nhân đọc trực tiếp khi điểm tin cậy từ 0,97. Ảnh chưa đọc được lưu riêng vào `%LOCALAPPDATA%\FdiEInvoice\ThueDienTuCaptchaDataset` hoặc `%LOCALAPPDATA%\FdiEInvoice\CaNhanCaptchaDataset`, chờ 2 giây rồi đổi mã, tối đa 6 lượt. Ảnh JPEG của cổng được chuyển thành PNG trước khi lưu. Ảnh chỉ được gán nhãn sau khi cổng xác nhận đăng nhập thành công; ảnh chưa nhãn không được đưa vào tập train.

Ứng dụng giữ một tiến trình Python/RapidOCR trong suốt phiên làm việc và khởi động nó sớm khi mở cửa sổ thuế. Việc đọc các ảnh sau không phải nạp lại model. Nếu OCR không sẵn sàng hoặc chưa đủ chắc chắn, người dùng vẫn có thể đọc ảnh và nhập mã thủ công.

Bản portable đã kèm Python và thư viện OCR cục bộ; máy sử dụng không cần cài thêm. Khi chạy từ mã nguồn, cài gói bằng `python -m pip install -r requirements.txt` từ thư mục `CaptchaAi`, rồi đóng và mở lại ứng dụng WPF. Ứng dụng ưu tiên Python đi kèm bản portable, sau đó tìm Python trong `%LOCALAPPDATA%\Programs\Python`. Đặt `FDI_CAPTCHA_PYTHON` thành đường dẫn `python.exe` để dùng Python riêng, ví dụ khi chạy model TensorFlow tự train. Nếu OCR cục bộ không chạy được, ứng dụng thử dịch vụ OCR trực tuyến; nếu dịch vụ không dùng được, nhập captcha bằng tay.

Khi ảnh captcha mới xuất hiện, Python dùng model RapidOCR có sẵn để đọc chuỗi 6 ký tự. Nếu ảnh gốc chưa cho kết quả đủ chắc chắn, Python thử lại với ảnh đen trắng để làm rõ nét chữ. Kết quả chỉ được tự điền nếu điểm tin cậy đạt **0,97** trở lên; nếu không, ô mã để trống để bạn nhập hoặc đổi ảnh. Trong phép thử 100 ảnh mới ngày 2026-12-01, chương trình tự điền 88 ảnh và để trống 12 ảnh. Bộ 100 ảnh này không có đáp án từ cổng, nên đó là **tỷ lệ tự điền, không phải độ chính xác**. Trên 30 ảnh có nhãn gốc để đối chiếu, chương trình đọc đúng 29, sai 0 và để trống 1; mẫu kiểm tra này vẫn còn nhỏ. Hãy nhìn lại mã trước khi nhấn Enter hoặc đăng nhập. Model tự train đạt chuẩn vẫn được dùng khi RapidOCR không đủ chắc chắn nếu `FDI_CAPTCHA_PYTHON` trỏ đến Python đã cài TensorFlow; TensorFlow không nằm trong gói portable. [Tài liệu RapidOCR](https://rapidai.github.io/RapidOCRDocs/main/en/install_usage/rapidocr/usage/).

Ảnh kiểm tra và CSV kết quả của đợt 100 ảnh được lưu ở `%LOCALAPPDATA%\FdiEInvoice\CaptchaAudit\Live100_20261201`. Thư mục `needs-label` chứa 12 ảnh không được tự điền. Chỉ đưa ảnh vào tập train sau khi có đáp án đúng; ảnh chưa có nhãn hoặc nhãn do OCR đoán không được coi là đáp án đã xác thực.

Trong cửa sổ đồng bộ, nếu OCR chưa đọc được mã, ứng dụng lưu ảnh dạng `--NNN.png`, chờ 600 ms rồi tự lấy mã khác. Ứng dụng thử tối đa 10 mã mỗi lần mở hoặc bấm **Đổi mã**; khi đọc được thì tự điền và dừng. Nếu Cổng TCT hoặc Python báo lỗi, ứng dụng dừng để người dùng thấy thông báo. Ảnh `--NNN.png` chưa thể tự train vì không có đáp án đúng. Khi đăng nhập thành công, ứng dụng lưu ảnh cùng mã đã được Cổng TCT xác thực để bổ sung dữ liệu train.

Để gán nhãn cho ảnh `--NNN.png` đã lưu trước đây, chạy `python label_existing.py` để **xem trước**; chạy `python label_existing.py --apply` để đổi tên các ảnh OCR đủ tin cậy. Script giữ nguyên ảnh chưa chắc chắn và ghi danh sách tên cũ/mới vào CSV trong thư mục dataset. Hãy kiểm tra lại nhãn trước khi train model riêng.

## Lấy ảnh hàng loạt

Trong cửa sổ **Đồng bộ dữ liệu hóa đơn điện tử**, bấm **Thu thập ảnh captcha để huấn luyện**. Công cụ lấy đúng vùng ảnh captcha từ Cổng TCT, cho chọn mục tiêu **1, 10, 20 hoặc 50 ảnh**. Bạn có thể:

- Kiểm tra hoặc sửa mã trong ô **Mã trên ảnh**, rồi bấm **Lưu ảnh & mã tiếp →**. Công cụ lưu ảnh và hiển thị captcha mới.
- Bấm **Tự lấy đủ số ảnh** để lưu liên tiếp đến số lượng đã chọn; bấm **Dừng** nếu cần. Mỗi lần lấy có khoảng nghỉ ngắn.
- Bấm **↻ Đổi mã, bỏ ảnh này** để lấy captcha khác mà không lưu ảnh hiện tại.

Ảnh được đặt tên `M6PV9K--001.png`, `M6PV9K--002.png`... theo thứ tự trong thư mục. Nếu chưa có model hoặc model không đọc được mã, tên sẽ là `--001.png`. **Ảnh không có mã trong tên không dùng được để train**: hãy xem ảnh và đổi tên file thành dạng `M6PV9K--001.png` với mã đúng trước khi chạy `train.py`. Mã tự nhận diện cũng cần kiểm tra lại trước khi dùng làm nhãn huấn luyện.

## Tạo model

1. Thu thập **ít nhất 100 ảnh đã gán nhãn đúng**, nên có khoảng 450 ảnh đa dạng trước khi train. Ảnh `--001.png` chưa có nhãn sẽ bị bỏ qua. Có thể bổ sung PNG tự gán nhãn theo mẫu `ANSWER--id.png`, với `ANSWER` là 4–12 chữ/số. Dataset quá nhỏ hoặc có ký tự chỉ xuất hiện một lần sẽ khó học và dễ cho kết quả 0%.
2. Cài Python và các gói trong `requirements.txt` ở một môi trường riêng. Có thể train trên Google Colab: tải dataset lên Drive, cài requirements, rồi chạy `train.py` ở Colab. Model đầu ra gồm `model.keras` (kiến trúc và trọng số) cùng `charset.json` (bộ ký tự và độ chính xác kiểm tra).
3. Ví dụ train trên Windows PowerShell, từ thư mục `CaptchaAi`:

   ```powershell
   python -m pip install -r requirements.txt
   python train.py --dataset "$env:LOCALAPPDATA\FdiEInvoice\CaptchaDataset" --output "$env:LOCALAPPDATA\FdiEInvoice\CaptchaModel" --epochs 60
   ```

   **Chỉ dán từng dòng lệnh bên trong khối trên; không dán ba dấu nháy ngược bao quanh khối mã vào PowerShell.** Nếu thấy dấu nhắc `>>`, nhấn `Ctrl+C` rồi dán lại một dòng lệnh hoàn chỉnh.

   Với Colab: tải thư mục dataset và ba file `train.py`, `predict.py`, `requirements.txt` lên Drive. Mount Drive, cài gói và chạy train trong các cell:

   ```python
   from google.colab import drive
   drive.mount('/content/drive')
   %cd /content/drive/MyDrive/CaptchaAi
   !pip install -r requirements.txt
   !python train.py --dataset /content/drive/MyDrive/CaptchaDataset --output /content/drive/MyDrive/CaptchaModel --epochs 60
   ```

4. Nếu train trên Colab, chép **cả hai** file đầu ra vào `%LOCALAPPDATA%\FdiEInvoice\CaptchaModel` trên máy chạy ứng dụng. Cài Python và requirements trên máy đó để chạy dự đoán. Có thể đặt `FDI_CAPTCHA_PYTHON` thành đường dẫn Python đầy đủ và `FDI_CAPTCHA_MODEL_DIR` thành thư mục model khác.

Script giữ 20% ảnh để kiểm tra theo **cả chuỗi**. Chỉ khi `val_exact` đạt ít nhất **80%** thì `model.keras` và `charset.json` mới được cập nhật để ứng dụng dùng. Model chưa đạt được giữ ở `model.candidate.keras` và `charset.candidate.json` để xem lại; model đang dùng không bị ghi đè. Ứng dụng bỏ qua model cũ có `val_exact` dưới 80%.

Khi có model đạt yêu cầu, mỗi lần tải captcha ứng dụng tự dự đoán và điền vào ô. Có thể sửa kết quả trước khi bấm đăng nhập; nếu cổng TCT từ chối, ứng dụng tải captcha mới. Khi chưa có model đủ tốt hoặc model không nhận diện được, ô vẫn cho nhập tay.

Model này chỉ xử lý captcha ký tự dạng SVG hiện dùng trên Cổng TCT. Khi giao diện captcha thay đổi, cần thu thập và train lại bằng ảnh mới.
