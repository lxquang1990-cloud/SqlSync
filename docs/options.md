# Tùy chọn và giá trị mặc định

Giá trị mặc định là cấu hình khuyến nghị: an toàn và giữ dữ liệu. Nút **Khôi phục mặc định** nằm trong panel **⚙ Tùy chọn**.

| Nhóm | Tùy chọn | Mặc định | Ghi chú |
|---|---|---|---|
| Đổi tên | Tự phát hiện đổi tên bảng / cột | **Bật** | Dùng `sp_rename` thay cho DROP + ADD, nên giữ được dữ liệu. Bảng: trùng ≥ 70% cột và cùng PK. Cột: cùng kiểu, tên gần giống hoặc cùng vị trí, và ghép cặp phải là duy nhất. Trường hợp mơ hồ chỉ hiện **gợi ý**, không tự đổi |
| | Khai báo đổi tên | trống | `dbo.KhachHang -> Customer`, `dbo.Product.TenSP -> ProductName` |
| Đối tượng mở rộng | User-defined type / table type | **Bật** | Đổi table type thì tự drop & tạo lại các proc phụ thuộc |
| | Extended property (MS_Description…) | **Bật** | Bảng, cột, proc, view, type, schema, index |
| | Quyền GRANT / DENY | Tắt | Quyền thường khác nhau giữa các môi trường |
| | User / Role | Tắt | User gắn login: chỉ tạo khi login có trên server Target |
| | Giữ quyền & mô tả khi object bị tạo lại | **Bật** | Rebuild bảng, đổi loại module, view SCHEMABINDING… thì cấp lại quyền / mô tả đang có |
| Triển khai | Backup trước khi triển khai | **Snapshot cấu trúc** | Hoặc `BACKUP DATABASE … COPY_ONLY`, hoặc không backup |
| | Sinh script rollback | **Bật** | Script đưa cấu trúc Target về trạng thái trước (đổi tên ngược, type, quyền…) |
| Dữ liệu | Cách áp dụng | **SqlBulkCopy + set-based** | INSERT bằng bulk copy. UPDATE/DELETE: bulk vào bảng tạm rồi 1 lệnh JOIN |
| | Sinh script rollback dữ liệu | **Bật** | Đảo ngược INSERT ↔ DELETE, UPDATE về giá trị cũ |

Ở chế độ script, câu lệnh UPDATE/DELETE được tham số hóa qua `sp_executesql` để SQL Server tái sử dụng execution plan. Trên bảng có indexed view, cách này nhanh hơn khoảng 15 lần.

## Bỏ qua khi so sánh cấu trúc

| Tùy chọn | Mặc định |
|---|---|
| Khoảng trắng trong code | **Bỏ qua** |
| Thứ tự cột | **Bỏ qua** |
| IDENTITY seed | **Bỏ qua** |
| Comment trong code, hoa/thường trong code | So sánh |
| Collation | So sánh |
| Nén dữ liệu, fill factor | So sánh |
| Tên constraint, trạng thái trigger | So sánh |
| Index (trừ PK/Unique), foreign key, check constraint | So sánh |

## Triển khai và dữ liệu

| Tùy chọn | Mặc định |
|---|---|
| Tự thêm đối tượng phụ thuộc | **Bật** |
| `sp_refreshview` cho view bị ảnh hưởng | **Bật** |
| FK/CHECK mới tạo `WITH NOCHECK` | Tắt |
| Đồng bộ INSERT, UPDATE, DELETE | **Bật** cả ba |
| Tạm tắt FK và trigger khi đồng bộ | **Bật** |
| Đồng bộ giá trị IDENTITY hiện tại | **Bật** |
| Số dòng mỗi batch | 500 |
| Chạy trong transaction | **Bật** |

## Bộ lọc đối tượng

Bộ lọc dùng chung cho cả tab Cấu trúc và tab Dữ liệu. Có thể lọc theo loại đối tượng, theo schema, hoặc theo wildcard:

```text
dbo.Order*     mọi đối tượng dbo bắt đầu bằng Order
sales.*        cả schema sales
*_bak          tên kết thúc bằng _bak, ở mọi schema
```
