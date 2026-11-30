# Tự nhận diện captcha Cổng TCT

Ứng dụng lưu ảnh captcha dạng PNG **chỉ sau khi đăng nhập thành công**. Tên file gồm đáp án đã được cổng TCT xác thực, ví dụ `CB99YC--a1b2....png`. Ảnh nằm trong `%LOCALAPPDATA%\FdiEInvoice\CaptchaDataset`. Không lưu mật khẩu, token hay khóa captcha vào dataset.

## Tạo model

1. Dùng cửa sổ đồng bộ như bình thường để thu thập captcha có nhãn. Khoảng vài trăm ảnh đa dạng thường hữu ích hơn một bộ nhỏ; cần xem tỉ lệ đúng trên tập kiểm tra trước khi dùng model. Có thể bổ sung ảnh PNG tự gán nhãn theo mẫu `ANSWER--id.png`, với `ANSWER` là 4–12 chữ/số.
2. Cài Python và các gói trong `requirements.txt` ở một môi trường riêng. Có thể train trên Google Colab: tải dataset lên Drive, cài requirements, rồi chạy `train.py` ở Colab. Model đầu ra gồm `model.keras` (kiến trúc và trọng số) cùng `charset.json` (bộ ký tự và độ chính xác kiểm tra).
3. Ví dụ train trên Windows PowerShell, từ thư mục `CaptchaAi`:

   ```powershell
   python -m pip install -r requirements.txt
   python train.py --dataset "$env:LOCALAPPDATA\FdiEInvoice\CaptchaDataset" --output "$env:LOCALAPPDATA\FdiEInvoice\CaptchaModel" --epochs 60
   ```

   Với Colab: tải thư mục dataset và ba file `train.py`, `predict.py`, `requirements.txt` lên Drive. Mount Drive, cài gói và chạy train trong các cell:

   ```python
   from google.colab import drive
   drive.mount('/content/drive')
   %cd /content/drive/MyDrive/CaptchaAi
   !pip install -r requirements.txt
   !python train.py --dataset /content/drive/MyDrive/CaptchaDataset --output /content/drive/MyDrive/CaptchaModel --epochs 60
   ```

4. Nếu train trên Colab, chép **cả hai** file đầu ra vào `%LOCALAPPDATA%\FdiEInvoice\CaptchaModel` trên máy chạy ứng dụng. Cài Python và requirements trên máy đó để chạy dự đoán. Có thể đặt `FDI_CAPTCHA_PYTHON` thành đường dẫn Python đầy đủ và `FDI_CAPTCHA_MODEL_DIR` thành thư mục model khác.

Khi model đã có, mỗi lần tải captcha ứng dụng tự dự đoán và điền vào ô. Có thể sửa kết quả trước khi bấm đăng nhập; nếu cổng TCT từ chối, ứng dụng tải captcha mới. Khi chưa có model hoặc model không nhận diện được, ô vẫn cho nhập tay. Chỉ dùng model khi `val_exact` trong `charset.json` đạt mức phù hợp với dữ liệu thật; chỉ số này được đo trên 20% ảnh giữ lại theo nhãn đầy đủ, không tính theo từng ký tự.

Model này chỉ xử lý captcha ký tự dạng SVG hiện dùng trên Cổng TCT. Khi giao diện captcha thay đổi, cần thu thập và train lại bằng ảnh mới.
