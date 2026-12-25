# Hướng dẫn sử dụng

- [1. Chọn Source và Target](#1-chọn-source-và-target)
- [2. So sánh và triển khai cấu trúc](#2-so-sánh-và-triển-khai-cấu-trúc)
- [3. So sánh và đồng bộ dữ liệu](#3-so-sánh-và-đồng-bộ-dữ-liệu)
- [4. Chọn bảng](#4-chọn-bảng)
- [5. Chọn dòng](#5-chọn-dòng)
- [6. Snapshot và thư mục script](#6-snapshot-và-thư-mục-script)
- [7. Project](#7-project)
- [8. Quy tắc cột](#8-quy-tắc-cột)
- [9. Môi trường được bảo vệ](#9-môi-trường-được-bảo-vệ)
- [10. Lịch sử và hoàn tác](#10-lịch-sử-và-hoàn-tác)

## 1. Chọn Source và Target

**Source** là database chuẩn, **Target** là database sẽ được cập nhật. SqlSync chỉ ghi vào Target. Nút ⇄ ở giữa dùng để đảo chiều.

Mỗi bên có thể là một trong ba loại:

| Loại | Dùng khi | So sánh cấu trúc | So sánh dữ liệu |
|---|---|:---:|:---:|
| **Database** | Database đang chạy | Có | Có |
| **Snapshot** (`.snp.json`) | So với trạng thái đã lưu trước đó | Có | Không |
| **Thư mục script** | Cấu trúc được quản lý bằng Git | Có | Không |

Kết nối hỗ trợ SQL Server Authentication, Windows Authentication, Microsoft Entra, hoặc dán thẳng connection string.

## 2. So sánh và triển khai cấu trúc

![Kết quả so sánh cấu trúc](images/overview-light.png)

1. Ở tab **1. Cấu trúc**, bấm **So sánh cấu trúc**.
2. Bấm vào từng đối tượng để xem diff DDL. **Summary view** liệt kê các thay đổi thành từng ý.
3. Bỏ tick những đối tượng không muốn triển khai.
4. Bấm **Xem lại & triển khai** để mở wizard 3 bước: đối tượng, cảnh báo, script.
5. Gõ lại tên database Target để xác nhận.

![Cảnh báo mất dữ liệu](images/review-light.png)

Cảnh báo được kiểm tra trực tiếp trên dữ liệu của Target: số dòng bị cắt khi thu hẹp kiểu, NULL khi chuyển sang NOT NULL, giá trị trùng khi tạo PK/UNIQUE, dòng vi phạm CHECK, FK mồ côi, cột hoặc bảng có dữ liệu sắp bị xóa.

Ngay trước khi ghi, SqlSync kiểm tra lại Target. Nếu Target đã thay đổi sau lần so sánh, nó dừng lại và hỏi bạn muốn so sánh lại hay vẫn chạy.

Triển khai xong, SqlSync tự so sánh lại để xác nhận kết quả.

## 3. So sánh và đồng bộ dữ liệu

![Kết quả so sánh dữ liệu](images/data-light.png)

Nên đồng bộ cấu trúc trước. Sau đó, ở tab **2. Dữ liệu**, bấm **So sánh dữ liệu**. Mỗi bảng hiện số dòng giống, khác, chỉ có ở Source và chỉ có ở Target.

**Khóa so sánh** được chọn theo thứ tự Primary Key, Unique index, rồi đến cột tự chọn trên giao diện. Bảng không có khóa được so sánh toàn dòng và đồng bộ bằng cách xóa rồi chèn lại.

Cột computed, `rowversion`/`timestamp` và cột period của temporal table được bỏ qua vì SQL Server tự sinh giá trị. Với temporal table, chỉ dữ liệu hiện tại được đồng bộ; lịch sử của Source không được chép.

## 4. Chọn bảng

![Chọn bảng](images/tables-light.png)

Nút **▦ Bảng** có ở cả hai tab. Có thể tìm theo tên hoặc wildcard (`*order*`), lọc theo schema, theo nơi có bảng, hoặc chỉ lấy bảng có dữ liệu.

Không chọn bảng nào nghĩa là so sánh tất cả.

## 5. Chọn dòng

![Chọn từng dòng](images/rows-light.png)

Bấm vào một bảng trong kết quả so sánh dữ liệu để mở panel chi tiết. Có hai cách giới hạn dòng.

**Lọc bằng điều kiện WHERE.** Nhập điều kiện SQL, ví dụ `OrderDate >= '2024-01-01' AND Status <> 4`, rồi bấm **Áp dụng & so sánh lại**. Điều kiện áp dụng cho cả Source và Target, và được lưu cùng project.

**Tick từng dòng.** Chuyển giữa UPDATE, INSERT, DELETE rồi tick dòng cần đồng bộ. Cách này chỉ dùng được với bảng có khóa.

> [!WARNING]
> Đồng bộ một phần dòng có thể vi phạm khóa ngoại, ví dụ xóa một khách hàng trong khi đơn hàng của khách đó nằm ngoài vùng lọc. Khi chạy trong transaction (mặc định), SqlSync rollback toàn bộ và gợi ý chọn thêm dòng ở bảng cha hoặc bảng con.

## 6. Snapshot và thư mục script

- **Lưu snapshot** ghi lại cấu trúc hiện tại thành một file `.snp.json`, dùng để audit hoặc so sánh về sau.
- **Xuất ra thư mục script** ghi mỗi đối tượng thành một file `.sql`, chia theo `Tables/`, `Views/`, `Stored Procedures/`… để đưa vào Git.

Khi thư mục script là Source hoặc Target, SqlSync dựng một *shadow database* tạm trên SQL Server để đọc cấu trúc, xong thì tự xóa. Tài khoản kết nối vì vậy cần quyền `CREATE DATABASE`.

Khi Target là thư mục script, triển khai nghĩa là cập nhật hoặc xóa đúng các file tương ứng.

## 7. Project

Project lưu kết nối, tùy chọn, bộ lọc, danh sách bảng và điều kiện lọc dòng. Mật khẩu chỉ được lưu khi tick **Ghi nhớ mật khẩu**, và được mã hóa bằng ASP.NET Data Protection. Trên Windows, khóa mã hóa được bảo vệ thêm bằng DPAPI theo user.

## 8. Quy tắc cột

![Quy tắc cột](images/rules-light.png)

Ở tab **2. Dữ liệu**, bấm **▤ Quy tắc cột** và nhập mỗi dòng một quy tắc dạng `cột = hành động`:

```text
*.UpdatedAt = ignore
dbo.Customers.Email = email
Customers.Phone = phone
*.NationalId = null
dbo.Employees.Salary = fixed:1000
```

| Hành động | Tác dụng |
|---|---|
| `ignore` | Không so sánh và không UPDATE cột này. Dòng mới vẫn lấy giá trị của Source |
| `email`, `phone`, `hash` | Thay bằng giá trị giả trước khi so sánh và ghi. Cùng giá trị thật luôn ra cùng giá trị giả |
| `null` | Xóa giá trị |
| `fixed:…` | Thay bằng một giá trị cố định. Ô đang NULL vẫn là NULL |

Quy tắc khớp đầu tiên được áp dụng. Nếu một quy tắc không dùng được cho cột, ví dụ cột quá ngắn, bảng đó báo lỗi và **không được đồng bộ**, để dữ liệu chưa che không bị chép sang.

> [!NOTE]
> Quy tắc chỉ che những cột bạn khai báo. Dữ liệu nhạy cảm cũng có thể nằm trong cột ghi chú, JSON hoặc XML, nên hãy rà lại trước khi chép dữ liệu production ra ngoài.

## 9. Môi trường được bảo vệ

![Môi trường được bảo vệ](images/environments-light.png)

Bấm **🛡 Môi trường** để đánh dấu server và database theo wildcard:

- **Phải gõ tên để xác nhận:** trước khi ghi phải gõ đúng tên môi trường, ví dụ `PRODUCTION`.
- **Chặn (chỉ xem):** không thao tác nào ghi được vào đây.

SqlSync so khớp cả địa chỉ bạn nhập và tên thật của server, nên đổi cách gõ địa chỉ không vượt qua được. Cấu hình nằm trong `output/environments.json`; đây là lớp chống nhầm lẫn, không thay cho phân quyền trên SQL Server.

## 10. Lịch sử và hoàn tác

![Lịch sử](images/history-light.png)

Tab **Lịch sử** ghi lại mọi lần ghi vào Target: ai chạy, lúc nào, thay đổi gì, kèm file script. Bấm **↶ Hoàn tác** để chạy script rollback của lần đó. Target đang kết nối phải đúng là database đã đồng bộ.

Nên hoàn tác từ lần mới nhất trở về trước. Hoàn tác dữ liệu đưa các dòng về giá trị cũ, kể cả khi chúng đã được sửa sau đó.

File rollback nằm trong thư mục `output/`:

| File | Tác dụng |
|---|---|
| `rollback_schema_*.sql` | Đưa cấu trúc Target về trước khi triển khai |
| `rollback_data_*.sql` | Đảo ngược INSERT/DELETE, đưa UPDATE về giá trị cũ |
| `snapshots/*_before_deploy_*.snp.json` | Cấu trúc Target trước khi triển khai |

> [!CAUTION]
> Script rollback cấu trúc không khôi phục được dữ liệu của cột hoặc bảng đã bị DROP. Với môi trường thật, hãy chọn **BACKUP DATABASE đầy đủ** hoặc tự backup trước.
