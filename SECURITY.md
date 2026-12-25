# Bảo mật

## Mô hình sử dụng

SqlSync là công cụ chạy trên máy cá nhân. **API không có đăng nhập**: ai truy cập được cổng của SqlSync đều có thể dùng nó để đọc, ghi database mà họ có thông tin kết nối, và mở được project đã lưu mật khẩu.

- Mặc định SqlSync chỉ lắng nghe trên `localhost:5080` và từ chối request có `Host` khác `localhost`, `127.0.0.1`, `[::1]`.
- Không mở SqlSync ra mạng nội bộ hoặc Internet bằng `--urls http://0.0.0.0:…`. Nếu thật sự cần, hãy đặt sau reverse proxy có xác thực và tự cấu hình `AllowedHosts` trong `appsettings.json`.

## Dữ liệu nhạy cảm

- **Trong file project:** mật khẩu chỉ được lưu khi tick **Ghi nhớ mật khẩu**. Mật khẩu và connection string được mã hóa bằng ASP.NET Data Protection. Windows bảo vệ thêm khóa bằng DPAPI. Trên Linux và macOS, khóa nằm trong thư mục profile của user và không được mã hóa thêm.
- **Trong trình duyệt:** khi tick **Ghi nhớ mật khẩu**, mật khẩu của lần kết nối gần nhất nằm ở `localStorage` dưới dạng văn bản thường. Không tick thì mật khẩu không được lưu. Không dùng tùy chọn này trên máy dùng chung.
- Thư mục `output/` chứa script, rollback và báo cáo **có dữ liệu thật** từ database. Không đưa thư mục này lên Git. File `.gitignore` của repo đã loại trừ sẵn.
- Khi so sánh dữ liệu, các dòng khác biệt được ghi vào thư mục tạm của hệ điều hành để xem nhanh, và bị xóa khi so sánh lại hoặc khi tắt SqlSync. Nếu ứng dụng bị tắt đột ngột, file còn lại được dọn ở lần chạy sau.
- Môi trường được bảo vệ giúp tránh nhầm lẫn, không phải cơ chế phân quyền: ai sửa được `output/environments.json` đều tắt được nó. Hãy cấp quyền chỉ đọc trên SQL Server cho những nơi không được ghi.
- Quy tắc cột che dữ liệu bằng HMAC với khóa ở profile của user. Ai có khóa này vẫn có thể dò ngược giá trị dễ đoán như số điện thoại.
- Dùng tài khoản SQL có quyền tối thiểu cần thiết. Với Source, quyền đọc là đủ.
- Điều kiện lọc dòng (WHERE) được ghép nguyên văn vào câu truy vấn. Chỉ nhập điều kiện do bạn tự viết.

## Báo lỗ hổng

Vui lòng không mở issue công khai. Hãy dùng **Security → Report a vulnerability** trên GitHub.
