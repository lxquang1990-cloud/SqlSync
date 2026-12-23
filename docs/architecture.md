# Kiến trúc

SqlSync là một ứng dụng ASP.NET Core 8 chạy local. Giao diện là HTML/CSS/JS thuần, không có bước build frontend.

```mermaid
flowchart LR
  subgraph In["Nguồn so sánh"]
    DB[(Database)]
    SNP[Snapshot]
    DIR[Thư mục script]
  end
  DB --> SR[SchemaReader]
  DIR --> SH[(Shadow DB tạm)] --> SR
  SR --> M[DbModel]
  SNP --> M
  M --> SC[SchemaComparer]
  SC --> RV[SchemaReview]
  RV --> EX[ScriptExecutor]
  DB --> DC[DataComparer]
  DC --> BK[SqlBulkCopy + set-based]
  EX --> T[(Target)]
  BK --> T
```

## Thành phần

| File trong `src/SqlSync.Web` | Trách nhiệm |
|---|---|
| `Program.cs` | Minimal API và host web |
| `Core/Models.cs` | `ConnInfo`, `DbModel` và model của từng loại đối tượng |
| `Core/SchemaReader.cs` | Đọc catalog `sys.*` thành `DbModel` |
| `Core/Sources.cs` | Snapshot, thư mục script, shadow database |
| `Core/SchemaComparer.cs`, `Core/SchemaExtras.cs` | So sánh cấu trúc, phát hiện đổi tên, sinh script đồng bộ |
| `Core/Ddl.cs` | Sinh DDL T-SQL |
| `Core/Review.cs` | Đối tượng phụ thuộc và cảnh báo mất dữ liệu |
| `Core/DeploySafety.cs` | Backup và script rollback cấu trúc |
| `Core/ScriptExecutor.cs` | Chạy script theo batch `GO`, trong transaction |
| `Core/DataComparer.cs` | So sánh và đồng bộ dữ liệu |
| `Core/SqlValue.cs`, `Core/RowFile.cs` | So sánh giá trị, literal T-SQL, file tạm dạng binary |
| `Core/Reports.cs` | Báo cáo HTML và Excel |
| `Core/Projects.cs` | Project và mã hóa mật khẩu |
| `Core/Jobs.cs` | Job chạy nền, tiến độ, hủy |

## Đồng bộ cấu trúc

Script được sắp theo thứ tự an toàn:

1. Drop foreign key liên quan.
2. Drop module bị thay đổi loại, và view/function `SCHEMABINDING` tham chiếu bảng sắp đổi (tính cả phụ thuộc bắc cầu).
3. Drop bảng thừa.
4. Tạo schema, type, sequence.
5. Đổi tên và ALTER bảng, sau đó tạo bảng mới.
6. Tạo lại foreign key.
7. Tạo hoặc `ALTER` module theo thứ tự phụ thuộc, kèm index của indexed view.
8. `sp_refreshview` cho view bị ảnh hưởng.

Một số thay đổi `ALTER COLUMN` không làm được, ví dụ thêm hoặc bỏ `IDENTITY`. Khi đó bảng được **rebuild**: tạo bảng mới, copy dữ liệu, rồi đổi tên.

Module dùng `ALTER` thay vì `CREATE OR ALTER`, để định nghĩa SQL Server lưu lại trùng từng byte với Source.

## So sánh dữ liệu

Hai bên được đọc song song theo thứ tự khóa rồi **merge-join dạng streaming**, nên không phải nạp cả bảng vào RAM. Khóa dạng chuỗi được sắp bằng `COLLATE Latin1_General_100_BIN2` để hai database khác collation vẫn cho cùng thứ tự. Nếu thứ tự không khớp, engine tự chuyển sang so sánh bằng hash.

## Đồng bộ dữ liệu

Việc ghi được chia làm hai pha:

1. **Chỉ đọc.** Ghi thay đổi ra file tạm và sinh script rollback.
2. **Ghi trong một transaction.** Tạm tắt FK và trigger. INSERT dùng `SqlBulkCopy`. UPDATE và DELETE được bulk vào bảng tạm rồi chạy một lệnh JOIN. Cuối cùng bật lại FK `WITH CHECK`, để constraint vẫn ở trạng thái *trusted*.

Chế độ **script** tham số hóa từng câu lệnh qua `sp_executesql` để SQL Server tái sử dụng execution plan. Trên bộ test ERP, cách này giảm thời gian từ khoảng 214 giây xuống khoảng 14 giây.
