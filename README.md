<p align="center"><img src="docs/images/banner.png" alt="SqlSync – so sánh và đồng bộ database SQL Server" width="100%"></p>

<p align="center">
  <a href="https://github.com/lxquang1990-cloud/SqlSync/actions/workflows/ci.yml"><img src="https://github.com/lxquang1990-cloud/SqlSync/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/lxquang1990-cloud/SqlSync/releases/latest"><img src="https://img.shields.io/github/v/release/lxquang1990-cloud/SqlSync?color=2563eb" alt="Phiên bản mới nhất"></a>
  <img src="https://img.shields.io/badge/.NET-8.0-512bd4" alt=".NET 8">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-15803d" alt="Giấy phép MIT"></a>
</p>

<p align="center"><b>Tiếng Việt</b> · <a href="README.en.md">English</a></p>

SqlSync so sánh hai database Microsoft SQL Server rồi đưa Target về giống hệt Source, cả cấu trúc lẫn dữ liệu. Hai database có thể nằm trên hai server khác nhau. Công cụ chạy trên máy của bạn và dùng qua trình duyệt.

<p align="center"><img src="docs/images/demo.gif" alt="Demo: so sánh, xem diff, xem cảnh báo, triển khai cấu trúc, đồng bộ dữ liệu" width="900"></p>
<p align="center"><sub>Demo trên database ERP mẫu: 20 đối tượng và khoảng 61.000 dòng khác nhau, đồng bộ xong còn 0.</sub></p>

## Bắt đầu nhanh

**Bản build sẵn, không cần cài .NET.** Tải file cho hệ điều hành của bạn ở trang [Releases](https://github.com/lxquang1990-cloud/SqlSync/releases/latest), giải nén, rồi chạy `SqlSync.exe` (Windows) hoặc `./SqlSync` (Linux, macOS). Mở <http://localhost:5080>; trên Windows trình duyệt tự mở.

**Từ source, cần [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0):**

```bash
git clone https://github.com/lxquang1990-cloud/SqlSync.git
cd SqlSync
dotnet run --project src/SqlSync.Web
```

Đổi cổng bằng `--urls http://localhost:6000`.

> [!CAUTION]
> SqlSync **ghi trực tiếp vào Target**. Hãy thử trên bản sao trước, và luôn có backup trước khi chạy trên môi trường thật.

## Tính năng

### Diff cấu trúc từng dòng

So sánh bảng, index, khóa, view, procedure, function, trigger và nhiều đối tượng khác. Tự phát hiện cột hoặc bảng được đổi tên để giữ dữ liệu thay vì xóa rồi tạo lại.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/schema-diff-dark.png">
  <img src="docs/images/schema-diff-light.png" alt="Diff DDL giữa Source và Target">
</picture>

### Cảnh báo mất dữ liệu trước khi chạy

Bước review kiểm tra trực tiếp dữ liệu trên Target và cho biết chính xác bao nhiêu dòng bị ảnh hưởng.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/review-dark.png">
  <img src="docs/images/review-light.png" alt="Wizard triển khai với cảnh báo mất dữ liệu">
</picture>

### Đồng bộ đúng những dòng bạn chọn

Xem giá trị cũ và mới của từng ô, lọc bằng điều kiện WHERE, hoặc tick từng dòng INSERT, UPDATE, DELETE.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/rows-dark.png">
  <img src="docs/images/rows-light.png" alt="Chọn từng dòng dữ liệu để đồng bộ">
</picture>

### Che dữ liệu nhạy cảm, bảo vệ production

Chép dữ liệu production về test mà không mang theo email hay số điện thoại thật. Đánh dấu server chỉ xem, hoặc phải gõ tên trước khi ghi.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/rules-dark.png">
  <img src="docs/images/rules-light.png" alt="Quy tắc cột: che email và số điện thoại">
</picture>

### Lịch sử và hoàn tác

Mọi lần ghi vào Target đều được lưu lại, kèm nút hoàn tác.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/history-dark.png">
  <img src="docs/images/history-light.png" alt="Lịch sử đồng bộ với nút hoàn tác">
</picture>

### Chạy bằng dòng lệnh

```bash
SqlSync sync --source env:PROD_DB --target env:TEST_DB --yes --rule "*.Email = email"
```

Có mã thoát rõ ràng cho lịch chạy và CI. Xem [hướng dẫn dòng lệnh](docs/cli.md).

### Và còn nữa

| | |
|---|---|
| **Nguồn so sánh** | Database, snapshot, hoặc thư mục script `.sql` trong Git, kết hợp tùy ý |
| **An toàn** | Dừng lại nếu Target đã thay đổi sau lần so sánh, chạy trong transaction, snapshot hoặc `BACKUP DATABASE` trước khi triển khai, sinh script rollback, gõ tên Target để xác nhận |
| **Phụ thuộc** | Tự thêm đối tượng liên quan và sắp đúng thứ tự, kể cả FK vòng và view `SCHEMABINDING` |
| **Hiệu năng** | So sánh dạng streaming, ghi bằng `SqlBulkCopy`: khoảng 61.000 thay đổi trong khoảng 12 giây trên bộ test ERP; lật trang tức thì trên bảng hàng triệu dòng |
| **Bộ lọc** | Theo bảng, loại đối tượng, schema, wildcard |
| **Báo cáo** | HTML và Excel |
| **Project** | Lưu kết nối, tùy chọn, bộ lọc; mật khẩu được mã hóa |
| **Tự động hóa** | [Dòng lệnh](docs/cli.md) và [HTTP API](docs/api.md) |
| **Ngôn ngữ** | Tiếng Việt và tiếng Anh |

## Cách hoạt động

```mermaid
flowchart LR
  S[(Source)] --> C{So sánh}
  T[(Target)] --> C
  C --> D[Xem diff<br>và chọn]
  D --> R[Review<br>và cảnh báo]
  R --> B[Backup +<br>script rollback]
  B --> X[Chạy trong<br>transaction]
  X -->|Thành công| V[So sánh lại]
  X -->|Lỗi| K[Rollback]
```

Chi tiết về thuật toán và thứ tự script nằm trong [Kiến trúc](docs/architecture.md).

## Phạm vi hỗ trợ

| Đối tượng | Hỗ trợ |
|---|---|
| Bảng | Cột, IDENTITY, computed, DEFAULT, PK, UNIQUE, FK, CHECK, index (kể cả filtered, INCLUDE, columnstore, XML), nén dữ liệu, data masking, temporal table |
| Code | View (kể cả indexed view), stored procedure, function, trigger, DDL trigger |
| Khác | Schema, sequence, synonym, user-defined type, table type, extended property |
| Tùy chọn, mặc định tắt | Quyền GRANT/DENY, user, role |
| **Chưa hỗ trợ** | Partition, full-text, memory-optimized table, CLR, module `WITH ENCRYPTION`. SqlSync liệt kê rõ khi gặp những thứ này |

Bộ test chạy trên SQL Server 2022. Các phiên bản khác chưa được kiểm thử.

Alias type đang được dùng làm kiểu cột sẽ không tự đổi. SqlSync cảnh báo để bạn xử lý thủ công.

## Tài liệu

- [Hướng dẫn sử dụng](docs/user-guide.md)
- [Tùy chọn và giá trị mặc định](docs/options.md)
- [Kiến trúc](docs/architecture.md)
- [Dòng lệnh](docs/cli.md)
- [API](docs/api.md)
- [Báo cáo test](docs/testing-report.md)
- [Lịch sử thay đổi](CHANGELOG.md)

## Đóng góp và bảo mật

Xem [CONTRIBUTING.md](CONTRIBUTING.md) để chạy test và gửi pull request. SqlSync không có đăng nhập và chỉ nên chạy trên máy local; xem [SECURITY.md](SECURITY.md).

## Giấy phép

[MIT](LICENSE).

<sub>SqlSync là dự án độc lập, không liên kết với Microsoft. SQL Server là nhãn hiệu của Microsoft Corporation.</sub>
