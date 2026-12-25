# Lịch sử thay đổi

Dự án dùng [Semantic Versioning](https://semver.org/lang/vi/).

## 5.0.0

### Thêm mới
- **Dòng lệnh**: `compare`, `sync`, `snapshot`, `export`, `history`, `rollback`, có mã thoát cho lịch chạy và CI. Xem [docs/cli.md](docs/cli.md).
- **Lịch sử**: mọi lần ghi vào Target được lưu lại, hoàn tác bằng một nút.
- **Môi trường được bảo vệ**: đánh dấu server chỉ xem, hoặc phải gõ tên trước khi ghi. Áp dụng cho cả giao diện, API và dòng lệnh.
- **Quy tắc cột**: bỏ qua cột, hoặc che email, số điện thoại và dữ liệu nhạy cảm khi chép từ production về test.
- **Giao diện tiếng Anh**, cho cả báo cáo và dòng lệnh.

### Thay đổi
- API ghi (`/api/schema/deploy`, `/api/data/apply`, `/api/execute`) có thể trả lỗi với `errorCode`: `drift`, `confirm`, `readonly`. Xem [docs/api.md](docs/api.md).

## 4.3.0

### Thêm mới
- Lật trang và tìm kiếm trong danh sách dòng gần như tức thì, kể cả bảng hàng triệu dòng. Kết quả so sánh được lưu ở file tạm và tự xóa.
- Giữ kết quả, lựa chọn và tab đang mở sau khi F5.

### Thay đổi
- **Encrypt** bật mặc định cho kết nối mới. Project và kết nối đã lưu giữ nguyên thiết lập cũ.
- Chỉ giữ 8 phiên so sánh gần nhất trong bộ nhớ.

## 4.2.2

Bản sửa độ tin cậy. Nên nâng cấp nếu đang dùng 4.2.1 trở về trước.

### Sửa lỗi có thể làm hỏng dữ liệu hoặc báo sai
- IDENTITY của Target bị đặt thấp hơn Id lớn nhất khi tắt DELETE, lọc dòng hoặc chọn từng dòng, khiến lần INSERT sau bị trùng khóa.
- Target thay đổi sau lần so sánh bị ghi đè mà không báo. SqlSync giờ kiểm tra lại ngay trước khi ghi, dừng và hỏi.
- Bảng không có khóa bị báo "Giống nhau" khi chỉ khác khoảng trắng cuối chuỗi hoặc số `float` từ chữ số thứ 16.
- Object từng đổi tên bằng `sp_rename` hoặc chuyển schema được tạo ở Target với tên cũ.
- Temporal table bị tạo thành bảng thường. Giờ so sánh và triển khai được cả SYSTEM_VERSIONING, bảng lịch sử, retention.
- Tài khoản không có quyền UNMASK chép giá trị đã che đè lên dữ liệu thật.
- Khóa so sánh tự chọn bị trùng làm mất dòng. Giờ báo lỗi.

### Sửa lỗi khác
- Target có dòng mồ côi ở foreign key untrusted không còn làm hỏng lần đồng bộ.
- Bảng có `decimal` trên 28 chữ số, khóa `float` rất lớn, hoặc unique index có NULL giờ đồng bộ đúng.
- So sánh thêm: nén dữ liệu, fill factor, index bị disable, XML index, data masking, DDL trigger.
- Những thứ chưa hỗ trợ (partition, full-text, module mã hóa…) được liệt kê rõ thay vì im lặng bỏ qua.

## 4.2.1

### Sửa lỗi
- Nút ↻ cạnh ô Database chỉ hiện database trùng với tên đang có trong ô. Danh sách giờ luôn hiện đầy đủ, gõ để lọc, chọn được bằng bàn phím.
- Danh sách bảng không cập nhật sau khi triển khai hoặc đồng bộ.
- Sau khi F5, chọn snapshot khác trong danh sách không có tác dụng.
- Trình duyệt có thể dùng giao diện cũ sau khi nâng cấp phiên bản.
- Các nút tải lại giờ hiện trạng thái đang tải và kết quả.

## 4.2.0 – 2026-12-23

Bản public đầu tiên.

### Thêm mới
- Lọc dòng bằng điều kiện WHERE theo từng bảng.
- Chọn từng dòng INSERT, UPDATE, DELETE để đồng bộ, có tìm kiếm và phân trang.
- Gợi ý cách xử lý khi đồng bộ một phần dòng làm vi phạm khóa ngoại.

### Sửa lỗi
- Dòng DDL dài bên Source tràn đè lên cột Target, trong cả giao diện và báo cáo HTML.
- Wizard triển khai tràn khỏi màn hình ở bước Script.

### Bảo mật
- Từ chối request có `Host` khác localhost để chống DNS rebinding.
- Trình duyệt không còn lưu mật khẩu nằm trong connection string khi không tick "Ghi nhớ mật khẩu".

## 4.1.0
- Chọn bảng cần so sánh, kèm số dòng ở hai bên.

## 4.0.0
- Phát hiện đổi tên bảng và cột.
- So sánh user-defined type, table type, extended property, quyền, user, role.
- Backup trước khi triển khai, script rollback cho cấu trúc và dữ liệu.
- Đồng bộ dữ liệu bằng `SqlBulkCopy` và lệnh set-based.

## 3.0.0
- Hỗ trợ indexed view, phụ thuộc `SCHEMABINDING`, FK vòng. Thêm bộ test ERP.

## 2.0.0
- Snapshot, thư mục script, review và cảnh báo, project, bộ lọc, báo cáo.

## 1.0.0
- So sánh và đồng bộ cấu trúc, dữ liệu giữa hai database.
