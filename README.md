# ContextTranslate Desktop (Windows)

Ứng dụng dịch thuật theo ngữ cảnh trên Windows được xây dựng bằng **C# WPF (.NET 10)**, hỗ trợ **Windows OCR offline**, chụp vùng màn hình dịch nhanh, dịch khi copy đúp và quản lý thẻ học **Anki**.

> **Phiên bản di động:** Nếu bạn tìm bản Mobile, xem tại [ContextTranslate](https://github.com/coop2105/ContextTranslate) — [Tải bản mới nhất](https://github.com/coop2105/ContextTranslate/releases).

## Tính năng chính
- **Windows OCR Offline:** Nhận diện văn bản trực tiếp trên máy (không cần mạng), tự động lọc nhiễu và gộp các dòng trong cùng khung thoại.
- **Chụp màn hình dịch nhanh (`ScreenCaptureOverlay`):** Khoanh vùng bất kỳ trên màn hình và hiển thị kết quả ngay trên lớp phủ (`OcrResultOverlay`).
- **Dịch khi nhấn đúp `Ctrl + C` (`DoubleCopyHook`):** Hiển thị cửa sổ dịch nhanh (`PopupWindow`) ngay tại chỗ.
- **Dịch thuật AI (`AiTranslator`):** Hỗ trợ dịch theo ngữ cảnh.
- **Quản lý thẻ Anki (`AnkiBrowserWindow`):** Lưu và duyệt từ vựng ngay trong ứng dụng.

## Cài đặt & Sử dụng
1. Truy cập mục [**Releases**](https://github.com/coop2105/ContextTranslate-Desktop/releases/latest).
2. Tải file bộ cài **`ContextTranslate_Setup.exe`**.
3. Chạy file cài đặt (nếu Windows hiện cảnh báo *Windows protected your PC*, chọn **More info → Run anyway**).
4. Sau khi cài xong, mở ứng dụng từ **Windows Search**, **Start Menu** hoặc shortcut trên Desktop.

## Build từ mã nguồn
### Yêu cầu
- Windows 10/11 (x64)
- .NET 10 SDK / Visual Studio hỗ trợ WPF
- [Inno Setup](https://jrsoftware.org/isinfo.php) *(nếu muốn đóng gói lại file `Setup.exe`)*

### Đóng gói
1. Publish dự án với cấu hình `win-x64`, `Self-contained`, `Produce single file`.
2. Mở file `ContextTranslate.iss` bằng Inno Setup, cập nhật đường dẫn thư mục `publish\win-x64` ở mục `[Files]`.
3. Nhấn `Ctrl + F9` (**Build → Compile**) để xuất file `ContextTranslate_Setup.exe` trong thư mục `Output/`.

## Liên kết
- **Tải bản Windows mới nhất:** [Releases](https://github.com/coop2105/ContextTranslate-Desktop/releases)
- **Phiên bản Mobile:** [ContextTranslate](https://github.com/coop2105/ContextTranslate) ([Releases](https://github.com/coop2105/ContextTranslate/releases))
