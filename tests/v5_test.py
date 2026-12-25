"""5.0: quy tắc cột, môi trường được bảo vệ, lịch sử + rollback, dòng lệnh."""
import os, json, tempfile, glob
import reliability as R
from reliability import *
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'SqlSync.Web')
DLL = glob.glob(os.path.join(ROOT, 'bin', 'Debug', 'net8.0', 'SqlSync.dll'))[0]
CS = "Server=localhost,{};Database={};User Id=sa;Password=Str0ng!Pass;TrustServerCertificate=True"
ENV = dict(os.environ, SRC_DB=CS.format(14331, 'RelSrc'), TGT_DB=CS.format(14332, 'RelTgt'))
def cli(*a, env=None):
    r = subprocess.run(['dotnet', DLL, *a], capture_output=True, text=True, cwd=ROOT, env=dict(ENV, **(env or {})))
    return r.returncode, r.stdout + r.stderr
ST = ['--source', 'env:SRC_DB', '--target', 'env:TGT_DB']
def envs(l): 
    r = urllib.request.Request(B + '/api/environments', data=json.dumps(l).encode(), headers={'Content-Type': 'application/json'}, method='PUT'); return json.load(urllib.request.urlopen(r))
def hist(): return get('/api/history')
B = "http://localhost:5080"
R.tests.clear(); test = R.test

C = "CREATE TABLE c(Id int PRIMARY KEY, Name nvarchar(50), Email varchar(100), Phone char(12), Note varchar(20) NULL, Dob date NULL, UpdatedAt datetime2 NOT NULL);"
@test
def column_rules():
    "Quy tắc theo cột"
    ins = "INSERT c VALUES(1,N'An','an@corp.vn','0901234567','x','1990-01-02','2024-01-01'),(2,N'Bình','an@corp.vn',NULL,'y',NULL,'2024-01-01'),(3,N'Chi','chi@corp.vn','0911111111',NULL,'2000-05-05','2024-03-03');"
    rules = ['*.UpdatedAt = ignore', 'dbo.c.Email = email', 'c.Phone = phone', 'Note = null', '*.Dob = fixed:1900-01-01', '# ghi chú']
    for mode in ('bulk', 'script'):
        fresh(C + ins, C + "INSERT c VALUES(1,N'An cũ','that@that.vn','0900000000','z',NULL,'2020-02-02')")
        o = {'columnRules': rules}; r = data(o); x = r['by']['dbo.c']; ok(f'{mode}: so sánh', cnt(x) == (1, 2, 0), x); a = apply(r, {'applyMode': mode}); ok(f'{mode}: đồng bộ', a['status'] == 'done', a['error'])
        rows = [l.split('|') for l in q('T', "SELECT CONCAT_WS('|',Id,Email,RTRIM(Phone),ISNULL(Note,'-'),CONVERT(varchar,Dob,23),CONVERT(varchar,UpdatedAt,23)) FROM c ORDER BY Id").split('\n')]
        ok(f'{mode}: email che, giá trị trùng vẫn trùng', rows[0][1] == rows[1][1] != rows[2][1] and rows[0][1].endswith('@example.com'), rows); ok(f'{mode}: không còn dữ liệu thật', 'corp.vn' not in str(rows) and '0901234567' not in str(rows))
        ok(f'{mode}: null / fixed', rows[0][3] == '-' and rows[0][4] == '1900-01-01', rows[0]); ok(f'{mode}: UpdatedAt cũ được giữ, dòng mới lấy theo Source', rows[0][5] == '2020-02-02' and rows[2][5] == '2024-03-03', rows)
        y = data(o)['by']['dbo.c']; ok(f'{mode}: so lại giống nhau', y['status'] == 'Identical', y)
        pg = post('/api/data/rows', {'compareId': r['compareId'], 'table': 'dbo.c', 'kind': 'insert', 'q': '', 'offset': 0, 'limit': 10}); ok(f'{mode}: giao diện cũng không thấy dữ liệu thật', 'corp.vn' not in json.dumps(pg))
        sc = job('/api/data/script', {'compareId': r['compareId'], 'tables': None, 'options': {'applyMode': mode}}); ok(f'{mode}: script không chứa dữ liệu thật', 'chi@corp.vn' not in urllib.request.urlopen(B + '/api/files/' + sc['result']['file']).read().decode())
    r = data({'columnRules': ['c.UpdatedAt = hash']}); ok('quy tắc không hợp kiểu: báo lỗi, không chép', r['by']['dbo.c']['status'] == 'NoKey' and 'chỉ dùng được cho cột chuỗi' in r['by']['dbo.c']['message'], r['by']['dbo.c'])
    ok('quy tắc cho cột khóa: báo lỗi', data({'columnRules': ['c.Id = null']})['by']['dbo.c']['status'] == 'NoKey')
    e = job('/api/data/compare', {'source': spec(S), 'target': spec(T), 'options': {'columnRules': ['c.Email emial']}}); ok('sai cú pháp: báo lỗi', e['status'] == 'error' and 'không hợp lệ' in e['error'], e)
    n = "CREATE TABLE n(a int, UpdatedAt datetime2);"; fresh(n + "INSERT n VALUES(1,'2024-01-01')", n + "INSERT n VALUES(1,'2020-01-01')"); ok('bảng không khóa + ignore', data({'columnRules': ['*.UpdatedAt=ignore']})['by']['dbo.n']['status'] == 'Identical')
    fresh(C + ins, C + ins); r = data({'columnRules': ['*.UpdatedAt=ignore']}); q('T', "UPDATE c SET UpdatedAt='2025-01-01'"); q('T', "UPDATE c SET Name='z' WHERE Id=1"); r = data({'columnRules': ['*.UpdatedAt=ignore']}); q('T', "UPDATE c SET UpdatedAt='2026-01-01'"); ok('cột bỏ qua thay đổi không tính là drift', apply(r)['status'] == 'done')

@test
def environments():
    "Môi trường được bảo vệ"
    t = "CREATE TABLE t(Id int PRIMARY KEY);"; fresh(t + "INSERT t VALUES(1)", t)
    try:
        for mode in ('readonly', 'confirm'):
            for name, rule in [('theo địa chỉ', {'server': 'localhost,14332', 'database': '*'}), ('theo tên server thật', {'server': q('T', 'SELECT @@SERVERNAME'), 'database': 'Rel*'})]:
                envs([{'name': 'PROD', 'mode': mode, **rule}]); r = data(); a = apply(r); ok(f'{mode} {name}: chặn dữ liệu', a['errorCode'] == mode, a); ok(f'{mode} {name}: force không vượt qua được', apply(r, force=True)['errorCode'] == mode)
        q('S', "CREATE TABLE u(Id int)"); s = schema(); ok('confirm: chặn cấu trúc', deploy(s)['errorCode'] == 'confirm'); sc = post('/api/schema/script', {'compareId': s['compareId'], 'ids': None}); ok('confirm: chặn chạy script', job('/api/execute', {'file': sc['file'], 'compareId': s['compareId']})['errorCode'] == 'confirm')
        ok('ack sai vẫn chặn', deploy(s, ack='prd')['errorCode'] == 'confirm'); ok('ack đúng thì chạy', deploy(s, ack='prod')['status'] == 'done')
        envs([{'name': 'PROD', 'mode': 'confirm', 'server': 'localhost,14332', 'database': '*'}]); ok('gợi ý theo địa chỉ', post('/api/environments/match', T)['env']['name'] == 'PROD' and post('/api/environments/match', S)['env'] is None)
        envs([{'name': 'PROD', 'mode': 'readonly', 'server': '*14332', 'database': '*'}]); rc, out = cli('sync', *ST, '--data', '--yes'); ok('dòng lệnh cũng bị chặn', rc == 3 and 'chỉ xem' in out, (rc, out)); ok('Target nguyên vẹn', q('T', 'SELECT COUNT(*) FROM t') == '0')
        f = '/tmp/sqlsync/rel_repo'; quiet(post('/api/scripts/export', {'source': spec(S), 'folder': f, 'clean': True})['jobId']); e = job('/api/schema/compare', {'source': spec(T, 'scripts', f), 'target': spec(S), 'options': {}}); ok('không dựng shadow DB trên server chỉ xem', e['errorCode'] == 'readonly', e)
        try: envs([{'name': '', 'mode': 'confirm'}]); ok('tên trống bị từ chối', False)
        except urllib.error.HTTPError as e: ok('tên trống bị từ chối', e.code == 400)
        p = os.path.join(ROOT, 'output', 'environments.json'); open(p, 'w').write('{hỏng'); a = apply(data()); ok('file bảo vệ hỏng: chặn, không coi như không có', a['status'] == 'error' and 'bị hỏng' in a['error'], a); os.remove(p)
    finally: envs([])

@test
def history():
    "Lịch sử và rollback"
    t = "CREATE TABLE t(Id int IDENTITY PRIMARY KEY, v int);"; fresh(t + "INSERT t(v) VALUES(1),(2),(3);CREATE TABLE moi(Id int)", t + "INSERT t(v) VALUES(9),(2)")
    n0 = len(hist()); deploy(schema()); h1 = hist()[0]; ok('ghi lịch sử cấu trúc', len(hist()) == n0 + 1 and h1['entry']['kind'] == 'schema' and h1['entry']['items'] == ['CREATE Table dbo.moi'], h1)
    a = apply(data()); h2 = hist()[0]; ok('ghi lịch sử dữ liệu', h2['entry']['summary'] == '+1 ~1 -0' and h2['entry']['database'] == 'RelTgt' and h2['canRollback'], h2); ok('không có mật khẩu', 'Str0ng' not in json.dumps(hist()))
    e = job(f"/api/history/{h2['entry']['id']}/rollback", {'target': S}); ok('sai Target: từ chối', e['errorCode'] == 'target', e)
    e = job(f"/api/history/{h2['entry']['id']}/rollback", {'target': T}); ok('rollback dữ liệu', e['status'] == 'done' and q('T', "SELECT STRING_AGG(v,',') WITHIN GROUP(ORDER BY Id) FROM t") == '9,2', e)
    ok('đánh dấu đã hoàn tác', [x for x in hist() if x['entry']['id'] == h2['entry']['id']][0]['entry'].get('rolledBackBy')); ok('không hoàn tác hai lần', job(f"/api/history/{h2['entry']['id']}/rollback", {'target': T})['status'] == 'error')
    e = job(f"/api/history/{h1['entry']['id']}/rollback", {'target': T}); ok('rollback cấu trúc', e['status'] == 'done' and q('T', "SELECT COUNT(*) FROM sys.tables") == '1', e)
    r = data(); q('T', "INSERT t(v) VALUES(5)"); n = len(hist()); apply(r); ok('drift (chưa ghi gì) không vào lịch sử', len(hist()) == n)
    q('T', "ALTER TABLE t ADD CONSTRAINT ck CHECK (v<3)" if False else "DELETE t WHERE v>2; ALTER TABLE t ADD CONSTRAINT ck CHECK (v<3)"); r = data(); a = apply(r); h = hist()[0]; ok('lần lỗi cũng được ghi', a['status'] == 'error' and h['entry']['status'] == 'error' and not h['canRollback'], (a, h))

@test
def command_line():
    "Dòng lệnh"
    t = "CREATE TABLE t(Id int PRIMARY KEY, v int);"; fresh(t + "INSERT t VALUES(1,1),(2,2);CREATE TABLE moi(Id int PRIMARY KEY);INSERT moi VALUES(1)", t + "INSERT t VALUES(1,5),(9,9);CREATE TABLE cu(Id int);INSERT cu VALUES(1)")
    d = tempfile.mkdtemp()
    rc, o = cli('compare', *ST, '--report', d + '/r.html'); ok('compare: mã 1 khi khác', rc == 1 and 'dbo.moi' in o and 'INSERT 1 · UPDATE 1 · DELETE 1' in o, (rc, o)); ok('báo cáo HTML', sorted(os.listdir(d)) == ['r.data.html', 'r.schema.html'], os.listdir(d))
    rc, o = cli('sync', *ST); ok('sync không --yes: không ghi', rc in (1, 3) and q('T', 'SELECT COUNT(*) FROM t WHERE v=5') == '1', (rc, o))
    rc, o = cli('sync', *ST, '--yes'); ok('cảnh báo mất dữ liệu: mã 3', rc == 3 and 'NGHIÊM TRỌNG' in o and q('T', 'SELECT COUNT(*) FROM cu') == '1', (rc, o))
    rc, o = cli('sync', *ST, '--yes', '--no-delete', '--exclude', 'cu'); ok('sync --no-delete --exclude', rc == 0 and q('T', 'SELECT COUNT(*) FROM t') == '3' and q('T', 'SELECT COUNT(*) FROM cu') == '1', (rc, o))
    rc, o = cli('sync', *ST, '--yes', '--allow-data-loss'); ok('sync đầy đủ: mã 0', rc == 0, (rc, o)); rc, o = cli('compare', *ST, '--quiet'); ok('compare: mã 0 khi giống', rc == 0, (rc, o))
    q('S', 'UPDATE t SET v=100 WHERE Id=1'); rc, o = cli('compare', *ST, '--data', '--where', 'dbo.t=Id>1'); ok('--where', rc == 0, (rc, o)); rc, o = cli('compare', *ST, '--data', '--rule', 't.v = ignore', '--report', d + '/r.json'); ok('--rule và báo cáo JSON', rc == 0 and json.load(open(d + '/r.json'))['data'], (rc, o))
    cli('sync', *ST, '--yes', '--data'); rc, o = cli('history', '--limit', '1'); hid = o.split()[0]; ok('history', rc == 0 and 'data' in o, o); rc, o = cli('rollback', '--id', hid, '--target', 'env:TGT_DB', '--yes'); ok('rollback', rc == 0 and q('T', 'SELECT v FROM t WHERE Id=1') == '1', (rc, o))
    rc, o = cli('snapshot', '--source', 'env:SRC_DB', '--out', d + '/a'); rc2, o2 = cli('compare', '--source', d + '/a.snp.json', '--target', 'env:SRC_DB'); ok('snapshot rồi so sánh', rc == 0 and rc2 == 0, (o, o2))
    os.mkdir(d + '/repo'); rc, o = cli('export', '--source', 'env:SRC_DB', '--out', d + '/repo'); rc2, o2 = cli('compare', '--source', d + '/repo', '--target', 'env:SRC_DB'); ok('export rồi so sánh', rc == 0 and rc2 == 0, (o, o2))
    fresh(t + "INSERT t VALUES(1,1);CREATE TABLE f(a int);INSERT f VALUES(1)", t.replace('v int', 'v bigint, w int') + "CREATE TABLE f(a int)")
    import zipfile; VI = re.compile('[ăđơưạảấầậếềệọốồộớờợụủứừựỳ]')
    for ext in ('html', 'xlsx'):
        rc, o = cli('compare', *ST, '--lang', 'en', '--report', d + '/en.' + ext); ok(f'tiếng Anh, báo cáo {ext}: không còn tiếng Việt', rc == 1 and not VI.search(o), (rc, o))
        for p in ('schema', 'data'):
            import html as H_
            raw = open(f'{d}/en.{p}.{ext}').read() if ext == 'html' else ''.join(zipfile.ZipFile(f'{d}/en.{p}.{ext}').read(n).decode() for n in ['xl/sharedStrings.xml', 'xl/workbook.xml'])
            m = VI.search(H_.unescape(raw)); ok(f'báo cáo {p}.{ext}', not m, m and H_.unescape(raw)[max(0, m.start() - 60):m.start() + 60])
    ok('help tiếng Anh', 'Exit codes' in cli('help', '--lang', 'en')[1])
    for a, w in [(['sync', *ST, '--yes', '--no-delet'], 'không hiểu'), (['compare', '--source', 'env:KHONG_CO', '--target', 'env:TGT_DB'], 'chưa được đặt'), (['bay'], 'Lệnh không hiểu'), (['compare', '--source', 'Server=x;Pasword=bimat', '--target', 'env:TGT_DB'], 'không hợp lệ')]:
        rc, o = cli(*a); ok('dùng sai: ' + w, rc == 2 and w in o and 'bimat' not in o, (rc, o))
    post('/api/projects', {'name': 'CLI Prj', 'source': spec(dict(S, remember=True)), 'target': spec(dict(T, remember=True)), 'schemaOptions': {}, 'dataOptions': {}}); rc, o = cli('compare', '--project', 'CLI Prj', '--schema'); ok('--project dùng mật khẩu đã mã hóa', rc in (0, 1) and 'dbo.t' in o, (rc, o))
    urllib.request.urlopen(urllib.request.Request(B + '/api/projects/CLI%20Prj', method='DELETE')); ok('help', cli('help')[0] == 0)

if __name__ == '__main__': R.main()
