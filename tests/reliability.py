"""Các tình huống từng làm hỏng dữ liệu hoặc báo sai kết quả. Mỗi mục dựng lại DB RelSrc / RelTgt từ đầu.
Dùng: python3 reliability.py [chuỗi lọc tên]"""
import sys, subprocess, re
from api import *
S = dict(SRC, database='RelSrc'); T = dict(TGT, database='RelTgt')
bad = []; ran = 0
def ok(name, cond, info=''):
    global ran; ran += 1
    print(('  ✔ ' if cond else '  ✘ ') + name + ('' if cond else f'  → {info}'))
    if not cond: bad.append(name)
def q(side, sql, db=True):
    c, d = ('sql14331', 'RelSrc') if side == 'S' else ('sql14332', 'RelTgt')
    r = subprocess.run(['docker', 'exec', '-i', c, '/opt/mssql-tools18/bin/sqlcmd', '-S', 'localhost', '-U', 'sa', '-P', 'Str0ng!Pass', '-C', '-b', '-I', '-W', '-h', '-1'] + (['-d', d] if db else []),
                       input='SET NOCOUNT ON;\n' + sql, capture_output=True, text=True)
    if r.returncode: raise Exception(f'SQL {side}: ' + (r.stdout + r.stderr).strip()[:400])
    return r.stdout.strip()
def tryq(side, sql):
    try: q(side, sql); return ''
    except Exception as e: return str(e)
def fresh(s='', t=''):
    for side, d, x in (('S', 'RelSrc', s), ('T', 'RelTgt', t)):
        q(side, f"IF DB_ID('{d}') IS NOT NULL BEGIN ALTER DATABASE {d} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {d}; END\nGO\nCREATE DATABASE {d}\nGO", False)
        if x: q(side, x)
def job(p, b):
    j = post(p, b)['jobId']
    while True:
        r = get(f'/api/jobs/{j}?log=99999')
        if r['status'] != 'running': return r
        time.sleep(0.1)
def schema(o={}):
    r = job('/api/schema/compare', {'source': spec(S), 'target': spec(T), 'options': o})
    assert r['status'] == 'done', r['error']
    return r['result']
def diffs(r): return [(i['type'], i['name'], i['status'], i['details'][:4]) for i in r['items'] if i['status'] != 'Identical']
def deploy(r, **k): return job('/api/schema/deploy', {'compareId': r['compareId'], 'ids': None, 'backup': 'none', 'rollback': True, **k})
def converge(name, o={}):
    r = schema(o); d0 = diffs(r); ok(name + ': phát hiện khác biệt', d0, 'không thấy gì')
    d = deploy(r); ok(name + ': triển khai', d['status'] == 'done', d['error'])
    left = diffs(schema(o)); ok(name + ': hai bên giống nhau sau triển khai', not left, left)
    return d, r
def data(o={}):
    r = job('/api/data/compare', {'source': spec(S), 'target': spec(T), 'options': o}); assert r['status'] == 'done', r['error']
    r = r['result']; r['by'] = {t['key']: t for t in r['tables']}; return r
def cnt(t): return (t['different'], t['onlyInSource'], t['onlyInTarget'])
def apply(r, o=None, **k): return job('/api/data/apply', {'compareId': r['compareId'], 'tables': None, 'options': o, **k})
tests = []
def test(f): tests.append(f); return f

@test
def identity_reseed():
    "IDENTITY sau khi đồng bộ một phần"
    b = "CREATE TABLE t(Id int IDENTITY PRIMARY KEY, v int);"
    for name, o in [('tắt DELETE', {'syncDeletes': False}), ('lọc WHERE', {'rowFilters': {'dbo.t': 'Id<=3'}}), ('chọn dòng', {'rowSelections': {'dbo.t': {'delete': {'base': False, 'except': []}}}})]:
        for mode in ('bulk', 'script'):
            fresh(b + "INSERT t(v) VALUES(1),(2),(3);", b + "INSERT t(v) VALUES(1),(2),(9),(4),(5),(6);")
            r = data(o); a = apply(r, dict(o, applyMode=mode)); e = tryq('T', 'INSERT t(v) VALUES(100)')
            ok(f'{name} / {mode}: INSERT tiếp theo không trùng khóa', a['status'] == 'done' and not e, a['error'] or e)
    fresh(b + "INSERT t(v) VALUES(1),(2),(3);", b + "INSERT t(v) VALUES(1),(2),(9),(4),(5),(6);")
    apply(data()); q('T', 'INSERT t(v) VALUES(100)'); ok('đồng bộ toàn bộ: IDENTITY theo Source', q('T', 'SELECT MAX(Id) FROM t') == '4', q('T', 'SELECT MAX(Id) FROM t'))
    b = "CREATE TABLE t(Id int IDENTITY(-1,-1) PRIMARY KEY, v int);"
    fresh(b + "INSERT t(v) VALUES(1);", b + "INSERT t(v) VALUES(5),(6),(7);"); o = {'syncDeletes': False}; apply(data(o), o)
    ok('IDENTITY giảm dần', not tryq('T', 'INSERT t(v) VALUES(1)'))

@test
def drift_data():
    "Dữ liệu Target thay đổi sau lần so sánh"
    t = "CREATE TABLE t(Id int PRIMARY KEY,v int);"
    fresh(t + "INSERT t VALUES(1,1),(2,2)", t + "INSERT t VALUES(1,5)")
    r = data(); q('T', "INSERT t VALUES(77,7)"); a = apply(r)
    ok('dừng với mã drift', a['errorCode'] == 'drift' and a['errorData'][0]['table'] == 'dbo.t', a); ok('dòng mới còn nguyên', q('T', 'SELECT COUNT(*) FROM t WHERE Id=77') == '1')
    r = data(); q('T', "UPDATE t SET v=6 WHERE Id=1"); ok('giá trị bị sửa (số lượng không đổi) cũng phát hiện', apply(r)['errorCode'] == 'drift')
    ok('force: vẫn chạy được', apply(r, force=True)['status'] == 'done'); ok('kết quả giống nhau', data()['by']['dbo.t']['status'] == 'Identical')

@test
def drift_schema():
    "Cấu trúc Target thay đổi sau lần so sánh"
    fresh("EXEC('CREATE PROC p AS SELECT 1')", "EXEC('CREATE PROC p AS SELECT 2')"); r = schema(); q('T', "EXEC('ALTER PROC p AS SELECT ''hotfix''')")
    d = deploy(r); ok('dừng với mã drift', d['errorCode'] == 'drift', d); ok('hotfix còn nguyên', 'hotfix' in q('T', 'SELECT definition FROM sys.sql_modules'))
    s = post('/api/schema/script', {'compareId': r['compareId'], 'ids': None}); e = job('/api/execute', {'file': s['file'], 'compareId': r['compareId']}); ok('chạy script cũng được kiểm tra', e['errorCode'] == 'drift', e)
    r = schema(); q('T', "CREATE TABLE khac(Id int)"); ok('thay đổi không liên quan không chặn', deploy(r)['status'] == 'done')

@test
def no_key_exact():
    "Bảng không có khóa: so sánh chính xác"
    t = "CREATE TABLE f(a float, s varchar(10));"
    for n, a, b in [('khoảng trắng cuối', "1,'ab '", "1,'ab'"), ('float chữ số thứ 16', "1234567890123456,'a'", "1234567890123457,'a'"), ('float rất lớn', "1e300,'a'", "2e300,'a'")]:
        fresh(t + f"INSERT f VALUES({a})", t + f"INSERT f VALUES({b})"); r = data(); x = r['by']['dbo.f']
        ok(n + ': thấy khác', x['status'] == 'Different' and cnt(x) == (0, 1, 1), x); a_ = apply(r); y = data()['by']['dbo.f']; ok(n + ': đồng bộ xong giống nhau', a_['status'] == 'done' and y['status'] == 'Identical', (a_['error'], y))

@test
def keys():
    "Khóa đặc biệt"
    t = "CREATE TABLE k(c varchar(10) PRIMARY KEY,v int);"
    for mode in ('bulk', 'script'):
        fresh(t + "INSERT k VALUES('A ',1)", t + "INSERT k VALUES('A',1)"); r = data(); a = apply(r, {'applyMode': mode}); x = data()['by']['dbo.k']; ok(f'khóa khác khoảng trắng cuối / {mode}', x['status'] == 'Identical', (a['error'], x))
        u = "CREATE TABLE u(c int NULL, d int NULL, v int); CREATE UNIQUE INDEX ux ON u(c,d);"
        fresh(u + "INSERT u VALUES(NULL,1,10),(2,NULL,20)", u + "INSERT u VALUES(NULL,1,11),(3,NULL,20)"); r = data(); a = apply(r, {'applyMode': mode}); x = data()['by']['dbo.u']; ok(f'unique có NULL / {mode}', x['status'] == 'Identical', (a['error'], x))
        g = "CREATE TABLE g(k float PRIMARY KEY, v int);"
        fresh(g + "INSERT g VALUES(1e300,1),(0.1,2)", g + "INSERT g VALUES(1e300,2)"); r = data(); a = apply(r, {'applyMode': mode}); x = data()['by']['dbo.g']; ok(f'khóa float / {mode}', x['status'] == 'Identical', (a['error'], x))
    n = "CREATE TABLE n(a int, b int);"
    fresh(n + "INSERT n VALUES(1,1),(1,2)", n + "INSERT n VALUES(1,1)"); x = data({'customKeys': {'dbo.n': ['a']}})['by']['dbo.n']; ok('khóa tự chọn bị trùng: báo lỗi', x['status'] == 'Error' and 'không duy nhất' in x['message'], x)

@test
def big_decimal():
    "decimal trên 28 chữ số"
    t = "CREATE TABLE d(Id int PRIMARY KEY, v decimal(38,10), w decimal(38,0));"
    for mode in ('bulk', 'script'):
        fresh(t + "INSERT d VALUES(1,1234567890123456789012345678.1234567890,99999999999999999999999999999999999999),(2,1.5,NULL),(3,-0.0000000001,-7)", t + "INSERT d VALUES(1,1234567890123456789012345678.1234567891,1)")
        r = data(); x = r['by']['dbo.d']; ok(f'{mode}: so sánh được', cnt(x) == (1, 2, 0), x); a = apply(r, {'applyMode': mode}); y = data()['by']['dbo.d']; ok(f'{mode}: đồng bộ đúng', y['status'] == 'Identical', (a['error'], y))
        rb = a['result']['rollback']; e = job('/api/execute', {'file': rb, 'target': T}); ok(f'{mode}: rollback đúng', e['status'] == 'done' and q('T', 'SELECT CONCAT(v,\' \',w) FROM d') == '1234567890123456789012345678.1234567891 1', e['error'])

@test
def fk_untrusted():
    "FK untrusted có dòng mồ côi"
    t = "CREATE TABLE p(Id int PRIMARY KEY,n int);CREATE TABLE c(Id int PRIMARY KEY,pid int);INSERT p VALUES(1,1);INSERT c VALUES(1,1),(2,99);ALTER TABLE c WITH NOCHECK ADD CONSTRAINT fk FOREIGN KEY(pid) REFERENCES p(Id);"
    fresh(t + "UPDATE p SET n=2", t); a = apply(data()); ok('đồng bộ được', a['status'] == 'done', a['error'])
    ok('FK vẫn bật', q('T', "SELECT CAST(is_disabled AS int) FROM sys.foreign_keys") == '0'); ok('có thông báo', any('untrusted' in n['message'] for n in schema()['notices']))
    t = t.replace('INSERT c VALUES(1,1),(2,99);', 'INSERT c VALUES(1,1);').replace('WITH NOCHECK ADD', 'WITH CHECK ADD')
    fresh(t + "UPDATE p SET n=2", t); apply(data()); ok('FK trusted vẫn trusted', q('T', "SELECT CAST(is_not_trusted AS int) FROM sys.foreign_keys") == '0')

@test
def renamed_module():
    "Module từng đổi tên bằng sp_rename / chuyển schema"
    fresh("EXEC('CREATE   PROC /* x */ dbo.pOld AS SELECT 1');EXEC sp_rename 'dbo.pOld','pNew';EXEC('CREATE SCHEMA s2');EXEC('CREATE VIEW [dbo].[v 1] AS SELECT 1 a');ALTER SCHEMA s2 TRANSFER dbo.[v 1];"
          "CREATE TABLE t(Id int);EXEC('CREATE TRIGGER trOld ON t AFTER INSERT AS SELECT 1');EXEC sp_rename 'trOld','trNew'", "")
    converge('đổi tên'); ok('Target có đúng tên', q('T', "SELECT STRING_AGG(CONCAT(SCHEMA_NAME(schema_id),'.',name),',') WITHIN GROUP(ORDER BY name) FROM sys.objects WHERE type IN('P','V','TR')") == 'dbo.pNew,dbo.trNew,s2.v 1',
        q('T', "SELECT STRING_AGG(name,',') FROM sys.objects WHERE type IN('P','V','TR')"))

TT = "CREATE TABLE emp(Id int CONSTRAINT pe PRIMARY KEY, v int, f datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, u datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL, PERIOD FOR SYSTEM_TIME(f,u)) WITH(SYSTEM_VERSIONING=ON(HISTORY_TABLE=dbo.emp_h));"
TV = "SELECT STRING_AGG(CONCAT(name,'=',temporal_type),',') WITHIN GROUP(ORDER BY name) FROM sys.tables"
@test
def temporal():
    "Temporal table"
    fresh(TT + "INSERT emp(Id,v) VALUES(1,1),(3,3);UPDATE emp SET v=2 WHERE Id=1;", ""); converge('tạo mới'); ok('là temporal thật', q('T', TV) == 'emp=2,emp_h=1', q('T', TV))
    for mode in ('bulk', 'script'):
        q('T', "DELETE emp;INSERT emp(Id,v) VALUES(1,0),(9,9)"); r = data(); ok(f'{mode}: không so bảng lịch sử', list(r['by']) == ['dbo.emp']); a = apply(r, {'applyMode': mode}); x = data()['by']['dbo.emp']; ok(f'{mode}: đồng bộ dữ liệu', x['status'] == 'Identical', (a['error'], x))
    q('S', "ALTER TABLE emp ADD w int NULL, z varchar(5) NOT NULL CONSTRAINT dz DEFAULT 'a';ALTER TABLE emp ALTER COLUMN v bigint;CREATE INDEX iv ON emp(v);"); converge('sửa cột khi đang versioning'); ok('vẫn temporal', q('T', TV) == 'emp=2,emp_h=1')
    q('S', "ALTER TABLE emp SET (SYSTEM_VERSIONING=ON(HISTORY_RETENTION_PERIOD=6 MONTHS))"); converge('retention')
    plain = "CREATE TABLE emp(Id int CONSTRAINT pe PRIMARY KEY, v int);INSERT emp VALUES(1,1);"
    fresh(TT, plain); d, r = converge('bảng thường → temporal'); ok('giữ dữ liệu', q('T', 'SELECT COUNT(*) FROM emp') == '1')
    fresh(plain, TT + "INSERT emp(Id,v) VALUES(5,5);UPDATE emp SET v=6"); r = schema(); d = deploy(r); left = diffs(schema()); ok('temporal → bảng thường', d['status'] == 'done' and [x[1] for x in left] == ['emp_h'], (d['error'], left)); ok('lịch sử được giữ', q('T', 'SELECT COUNT(*) FROM emp_h') == '1')
    fresh("CREATE TABLE a(Id int)", TT); converge('DROP bảng temporal')
    fresh(TT.replace('Id int', 'Id int IDENTITY'), TT); r = schema(); d = deploy(r); rv = job('/api/schema/review', {'compareId': r['compareId'], 'ids': None})['result']; ok('cần rebuild: bỏ qua và cảnh báo', d['status'] == 'done' and any('KHÔNG được triển khai' in w['message'] for w in rv['warnings']) and q('T', TV) == 'emp=2,emp_h=1', (d['error'], rv['warnings']))

@test
def unmask():
    "Data masking khi thiếu quyền UNMASK"
    t = "CREATE TABLE m(Id int PRIMARY KEY, e varchar(50) MASKED WITH(FUNCTION='email()'));"
    fresh(t + "INSERT m VALUES(1,'nguyen@corp.vn');", t + "INSERT m VALUES(1,'that@corp.vn')")
    q('S', "IF SUSER_ID('relrd') IS NULL CREATE LOGIN relrd WITH PASSWORD='Str0ng!Pass2';\nGO\nCREATE USER relrd;ALTER ROLE db_datareader ADD MEMBER relrd;GRANT VIEW DEFINITION TO relrd;")
    sa = dict(S); S.update(user='relrd', password='Str0ng!Pass2')
    try:
        r = data(); x = r['by']['dbo.m']; ok('báo lỗi, không so sánh', 'UNMASK' in (x['message'] or ''), x); apply(r); ok('Target không bị ghi đè', q('T', 'SELECT e FROM m') == 'that@corp.vn')
        q('S', "GRANT UNMASK TO relrd"); ok('có quyền thì so sánh bình thường', data()['by']['dbo.m']['status'] == 'Different')
    finally: S.update(sa)

B = "CREATE TABLE t(Id int NOT NULL CONSTRAINT pk PRIMARY KEY, v int, x xml);"
@test
def storage():
    "Nén, index disable, fill factor, XML index, masking, DDL trigger"
    for n, s, t in [
        ('nén clustered', B + "ALTER TABLE t REBUILD WITH(DATA_COMPRESSION=PAGE)", B), ('nén heap', "CREATE TABLE h(a int) WITH(DATA_COMPRESSION=ROW)", "CREATE TABLE h(a int)"), ('bỏ nén', B, B + "ALTER TABLE t REBUILD WITH(DATA_COMPRESSION=PAGE)"),
        ('index disable ở Target', B + "CREATE INDEX i ON t(v);", B + "CREATE INDEX i ON t(v);ALTER INDEX i ON t DISABLE;"), ('index disable ở Source', B + "CREATE INDEX i ON t(v);ALTER INDEX i ON t DISABLE;", B + "CREATE INDEX i ON t(v);"),
        ('XML index', B + "CREATE PRIMARY XML INDEX xi ON t(x);CREATE XML INDEX xp ON t(x) USING XML INDEX xi FOR PATH", B), ('fill factor', B + "CREATE INDEX i ON t(v) WITH(FILLFACTOR=70,DATA_COMPRESSION=PAGE);", B + "CREATE INDEX i ON t(v);"),
        ('thêm mask', "CREATE TABLE m(Id int CONSTRAINT pm PRIMARY KEY, e varchar(50) MASKED WITH(FUNCTION='email()'))", "CREATE TABLE m(Id int CONSTRAINT pm PRIMARY KEY, e varchar(20))"), ('bỏ mask', "CREATE TABLE m(Id int CONSTRAINT pm PRIMARY KEY, e varchar(50))", "CREATE TABLE m(Id int CONSTRAINT pm PRIMARY KEY, e varchar(50) MASKED WITH(FUNCTION='email()'))"),
        ('DDL trigger', "EXEC('CREATE TRIGGER dt ON DATABASE FOR DROP_TABLE AS PRINT 1')", ""), ('sửa DDL trigger', "EXEC('CREATE TRIGGER dt ON DATABASE FOR DROP_TABLE AS PRINT 1');", "EXEC('CREATE TRIGGER dt ON DATABASE FOR DROP_TABLE AS PRINT 2');EXEC('DISABLE TRIGGER dt ON DATABASE')"), ('xóa DDL trigger', "", "EXEC('CREATE TRIGGER dt ON DATABASE FOR DROP_TABLE AS PRINT 1')"),
        ('đổi PK khi có XML index', B.replace('Id int NOT NULL', 'Id bigint NOT NULL') + "CREATE PRIMARY XML INDEX xi ON t(x);", B + "CREATE PRIMARY XML INDEX xi ON t(x);INSERT t VALUES(1,1,'<a/>')")]:
        fresh(s, t); converge(n)
    fresh(B + "CREATE INDEX i ON t(v) WITH(FILLFACTOR=70);", B + "CREATE INDEX i ON t(v);"); ok('tùy chọn bỏ qua nén / fill factor', not diffs(schema({'ignoreStorage': True})))
    # rollback cấu trúc
    fresh(B + "CREATE INDEX i ON t(v) WITH(FILLFACTOR=70);ALTER TABLE t REBUILD WITH(DATA_COMPRESSION=PAGE)", B + "CREATE INDEX i ON t(v);ALTER INDEX i ON t DISABLE"); d0 = diffs(schema()); d = deploy(schema()); e = job('/api/execute', {'file': d['result']['rollback'], 'target': T}); ok('rollback về trạng thái cũ', e['status'] == 'done' and diffs(schema()) == d0, e['error'])

@test
def roundtrip():
    "Thư mục script và snapshot giữ đủ thuộc tính mới"
    fresh(TT + B + "CREATE INDEX i ON t(v) WITH(FILLFACTOR=70);ALTER INDEX i ON t DISABLE;CREATE PRIMARY XML INDEX xi ON t(x);CREATE TABLE m(Id int CONSTRAINT pm PRIMARY KEY WITH(DATA_COMPRESSION=PAGE), e varchar(50) MASKED WITH(FUNCTION='email()'));EXEC('CREATE TRIGGER dt ON DATABASE FOR CREATE_TABLE AS PRINT 1')", "")
    f = '/tmp/sqlsync/rel_repo'; quiet(post('/api/scripts/export', {'source': spec(S), 'folder': f, 'clean': True})['jobId'])
    r = job('/api/schema/compare', {'source': spec(S), 'target': spec(T, 'scripts', f), 'options': {}}); ok('thư mục script', r['status'] == 'done' and not diffs(r['result']), r['error'] or diffs(r['result']))
    sn = quiet(post('/api/snapshot', {'source': spec(S)})['jobId']); r = job('/api/schema/compare', {'source': spec(None, 'snapshot', sn['path']), 'target': spec(S), 'options': {}}); ok('snapshot', r['status'] == 'done' and not diffs(r['result']), r['error'] or diffs(r['result']))

@test
def notices():
    "Thứ chưa hỗ trợ phải được báo"
    fresh("CREATE PARTITION FUNCTION pf(int) AS RANGE LEFT FOR VALUES(10);CREATE PARTITION SCHEME ps AS PARTITION pf ALL TO([PRIMARY]);CREATE TABLE z(Id int CONSTRAINT zz PRIMARY KEY) ON ps(Id);EXEC('CREATE PROC e WITH ENCRYPTION AS SELECT 1')",
          "CREATE TABLE z(Id int CONSTRAINT zz PRIMARY KEY);EXEC('CREATE PROC e WITH ENCRYPTION AS SELECT 2')")
    r = schema(); m = ' '.join(n['message'] for n in r['notices']); ok('partition', 'Partition' in m, m); ok('module mã hóa không bị coi là giống nhau', any(x[1] == 'e' for x in diffs(r)) and 'ENCRYPTION' in m, diffs(r))

def main():
    pat = sys.argv[1] if len(sys.argv) > 1 else ''
    for f in tests:
        if pat not in f.__name__: continue
        print(f'— {f.__doc__}')
        try: f()
        except Exception as e: ok(f.__name__ + ' chạy hết', False, repr(e)[:600])
    print(f"RELIABILITY: {ran - len(bad)} / {ran} đạt")
    sys.exit(1 if bad else 0)

if __name__ == '__main__': main()
