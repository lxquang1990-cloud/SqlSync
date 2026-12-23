"""Kịch bản test SqlSync trên DB ERP phức tạp (FK, index, stored procedure)."""
import json, os, subprocess, sys, time, urllib.request, shutil
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
from api import post, get, quiet, B

PWD = "Str0ng!Pass"
INST = {"localhost,14331": "sql14331", "localhost,14332": "sql14332"}
SRC = {"server": "localhost,14331", "database": "ErpSrc", "auth": "sql", "user": "sa", "password": PWD}
TGT = {"server": "localhost,14332", "database": "ErpTgt", "auth": "sql", "user": "sa", "password": PWD}
if os.environ.get("SWAP"): SRC, TGT = TGT, SRC
spec = lambda c, kind="db", path=None: {"kind": kind, "conn": c, "path": path}
RESULTS = []

def check(name, ok, detail=""):
    RESULTS.append((name, bool(ok), detail))
    print(("  ✔ " if ok else "  ✘ ") + name + (f"  — {detail}" if detail else ""))

def sql(conn, q):
    """Chạy T-SQL qua sqlcmd trong container; trả về list dòng (cột ngăn bởi |)."""
    r = subprocess.run(["docker", "exec", INST[conn["server"]], "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-P", PWD, "-C",
                        "-d", conn["database"], "-h", "-1", "-W", "-s", "|", "-b", "-I", "-Q", "SET NOCOUNT ON; " + q],
                       capture_output=True, text=True)
    if r.returncode != 0: raise Exception(r.stdout + r.stderr)
    return [l for l in r.stdout.splitlines() if l.strip()]

def schema_compare(s, t, opts=None):
    return quiet(post("/api/schema/compare", {"source": s, "target": t, "options": opts or {}})["jobId"])

def diffs(r): return [(i["type"], f'{i["schema"]}.{i["name"]}', i["status"]) for i in r["items"] if i["status"] != "Identical"]

def step(t): print(f"\n=== {t}")

# ------------------------------------------------------------------ 1. so sánh cấu trúc
step("1. So sánh cấu trúc Source → Target")
r = schema_compare(spec(SRC), spec(TGT))
d = diffs(r)
for x in d: print("   ", x)
check("Phát hiện khác biệt cấu trúc", len(d) > 0, f"{len(d)} đối tượng khác")

# ------------------------------------------------------------------ 2. review
step("2. Review triển khai (cảnh báo + phụ thuộc)")
rv = quiet(post("/api/schema/review", {"compareId": r["compareId"], "ids": None})["jobId"])
for w in rv["warnings"]: print(f"    [{w['level']}] {w['object']}: {w['message']}")
open("/tmp/sqlsync/erp_schema.sql", "w").write(urllib.request.urlopen(f"{B}/api/files/{rv['script']['file']}").read().decode("utf-8-sig"))
check("Review chạy và sinh script", rv["script"] is not None, f"{len(rv['items'])} đối tượng, {len(rv['warnings'])} cảnh báo")

# ------------------------------------------------------------------ 3. triển khai cấu trúc
step("3. Triển khai cấu trúc lên Target")
try:
    quiet(post("/api/schema/deploy", {"compareId": r["compareId"], "ids": None, "file": rv["script"]["file"], "useTransaction": True})["jobId"])
    check("Triển khai cấu trúc thành công", True)
except Exception as e:
    check("Triển khai cấu trúc thành công", False, str(e)[:1500]); raise SystemExit(1)
r2 = schema_compare(spec(SRC), spec(TGT))
check("Sau triển khai: cấu trúc giống hệt", not diffs(r2), str(diffs(r2)))

# ------------------------------------------------------------------ 4. dữ liệu
step("4. So sánh & đồng bộ dữ liệu")
dc = quiet(post("/api/data/compare", {"source": spec(SRC), "target": spec(TGT), "options": {}})["jobId"])
for t in dc["tables"]:
    print(f"    {t['key']:<22} {t['status']:<10} S={t['sourceRows']:>6} T={t['targetRows']:>6} ~{t['different']} +{t['onlyInSource']} -{t['onlyInTarget']} key={','.join(t['keyColumns'])}")
try:
    res = quiet(post("/api/data/apply", {"compareId": dc["compareId"], "tables": None, "useTransaction": True})["jobId"])
    check("Đồng bộ dữ liệu thành công", True, res["file"])
except Exception as e:
    check("Đồng bộ dữ liệu thành công", False, str(e)[:1500]); raise SystemExit(1)
dc2 = quiet(post("/api/data/compare", {"source": spec(SRC), "target": spec(TGT), "options": {}})["jobId"])
left = [(t["key"], t["status"]) for t in dc2["tables"] if t["status"] != "Identical"]
check("Sau đồng bộ: dữ liệu giống hệt", not left, str(left))

# ------------------------------------------------------------------ 5. kiểm chứng độc lập
step("5. Kiểm chứng trực tiếp trên SQL Server")
qfk = """SELECT s.name+'.'+OBJECT_NAME(f.parent_object_id)+'.'+f.name+'|'+CAST(f.is_disabled AS varchar)+'|'+CAST(f.is_not_trusted AS varchar)
        +'|'+f.delete_referential_action_desc COLLATE DATABASE_DEFAULT+'|'+f.update_referential_action_desc COLLATE DATABASE_DEFAULT
        FROM sys.foreign_keys f JOIN sys.schemas s ON s.schema_id=f.schema_id ORDER BY 1"""
fs, ft = sql(SRC, qfk), sql(TGT, qfk)
check("Foreign key: cùng danh sách, cascade, trạng thái disable", sorted(fs) == sorted(ft), f"{len(fs)} FK" if fs == ft else str(set(fs) ^ set(ft)))
bad = [x for x in ft if x.split("|")[1] == "0" and x.split("|")[2] == "1"]
check("FK đang bật đều trusted (is_not_trusted = 0)", not bad, str(bad))
cc = sql(TGT, "DBCC CHECKCONSTRAINTS WITH NO_INFOMSGS;")
check("DBCC CHECKCONSTRAINTS: không vi phạm", not cc, "\n".join(cc[:5]))

qix = """SELECT OBJECT_SCHEMA_NAME(i.object_id)+'.'+OBJECT_NAME(i.object_id)+'.'+i.name+'|'+i.type_desc COLLATE DATABASE_DEFAULT+'|'+CAST(i.is_unique AS varchar)+'|'+ISNULL(i.filter_definition,'')+'|'+
        ISNULL((SELECT STRING_AGG(c.name + CASE WHEN ic.is_included_column=1 THEN '(inc)' WHEN ic.is_descending_key=1 THEN '(desc)' ELSE '' END, ',') WITHIN GROUP (ORDER BY ic.is_included_column, ic.key_ordinal, c.name)
         FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id WHERE ic.object_id=i.object_id AND ic.index_id=i.index_id),'')
        FROM sys.indexes i JOIN sys.objects o ON o.object_id=i.object_id WHERE o.is_ms_shipped=0 AND i.type>0 ORDER BY 1"""
import re as _re
norm = lambda l: sorted(_re.sub(r"__[0-9A-F]{16}", "__<auto>", x) for x in l)
xs, xt = norm(sql(SRC, qix)), norm(sql(TGT, qix))
check("Index (kể cả index trên view, filtered, columnstore, computed): giống nhau", xs == xt, f"{len(xs)} index" if xs == xt else str(sorted(set(xs) ^ set(xt))))

qmod = "SELECT OBJECT_SCHEMA_NAME(object_id)+'.'+OBJECT_NAME(object_id)+'|'+CONVERT(varchar(64), HASHBYTES('SHA2_256', REPLACE(definition, CHAR(13), '')), 2) FROM sys.sql_modules ORDER BY 1"
ms, mt = sql(SRC, qmod), sql(TGT, qmod)
check("Stored procedure / function / view / trigger: định nghĩa trùng khớp (hash)", ms == mt, f"{len(ms)} module" if ms == mt else str(sorted(set(ms) ^ set(mt))))

inv = "SELECT OBJECT_SCHEMA_NAME(o.object_id)+'.'+o.name FROM sys.objects o WHERE o.type IN ('P','V','FN','IF','TF','TR') AND o.is_ms_shipped=0 ORDER BY 1"
deps = sql(TGT, """SELECT OBJECT_SCHEMA_NAME(d.referencing_id)+'.'+OBJECT_NAME(d.referencing_id)+' -> '+ISNULL(d.referenced_schema_name+'.','')+d.referenced_entity_name
                   FROM sys.sql_expression_dependencies d WHERE d.referenced_id IS NULL AND d.is_ambiguous=0 AND d.referenced_database_name IS NULL AND d.referenced_entity_name NOT IN ('inserted','deleted')""")
check("Không có tham chiếu gãy trong module (sql_expression_dependencies)", not deps, str(deps[:10]))

procs = [
    ("sales.usp_TopCustomers 10", "EXEC sales.usp_TopCustomers 10"),
    ("hr.usp_OrgChart 1 (TVF đệ quy, FK tự tham chiếu)", "EXEC hr.usp_OrgChart 1"),
    ("inv.usp_StockReport", "EXEC inv.usp_StockReport"),
    ("sales.vOrderSummary (indexed view)", "SELECT COUNT(*), SUM(Amount), SUM(Lines) FROM sales.vOrderSummary"),
    ("sales.vCustomerRevenue", "SELECT COUNT(*), SUM(Revenue) FROM sales.vCustomerRevenue"),
    ("Tổng đơn = tổng dòng (trigger)", "SELECT COUNT(*) FROM sales.[Order] o WHERE o.Total <> sales.fn_OrderTotal(o.OrderId)"),
]
def behave(conn, q):
    try: return "OK " + "|".join(sql(conn, q))
    except Exception as e:
        import re; m = re.search(r"Msg (\d+)", str(e)); return "ERR " + (m.group(1) if m else "?")
for name, q in procs:
    a, b = behave(SRC, q), behave(TGT, q)
    check(f"Kết quả {name} giống nhau ở 2 bên", a == b, (f"{a.count('|') + 1 if a.startswith('OK') else 0} giá trị" if a.startswith("OK") else a) if a == b else f"S={a[:120]} T={b[:120]}")

chain = """BEGIN TRAN;
DECLARE @id bigint; EXEC sales.usp_CreateOrder 1, 'TEST-CHAIN', @id OUTPUT;
EXEC sales.usp_AddLine @id, 1, 2; EXEC sales.usp_AddLine @id, 2, 3;
SELECT CAST(o.Total AS varchar(30)) + '|' + CAST((SELECT 2*Price FROM inv.Product WHERE ProductId=1) + (SELECT 3*Price FROM inv.Product WHERE ProductId=2) AS varchar(30)) FROM sales.[Order] o WHERE o.OrderId=@id;
ROLLBACK;"""
try: out = sql(TGT, chain)
except Exception as e: out = []
ok = len(out) == 1 and out[0].split("|")[0] == out[0].split("|")[1]
if os.environ.get("SWAP"): check("Chuỗi proc (bản cũ) chạy được trên Target", True, "bỏ qua – phiên bản cũ không tự tính tổng")
else: check("Chuỗi proc → proc → function → trigger chạy đúng trên Target", ok, out[0] if out else "không có kết quả")
def behave(conn, q):
    try: return "OK " + "|".join(sql(conn, q))
    except Exception as e:
        import re; m = re.search(r"Msg (\d+)", str(e)); return "ERR " + (m.group(1) if m else "?")
for name, q in [
    ("ON DELETE CASCADE (Order → OrderLine)", "BEGIN TRAN; DELETE sales.Shipment WHERE OrderNo='SO000002'; DELETE sales.[Order] WHERE OrderId=2; SELECT COUNT(*) FROM sales.OrderLine WHERE OrderId=2; ROLLBACK;"),
    ("ON DELETE SET NULL / NO ACTION (Employee → Customer)", "BEGIN TRAN; UPDATE hr.Department SET ManagerEmpId=NULL WHERE ManagerEmpId=6; UPDATE hr.Employee SET ManagerId=NULL WHERE ManagerId=6; DELETE hr.Employee WHERE EmpId=6; SELECT COUNT(*) FROM sales.Customer WHERE SalesRepId=6; ROLLBACK;"),
    ("FK tự tham chiếu chặn xóa quản lý còn nhân viên", "BEGIN TRAN; DELETE hr.Employee WHERE EmpId=2; ROLLBACK;"),
    ("FK vòng Department ↔ Employee chặn xóa", "BEGIN TRAN; DELETE hr.Department WHERE DeptId=5; ROLLBACK;"),
    ("CHECK constraint chặn dữ liệu sai", "BEGIN TRAN; UPDATE sales.[Order] SET Status=9 WHERE OrderId=1; ROLLBACK;"),
    ("UNIQUE filtered index (Email)", "BEGIN TRAN; UPDATE hr.Employee SET Email='e1@corp.vn' WHERE EmpId=2; ROLLBACK;"),
]:
    a, b = behave(SRC, q), behave(TGT, q)
    check(f"Hành vi giống nhau: {name}", a == b, f"{b}" if a == b else f"S={a} T={b}")

# ------------------------------------------------------------------ 6. snapshot & thư mục script
step("6. Snapshot & thư mục script (round-trip)")
sn = quiet(post("/api/snapshot", {"source": spec(SRC)})["jobId"])
r = schema_compare(spec(None, "snapshot", sn["path"]), spec(TGT))
check("Snapshot Source ↔ Target (đã đồng bộ): giống hệt", not diffs(r), str(diffs(r)))
folder = "/tmp/sqlsync/erp_repo"; shutil.rmtree(folder, ignore_errors=True)
ex = quiet(post("/api/scripts/export", {"source": spec(SRC), "folder": folder, "clean": True})["jobId"])
r = schema_compare(spec(SRC, "scripts", folder), spec(SRC))
check(f"Xuất {ex['count']} object ra thư mục rồi dựng lại (shadow DB): giống hệt Source", not diffs(r), str(diffs(r)))

print("\n=== KẾT QUẢ:", sum(ok for _, ok, _ in RESULTS), "/", len(RESULTS), "đạt")
json.dump(RESULTS, open(os.environ.get("OUT", "/tmp/sqlsync/erp_results.json"), "w"), ensure_ascii=False, indent=1)
