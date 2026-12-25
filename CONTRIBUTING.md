# Đóng góp cho SqlSync

Cảm ơn bạn đã quan tâm. Với thay đổi lớn, hãy mở issue để trao đổi trước khi viết code.

## Chạy test

Cần .NET 8 SDK, Docker, Python 3, Node.js 18 trở lên, và môi trường có bash (Linux hoặc WSL). Hai container SQL Server cần khoảng 4 GB RAM.

```bash
docker compose -f tests/docker-compose.yml up -d --wait   # hai instance SQL Server 2022
(cd tests && npm install && npx playwright install chromium)
tests/restart.sh                                          # build và chạy ở cổng 5080
tests/run_everything.sh                                   # khoảng 15 phút
```

Đặt `SKIP_UI=1` để bỏ qua test giao diện. Mật khẩu `sa` trong thư mục `tests/` chỉ dùng cho container local.

## Gửi pull request

1. Tạo branch từ `main`.
2. Thêm hoặc cập nhật test cho phần thay đổi. Lỗi sinh script nên có test so sánh lại sau khi đồng bộ.
3. Chạy `tests/run_everything.sh` và chắc chắn mọi mục đều đạt.
4. Thêm một dòng vào `CHANGELOG.md` nếu người dùng nhận thấy thay đổi.

Giao diện viết bằng tiếng Việt. Khi thêm hoặc sửa một câu, thêm bản dịch vào `wwwroot/en.json`; `tests/ui_v5.js` báo lỗi nếu còn chữ tiếng Việt trong bản tiếng Anh.

Giao diện là JS thuần, không có bước build. Nếu giao diện đổi nhiều, chạy lại `node docs/images/capture.js` để cập nhật ảnh trong README.

## Phát hành

Cập nhật `<Version>` trong `SqlSync.Web.csproj` và `CHANGELOG.md`, rồi push tag:

```bash
git tag v5.0.0 && git push origin v5.0.0
```

Workflow `release.yml` build cho Windows, Linux, macOS và tạo GitHub Release.
