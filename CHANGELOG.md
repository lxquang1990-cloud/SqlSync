# Lịch sử thay đổi

Dự án dùng [Semantic Versioning](https://semver.org/lang/vi/).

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
