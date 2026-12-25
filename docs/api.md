# API

Giao diện web dùng chính các endpoint này, nên có thể gọi chúng từ script hoặc CI. Mặc định API ở `http://localhost:5080`.

Tác vụ dài trả về `{ "jobId": "…" }`. Gọi `GET /api/jobs/{id}` cho đến khi `status` khác `running`, kết quả nằm trong `result`.

> [!IMPORTANT]
> API không có xác thực và chỉ dành cho máy local. Xem [SECURITY.md](../SECURITY.md).

Khi `status` là `error`, `errorCode` cho biết thao tác ghi bị dừng vì lý do an toàn. Chưa có gì được ghi vào Target.

| `errorCode` | Nguyên nhân | Chạy tiếp |
|---|---|---|
| `drift` | Target hoặc dữ liệu đã thay đổi sau lần so sánh; `errorData` liệt kê chi tiết | So sánh lại, hoặc gửi `"force": true` |
| `confirm` | Môi trường được bảo vệ | Gửi `"ack": "<tên môi trường>"` |
| `readonly` | Môi trường chỉ xem | Không thể |

## Endpoint

| Method | Endpoint | Mô tả |
|---|---|---|
| POST | `/api/conn/test` | Kiểm tra kết nối |
| POST | `/api/conn/databases` | Danh sách database |
| POST | `/api/tables` | Danh sách bảng ở hai bên, kèm số dòng |
| GET | `/api/jobs/{id}` | Tiến độ, log, kết quả |
| POST | `/api/jobs/{id}/cancel` | Hủy job |
| POST | `/api/schema/compare` | So sánh cấu trúc (job) |
| POST | `/api/schema/script` | Sinh script cấu trúc |
| POST | `/api/schema/review` | Đối tượng phụ thuộc và cảnh báo (job) |
| POST | `/api/schema/deploy` | Triển khai vào Target (job) |
| GET | `/api/schema/report/{compareId}?format=html\|xlsx` | Báo cáo cấu trúc |
| POST | `/api/data/compare` | So sánh dữ liệu (job) |
| POST | `/api/data/recompare` | So sánh lại một bảng với khóa hoặc điều kiện lọc mới (job) |
| POST | `/api/data/rows` | Xem dòng khác nhau, có phân trang và tìm kiếm |
| POST | `/api/data/script` | Sinh script dữ liệu (job) |
| POST | `/api/data/apply` | Đồng bộ dữ liệu vào Target (job) |
| GET | `/api/data/report/{compareId}?format=html\|xlsx` | Báo cáo dữ liệu |
| POST | `/api/execute` | Chạy file script đã sinh trên Target (job) |
| POST | `/api/snapshot` | Lưu snapshot (job) |
| GET | `/api/snapshots`, `/api/snapshots/download?path=` | Liệt kê, tải snapshot |
| POST | `/api/scripts/export` | Xuất ra thư mục script (job) |
| GET, POST | `/api/projects` | Liệt kê, lưu project |
| GET, DELETE | `/api/projects/{name}` | Mở, xóa project |
| GET | `/api/files/{name}` | Tải script đã sinh |
| GET | `/api/history` | Các lần đã ghi vào Target |
| POST | `/api/history/{id}/rollback` | Hoàn tác một lần đồng bộ (job) |
| GET, PUT | `/api/environments` | Đọc, lưu môi trường được bảo vệ |
| GET | `/api/session/schema/{compareId}`, `/api/session/data/{compareId}` | Lấy lại kết quả so sánh còn trong bộ nhớ |

Thêm `&lang=en` vào URL báo cáo để có bản tiếng Anh.

## Ví dụ: kiểm tra lệch cấu trúc

Trong CI, dùng [dòng lệnh](cli.md) sẽ gọn hơn. Gọi API phù hợp khi bạn cần xử lý kết quả chi tiết.

Script dưới đây trả exit code 1 nếu hai database khác nhau. Nó chỉ đọc, không ghi gì vào Target.

```python
import json, os, sys, time, urllib.request

BASE = "http://localhost:5080"

def call(path, body=None):
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(BASE + path, data, {"Content-Type": "application/json"})
    return json.load(urllib.request.urlopen(req))

def db(prefix):
    return {"kind": "db", "conn": {"connectionString": os.environ[prefix + "_CONNECTION"]}}

job = call("/api/schema/compare", {"source": db("SOURCE"), "target": db("TARGET"), "options": {}})
while (state := call(f"/api/jobs/{job['jobId']}"))["status"] == "running":
    time.sleep(0.5)
if state["status"] != "done":
    sys.exit(state["error"])

diffs = [i for i in state["result"]["items"] if i["status"] != "Identical"]
for i in diffs:
    print(f"{i['status']:14} {i['type']:10} {i['schema']}.{i['name']}")
sys.exit(1 if diffs else 0)
```
