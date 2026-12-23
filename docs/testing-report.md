# Báo cáo test SqlSync – DB có FK, index, stored procedure

**Ngày test:** 29/10/2026  
**Môi trường:** 2 instance SQL Server 2022 (16.0.4305) riêng biệt  
- ErpSrc: `localhost,14331`
- ErpTgt: `localhost,14332`

**Cách chạy lại:** xem [CONTRIBUTING.md](../CONTRIBUTING.md)

## 1. Bộ dữ liệu test (ERP 3 schema `hr`, `inv`, `sales`)

| Nhóm | Nội dung đưa vào test |
|---|---|
| **Khóa ngoại** | FK tự tham chiếu (`Employee.ManagerId`, `Department.ParentDeptId`, `Category.ParentId`) · FK vòng `Department ↔ Employee` · FK composite (`Stock`, `OrderLineDiscount → OrderLine`) · FK tới UNIQUE không phải PK (`Shipment.OrderNo → Order.OrderNo`) · `ON DELETE CASCADE`, `ON UPDATE CASCADE`, `ON DELETE SET NULL` · FK bị disable (`NOCHECK`) và có dòng vi phạm |
| **Index** | PK NONCLUSTERED + clustered index riêng · unique / filtered (`WHERE Email IS NOT NULL`) · cột DESC · INCLUDE · index trên computed column PERSISTED · nonclustered columnstore · index trên **indexed view** (SCHEMABINDING) · `IGNORE_DUP_KEY` |
| **Code** | proc → proc → scalar function · trigger AFTER INSERT/UPDATE/DELETE · inline TVF đệ quy (CTE) · view lồng view · tên cột trùng từ khóa (`[LineNo]`) |
| **Dữ liệu** | 220 nhân viên, 500 sản phẩm, 1.500 tồn kho, 1.000 khách hàng, 20.000 đơn, 60.000 dòng đơn, 2.000 phiếu giao (~85.000 dòng) |

## 2. Kịch bản

| Kịch bản | Mô tả | Khác biệt cấu trúc | Khác biệt dữ liệu |
|---|---|---|---|
| **A** | Source bản mới → Target bản cũ | 20 object: 7 bảng sửa, 1 bảng mới, 1 bảng thừa, 11 proc/function/view/trigger | ~62.000 dòng: INSERT 6.159 · UPDATE 55.269 · DELETE 11 |
| **B** | Thay đổi tăng dần trên Source sau khi đã đồng bộ | 13 object (chi tiết bên dưới) | data cascade theo |
| **C** | Đảo chiều: cấu trúc/dữ liệu bản cũ ghi đè bản mới | 20 object: drop indexed view, columnstore, bảng, FK vòng… | ngược với A |

Chi tiết thay đổi ở kịch bản B:
- Đổi kiểu cột mà indexed view đang dùng: `UnitPrice decimal(18,2) → (19,4)`.
- Đổi kiểu khóa chính `Warehouse.WhCode char(4) → varchar(6)`, lan qua PK, FK và columnstore của `Stock` và FK composite của `Shipment`.
- Đổi FK `SET NULL → NO ACTION`.
- Thêm cột NOT NULL có DEFAULT và CHECK.
- Thêm bảng con có FK composite.
- Thêm function SCHEMABINDING và proc mới.
- Disable trigger.

## 3. Các bước kiểm chứng (27 kiểm tra / kịch bản)

1. Phát hiện khác biệt → Review (cảnh báo mất dữ liệu) → triển khai cấu trúc (trong transaction) → so sánh lại = **giống hệt**.
2. So sánh dữ liệu → đồng bộ (tắt FK/trigger, bật lại `WITH CHECK`) → so sánh lại = **giống hệt**.
3. **Kiểm chứng độc lập bằng truy vấn trực tiếp `sys.*`** (không dùng SqlSync):
   - FK: danh sách, cascade, trạng thái disable giống nhau; FK đang bật đều *trusted*; `DBCC CHECKCONSTRAINTS` không lỗi.
   - Index: tên, loại, unique, filter, cột key/DESC/INCLUDE giống nhau, kể cả index trên view.
   - Module: hash SHA-256 định nghĩa của proc/function/view/trigger trùng khớp từng byte; không có tham chiếu gãy.
   - Chạy proc / view ở cả 2 DB và so kết quả: `usp_TopCustomers`, `usp_OrgChart` (đệ quy), `usp_StockReport`, `usp_OrderNet`, `vOrderSummary`, `vCustomerRevenue`.
   - Chuỗi `usp_CreateOrder → usp_AddLine → usp_RecalcOrderTotal → fn_OrderTotal + trigger` cho tổng đúng.
   - Hành vi ràng buộc giống nhau ở 2 bên: cascade delete, SET NULL / NO ACTION, chặn xóa của FK tự tham chiếu và FK vòng, CHECK, unique filtered.
4. Snapshot Source ↔ Target = giống hệt; xuất thư mục script rồi dựng lại bằng shadow DB = giống hệt Source.

## 4. Kết quả

| Kịch bản | Kết quả |
|---|---|
| A | **27/27 đạt** |
| B | **27/27 đạt** |
| C | **27/27 đạt** |
| Hồi quy bộ test cũ (SalesSrc/SalesTgt, 2 chiều, snapshot, thư mục script, filter, UI Playwright) | đạt |

## 5. Lỗi phát hiện trong quá trình test và đã sửa

| # | Lỗi | Mức độ | Cách sửa |
|---|---|---|---|
| 1 | Index trên **indexed view** không được đọc, so sánh hay tạo lại → Target mất index của view | Cao | Đọc index trên view. So sánh như một phần của view. Tạo lại index sau CREATE/ALTER VIEW (vì ALTER VIEW xóa index của view). Nếu view chỉ khác index thì chỉ drop/create đúng index đó |
| 2 | Bảng có cột bị đổi nhưng đang được view/function **SCHEMABINDING** tham chiếu → ALTER lỗi | Cao | Tự phát hiện (tính cả phụ thuộc bắc cầu), drop trước và tạo lại sau, kèm index |
| 3 | Thêm cột rồi thêm CHECK/INDEX tham chiếu cột đó **trong cùng batch** → lỗi compile *Invalid column name* | Cao | Tách batch (`GO`) sau bước thay đổi cột |
| 4 | Dùng `CREATE OR ALTER` thì SQL Server lưu thành `CREATE␣␣␣` → định nghĩa lệch khoảng trắng so với Source | Trung bình | Dùng `ALTER` (SQL Server lưu lại đúng `CREATE`) → định nghĩa trùng từng byte |
| 5 | Đọc thư mục script: dòng comment ngay sau `GO` bị nuốt → proc/function lệch so với Source | Trung bình | Sửa regex tách batch (`GO` chỉ khớp trên đúng dòng của nó) |
| 6 | Cảnh báo "mất dữ liệu" khi DROP cột tính toán (computed) | Thấp | Hạ xuống mức thông tin |

## 6. Ghi chú

- Khi FK là `NO ACTION`, lệnh xóa dòng cha vẫn bị chặn ở cả 2 bên. Đây là hành vi đúng: Target giống Source.
- Tên PK do hệ thống tự sinh (`PK__OrderNot__…`) khác nhau giữa 2 server. SqlSync coi các constraint tự đặt tên là tương đương theo định nghĩa.
- Script và log chi tiết nằm trong `output/` (`schema_sync_*.sql`, `data_sync_*.sql`).


---

# Bổ sung v4 – Tùy chọn mới

**Bộ test:** `tests/v4/v4_test.py`
- DB `RenSrc` / `RenTgt`, kèm `RenTgtRef` là bản gốc dùng để so sau rollback.
- DB ERP cho phần dữ liệu.

| Kiểm tra | Kết quả |
|---|---|
| Tự phát hiện đổi tên bảng `Client → Customer` (có thêm cột) và cột `ProdName → ProductName`, `Price → UnitPrice` | đạt |
| Cột mơ hồ (`Col1/Col2 ↔ ColA/ColB`) chỉ gợi ý, không tự đổi | đạt |
| Đổi tên giữ nguyên dữ liệu (500 khách hàng, 200 sản phẩm, 2.000 đơn), FK / CHECK / index / extended property đi theo | đạt |
| `sp_rename` cột đang có CHECK: tự drop CHECK trước, tạo lại sau | đạt |
| User-defined type mới, table type thay đổi (tự drop & tạo lại proc dùng TVP), proc chạy được | đạt |
| Extended property, quyền GRANT/DENY, user/role/membership giống Source sau triển khai | đạt |
| Rebuild bảng (thêm IDENTITY) vẫn giữ quyền và mô tả, cả khi tắt so sánh quyền | đạt |
| Snapshot tự động / `BACKUP DATABASE COPY_ONLY` trước khi triển khai | đạt |
| Chạy script rollback cấu trúc: Target giống hệt bản gốc (đổi tên ngược, giữ dữ liệu) | đạt |
| Đồng bộ dữ liệu bằng SqlBulkCopy + set-based: dữ liệu giống hệt, FK / CHECK vẫn trusted | đạt |
| Chạy script rollback dữ liệu: count + checksum các bảng trở về đúng trạng thái trước | đạt |
| Thư mục script / snapshot round-trip có UDT, extended property | đạt |
| Hồi quy toàn bộ: kịch bản A / B / C (27/27 mỗi kịch bản), bộ test cũ, UI Playwright | đạt |

**Hiệu năng** – đồng bộ dữ liệu ERP (~61.000 thay đổi, bảng có indexed view):

| Cách áp dụng | Trước tối ưu | Sau tối ưu |
|---|---|---|
| Script từng câu lệnh | ~214 giây | **~14 giây** (tham số hóa `sp_executesql`) |
| SqlBulkCopy + set-based | – | **~12 giây** (kể cả sinh script rollback) |

Nguyên nhân chậm ban đầu: mỗi câu UPDATE literal phải compile riêng, và mỗi lần compile phải tính cả việc bảo trì indexed view.

**Lỗi phát hiện & đã sửa trong v4:**
- `sp_rename` cột bị chặn bởi CHECK constraint.
- DROP alias type bị chặn khi cột dùng type đó chưa được drop.
- Cập nhật thừa khi chạy chế độ bulk.
