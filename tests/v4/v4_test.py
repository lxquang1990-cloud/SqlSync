"""Test tính năng v4: đổi tên, UDT/table type, extended property, quyền/user/role, giữ quyền khi rebuild,
backup/snapshot + rollback cấu trúc & dữ liệu, SqlBulkCopy."""
import json, os, re, subprocess, sys, time, urllib.request
sys.path.insert(0, os.path.join(os.path.dirname(__file__), ".."))
from api import post, get, quiet, B

PWD = "Str0ng!Pass"
INST = {"localhost,14331": "sql14331", "localhost,14332": "sql14332"}
SRC = {"server": "localhost,14331", "database": "RenSrc", "auth": "sql", "user": "sa", "password": PWD}
TGT = {"server": "localhost,14332", "database": "RenTgt", "auth": "sql", "user": "sa", "password": PWD}
REF = dict(TGT, database="RenTgtRef")
spec = lambda c, kind="db", path=None: {"kind": kind, "conn": c, "path": path}
OUT = os.path.join(os.path.dirname(__file__), "..", "..", "src", "SqlSync.Web", "output")
RESULTS = []

def check(name, ok, detail=""):
    RESULTS.append((name, bool(ok), str(detail)[:300]))
    print(("  ✔ " if ok else "  ✘ ") + name + (f"  — {str(detail)[:300]}" if detail else ""))

def sql(conn, q):
    r = subprocess.run(["docker", "exec", INST[conn["server"]], "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-P", PWD, "-C",
                        "-d", conn["database"], "-h", "-1", "-W", "-s", "|", "-b", "-I", "-Q", "SET NOCOUNT ON; " + q], capture_output=True, text=True)
    if r.returncode != 0: raise Exception(r.stdout + r.stderr)
    return [l for l in r.stdout.splitlines() if l.strip()]

def run_file(conn, path):
    r = subprocess.run(["docker", "exec", "-i", INST[conn["server"]], "/opt/mssql-tools18/bin/sqlcmd", "-S", "localhost", "-U", "sa", "-P", PWD, "-C", "-b", "-I"],
                       input=open(path, encoding="utf-8-sig").read(), capture_output=True, text=True)
    if r.returncode != 0: raise Exception("\n".join(l for l in r.stdout.splitlines() if l.startswith("Msg") or "Level" in l or "rror" in l)[-3000:] + r.stderr)

def cmp(s, t, opts):
    return quiet(post("/api/schema/compare", {"source": s, "target": t, "options": opts})["jobId"])
def diffs(r): return [(i["type"], f'{i["schema"]}.{i["name"]}', i["status"]) for i in r["items"] if i["status"] != "Identical"]
def step(t): print(f"\n=== {t}")

OPTS = {"comparePermissions": True, "compareUsersRoles": True}

PERM_Q = """SELECT pr.name + '|' + p.state_desc COLLATE DATABASE_DEFAULT + '|' + p.permission_name COLLATE DATABASE_DEFAULT + '|' + ISNULL(OBJECT_SCHEMA_NAME(p.major_id) + '.' + OBJECT_NAME(p.major_id), SCHEMA_NAME(p.major_id))
            FROM sys.database_permissions p JOIN sys.database_principals pr ON pr.principal_id = p.grantee_principal_id
            WHERE p.class IN (1,3) AND pr.name NOT IN ('public','dbo') ORDER BY 1"""
EXT_Q = """SELECT ISNULL(OBJECT_NAME(major_id),'') + '|' + ISNULL(COL_NAME(major_id, minor_id),'') + '|' + name + '|' + CAST(value AS nvarchar(400)) FROM sys.extended_properties WHERE class = 1 ORDER BY 1"""

# ---------------------------------------------------------------- 1. so sánh với các tùy chọn mặc định (+ quyền/user)
step("1. So sánh (mặc định + so sánh quyền, user/role)")
r = cmp(spec(SRC), spec(TGT), OPTS)
for i in r["items"]:
    if i["status"] != "Identical":
        print(f"    {i['type']:<10} {i['schema']+'.'+i['name'] if i['schema'] else i['name']:<55} {i['status']:<13} {('← ' + i['targetName']) if i.get('targetName') else ''}")
        for d in i["details"]: print("        ", d)
        for w in i["warnings"]: print("        ⚠", w)
tbl = {i["name"]: i for i in r["items"] if i["type"] == "Table"}
check("Tự phát hiện đổi tên bảng Client → Customer", tbl.get("Customer", {}).get("targetName") == "dbo.Client", tbl.get("Customer", {}).get("details"))
pd = " | ".join(tbl["Product"]["details"])
check("Tự phát hiện đổi tên cột ProdName → ProductName, Price → UnitPrice", "[ProdName] → [ProductName]" in pd and "[Price] → [UnitPrice]" in pd, pd)
check("Cột mơ hồ (Col1/Col2 ↔ ColA/ColB) chỉ gợi ý, không tự đổi tên", "[Col1] →" not in pd and any("Col" in w for w in tbl["Product"]["warnings"]), tbl["Product"]["warnings"])
types = {i["name"]: i["status"] for i in r["items"] if i["type"] == "UserType"}
check("User-defined type: Email mới, IdList (table type) thay đổi", types.get("Email") == "OnlyInSource" and types.get("IdList") == "Different", types)
kinds = {i["type"] for i in r["items"] if i["status"] != "Identical"}
check("So sánh user/role/quyền/extended property", {"Role", "User", "Permission"} <= kinds and any("Extended property" in d for i in r["items"] for d in i["details"]), kinds)

# ---------------------------------------------------------------- 2. review + triển khai
step("2. Review & triển khai (backup snapshot + rollback)")
rv = quiet(post("/api/schema/review", {"compareId": r["compareId"], "ids": None})["jobId"])
for w in rv["warnings"]: print(f"    [{w['level']}] {w['object']}: {w['message']}")
dep = quiet(post("/api/schema/deploy", {"compareId": r["compareId"], "ids": None, "file": rv["script"]["file"], "useTransaction": True})["jobId"])
check("Triển khai thành công, có snapshot backup + script rollback", dep.get("rollback") and dep.get("backup"), f"rollback={dep.get('rollback')} backup={os.path.basename(dep.get('backup') or '')}")
r2 = cmp(spec(SRC), spec(TGT), OPTS)
check("Sau triển khai: giống hệt (kể cả type, quyền, user/role, extended property)", not diffs(r2), diffs(r2))

# ---------------------------------------------------------------- 3. dữ liệu được giữ
step("3. Dữ liệu được giữ khi đổi tên")
check("Bảng Customer giữ 500 dòng của Client", sql(TGT, "SELECT COUNT(*) FROM dbo.Customer") == ["500"])
check("Cột ProductName/UnitPrice giữ dữ liệu cũ", sql(TGT, "SELECT COUNT(*) FROM dbo.Product WHERE ProductName LIKE N'Sản phẩm %' AND UnitPrice = 1000") == ["200"])
check("FK Order → Customer vẫn hợp lệ, 2000 đơn", sql(TGT, "SELECT COUNT(*) FROM dbo.[Order] o JOIN dbo.Customer c ON c.ClientId = o.ClientId") == ["2000"])
check("Bảng rebuild (thêm IDENTITY) giữ dữ liệu", sql(TGT, "SELECT COUNT(*) FROM dbo.AuditLog") == ["2"])
check("Quyền giống Source (kể cả quyền trên bảng bị rebuild)", sql(SRC, PERM_Q) == sql(TGT, PERM_Q), sql(TGT, PERM_Q))
check("Extended property giống Source", sql(SRC, EXT_Q) == sql(TGT, EXT_Q), sql(TGT, EXT_Q))
out = sql(TGT, "DECLARE @l dbo.IdList; INSERT @l VALUES (1, 1), (2, 2); EXEC dbo.usp_GetProducts @l;")
check("Proc dùng table type (đã đổi) chạy được", len(out) == 2, out)

# ---------------------------------------------------------------- 4. rollback cấu trúc
step("4. Chạy script rollback cấu trúc → so với bản gốc")
run_file(TGT, os.path.join(OUT, dep["rollback"]))
r3 = cmp(spec(REF), spec(TGT), dict(OPTS, detectRenames=False))
check("Sau rollback: cấu trúc giống bản gốc (đổi tên ngược, type, quyền, user/role)", not diffs(r3), diffs(r3))
check("Rollback đổi tên ngược giữ dữ liệu: Client 500 dòng, ProdName còn dữ liệu",
      sql(TGT, "SELECT COUNT(*) FROM dbo.Client") == ["500"] and sql(TGT, "SELECT COUNT(*) FROM dbo.Product WHERE ProdName IS NOT NULL") == ["200"])

# ---------------------------------------------------------------- 5. tùy chọn mặc định (không so sánh quyền) -> vẫn giữ quyền khi rebuild
step("5. Tùy chọn mặc định: không so sánh quyền nhưng giữ quyền khi rebuild")
subprocess.run(["bash", os.path.join(os.path.dirname(__file__), "reset_v4.sh")], capture_output=True)
r = cmp(spec(SRC), spec(TGT), {})
check("Mặc định không liệt kê quyền / user", not any(i["type"] in ("Permission", "User", "Role") for i in r["items"]))
dep = quiet(post("/api/schema/deploy", {"compareId": r["compareId"], "ids": None, "useTransaction": True})["jobId"])
perms = sql(TGT, PERM_Q)
check("Quyền của auditor trên AuditLog còn nguyên sau rebuild", perms == ["auditor|GRANT|INSERT|dbo.AuditLog", "auditor|GRANT|SELECT|dbo.AuditLog"], perms)
check("Extended property của bảng rebuild được giữ / cập nhật", "AuditLog||MS_Description|Nhật ký" in sql(TGT, EXT_Q))

# ---------------------------------------------------------------- 6. dữ liệu: bulk vs script + rollback dữ liệu
step("6. Đồng bộ dữ liệu: SqlBulkCopy + rollback dữ liệu")
ERS = {"server": "localhost,14331", "database": "ErpSrc", "auth": "sql", "user": "sa", "password": PWD}
ERT = {"server": "localhost,14332", "database": "ErpTgt", "auth": "sql", "user": "sa", "password": PWD}
subprocess.run(["bash", os.path.join(os.path.dirname(__file__), "..", "erp", "reset_erp.sh")], capture_output=True)
r = cmp(spec(ERS), spec(ERT), {"backupBeforeDeploy": "full"})
dep = quiet(post("/api/schema/deploy", {"compareId": r["compareId"], "ids": None, "useTransaction": True})["jobId"])
check("Backup đầy đủ (BACKUP DATABASE COPY_ONLY) trước khi triển khai", str(dep.get("backup", "")).endswith(".bak"), dep.get("backup"))
# chụp dữ liệu Target trước khi đồng bộ để so sau rollback
before = {t: sql(ERT, f"SELECT COUNT(*), CHECKSUM_AGG(BINARY_CHECKSUM(*)) FROM {t}") for t in ["hr.Employee", "inv.Stock", "sales.[Order]", "sales.OrderLine", "sales.Customer"]}
times = {}
for mode in ["bulk"]:
    dc = quiet(post("/api/data/compare", {"source": spec(ERS), "target": spec(ERT), "options": {}})["jobId"])
    t0 = time.time()
    res = quiet(post("/api/data/apply", {"compareId": dc["compareId"], "tables": None, "options": {"applyMode": mode, "generateRollback": True, "disableTriggers": True, "disableForeignKeys": True, "reseedIdentity": True, "syncInserts": True, "syncUpdates": True, "syncDeletes": True}, "useTransaction": True})["jobId"])
    times[mode] = round(time.time() - t0, 1)
dc2 = quiet(post("/api/data/compare", {"source": spec(ERS), "target": spec(ERT), "options": {}})["jobId"])
left = [t["key"] for t in dc2["tables"] if t["status"] != "Identical"]
check(f"Đồng bộ bằng SqlBulkCopy: dữ liệu giống hệt ({times['bulk']}s cho ~61.000 thay đổi)", not left, left)
fk_untrusted = sql(ERT, "SELECT name FROM sys.foreign_keys WHERE is_not_trusted = 1 AND is_disabled = 0 UNION ALL SELECT name FROM sys.check_constraints WHERE is_not_trusted = 1 AND is_disabled = 0")
check("Sau bulk insert: FK & CHECK vẫn trusted", not fk_untrusted, fk_untrusted)
run_file(ERT, os.path.join(OUT, res["rollback"]))
after = {t: sql(ERT, f"SELECT COUNT(*), CHECKSUM_AGG(BINARY_CHECKSUM(*)) FROM {t}") for t in before}
check("Chạy rollback dữ liệu: các bảng trở về đúng trạng thái trước đồng bộ (count + checksum)", before == after, {k: (before[k], after[k]) for k in before if before[k] != after[k]})

# script mode để so sánh thời gian
dc = quiet(post("/api/data/compare", {"source": spec(ERS), "target": spec(ERT), "options": {}})["jobId"])
t0 = time.time()
quiet(post("/api/data/apply", {"compareId": dc["compareId"], "tables": None, "options": {"applyMode": "script", "generateRollback": False, "disableTriggers": True, "disableForeignKeys": True, "reseedIdentity": True, "syncInserts": True, "syncUpdates": True, "syncDeletes": True}, "useTransaction": True})["jobId"])
times["script"] = round(time.time() - t0, 1)
dc2 = quiet(post("/api/data/compare", {"source": spec(ERS), "target": spec(ERT), "options": {}})["jobId"])
check(f"Chế độ script (để so sánh): dữ liệu giống hệt ({times['script']}s)", all(t["status"] == "Identical" for t in dc2["tables"]))

print("\n=== KẾT QUẢ:", sum(ok for _, ok, _ in RESULTS), "/", len(RESULTS), "đạt", times)
json.dump({"results": RESULTS, "times": times}, open("/tmp/sqlsync/v4_results.json", "w"), ensure_ascii=False, indent=1)
