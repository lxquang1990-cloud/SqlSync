# Dòng lệnh

File chạy của SqlSync cũng là công cụ dòng lệnh. Có lệnh đi kèm thì nó chạy rồi thoát; không có lệnh thì nó mở giao diện web.

```bash
SqlSync compare --source env:PROD_DB --target env:TEST_DB
```

| Lệnh | Việc |
|---|---|
| `compare` | So sánh, không ghi gì |
| `sync` | So sánh rồi đồng bộ Target theo Source. Chỉ ghi khi có `--yes` |
| `snapshot` | Lưu cấu trúc của `--source` vào file `--out` |
| `export` | Xuất `--source` ra thư mục script `--out` |
| `history` | Xem các lần đã đồng bộ |
| `rollback` | Hoàn tác một lần đồng bộ |

`SqlSync help` in đầy đủ tùy chọn. Thêm `--lang en` để dùng tiếng Anh.

## Kết nối

`--source` và `--target` nhận connection string, file `.snp.json`, hoặc thư mục script.

Nên viết `env:TEN_BIEN` để đọc connection string từ biến môi trường. Mật khẩu gõ thẳng trên dòng lệnh sẽ nằm lại trong lịch sử shell và danh sách tiến trình.

`--project <tên>` dùng lại kết nối và tùy chọn đã lưu trên giao diện. Mật khẩu trong project chỉ giải mã được bởi đúng user trên đúng máy đã lưu.

## Mã thoát

| Mã | Ý nghĩa |
|:---:|---|
| 0 | Giống nhau, hoặc đồng bộ thành công |
| 1 | Có khác biệt |
| 2 | Lỗi: sai tham số, không kết nối được, có bảng không so sánh được… |
| 3 | Bị chặn vì lý do an toàn: cảnh báo mất dữ liệu, Target vừa thay đổi, môi trường được bảo vệ |

## Các lớp an toàn khi `sync`

- Không có `--yes`: chỉ in ra những gì sẽ làm.
- Có cảnh báo nghiêm trọng (ví dụ DROP bảng đang có dữ liệu): dừng, trừ khi thêm `--allow-data-loss`.
- Môi trường được bảo vệ: cần `--ack <tên>`. Môi trường chỉ xem thì không có cách vượt qua từ dòng lệnh.
- Target thay đổi giữa lúc so sánh và lúc ghi: dừng, trừ khi thêm `--force`.
- Gõ sai tên tùy chọn: báo lỗi và không chạy.

## Ví dụ

**Làm mới database test mỗi đêm, che dữ liệu khách hàng:**

```bash
SqlSync sync --source env:PROD_DB --target env:TEST_DB --yes --allow-data-loss \
  --rule "dbo.Customers.Email = email" \
  --rule "dbo.Customers.Phone = phone" \
  --report /var/log/sqlsync/nightly.html
```

Trên Windows, tạo tác vụ trong Task Scheduler với chương trình `SqlSync.exe` và phần tham số tương tự.

**Báo lỗi CI khi cấu trúc lệch với thư mục script trong Git:**

```yaml
- run: ./SqlSync compare --schema --source ./database --target env:STAGING_DB --shadow env:CI_SQL --report drift.html
  env:
    STAGING_DB: ${{ secrets.STAGING_DB }}
    CI_SQL: ${{ secrets.CI_SQL }}
```

**Hoàn tác lần đồng bộ gần nhất:**

```bash
SqlSync history --limit 5
SqlSync rollback --id 3f2a9c81d04e --target env:TEST_DB --yes
```

## Khóa che dữ liệu

Giá trị che được tính bằng khóa riêng của từng máy. Nếu nhiều máy hoặc CI cùng đồng bộ vào một Target, hãy đặt cùng một `SQLSYNC_MASK_KEY` cho tất cả, nếu không mỗi máy sẽ ra một giá trị khác nhau.
