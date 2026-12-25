// Giữ kết quả sau F5, lật trang từ file tạm, hộp thoại khi Target đã thay đổi. Cần: reset.sh + sync_schema.py
const { chromium } = require('playwright'); const { execSync } = require('child_process');
const sql = q => execSync(`docker exec sql14332 /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Str0ng!Pass' -C -b -I -d SalesTgt -h -1 -Q "SET NOCOUNT ON; ${q}"`).toString().trim();
let bad = 0; const ok = (n, c, x = '') => { console.log(c ? '✔' : '✘', n, c ? '' : x); if (!c) bad++; };
(async () => {
  const b = await chromium.launch(); const p = await b.newPage({ viewport: { width: 1360, height: 900 } }); p.setDefaultTimeout(30000);
  const errs = []; p.on('pageerror', e => errs.push(e.message));
  const idle = async () => { await p.waitForTimeout(200); await p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 90000 }); await p.waitForTimeout(300); };
  const text = s => p.textContent(s).then(x => x.replace(/\s+/g, ' ').trim());
  await p.goto('http://localhost:5080'); await p.evaluate(() => localStorage.clear()); await p.reload();
  ok('Encrypt bật mặc định', await p.isChecked('#conn-src [data-f=encrypt]'));
  for (const [s, port, db] of [['src', 14331, 'SalesSrc'], ['tgt', 14332, 'SalesTgt']])
    for (const [f, v] of [['server', 'localhost,' + port], ['user', 'sa'], ['password', 'Str0ng!Pass'], ['database', db]]) await p.fill(`#conn-${s} [data-f=${f}]`, v);
  sql("EXEC('ALTER PROC dbo.usp_GetCustomer @Id int AS SELECT 0 x')");
  await p.click('#btnSchemaCompare'); await idle();
  await p.click('.tab[data-tab=data]'); await p.click('#btnDataCompare'); await idle();
  await p.click('#dataGrid tr[data-k="dbo.Customers"]'); await p.waitForSelector('#rowGrid tr[data-id]');
  await p.click('#rowGrid tbody tr[data-id] >> nth=0'); await p.click('#dataGrid tr[data-k="dbo.Products"] input');
  const before = await text('#dataSel');
  await p.reload(); await p.waitForSelector('#dataGrid tr[data-k]'); await p.waitForSelector('#rowGrid tr[data-id]');
  ok('F5: giữ kết quả và lựa chọn', await text('#dataSel') === before, [before, await text('#dataSel')]);
  ok('F5: giữ tab đang mở', await p.isVisible('#tab-data')); ok('F5: giữ dòng đã bỏ chọn', await p.$$eval('#rowGrid tr.unsel', x => x.length) === 1);
  ok('F5: không lưu mật khẩu', !(await p.evaluate(() => JSON.stringify({ ...localStorage, ...sessionStorage }))).includes('Str0ng'));
  // drift dữ liệu
  sql("UPDATE dbo.Customers SET Name=N'Vừa sửa' WHERE Id=2");
  await p.click('#dataAll'); if (!await p.isChecked('#dataAll')) await p.click('#dataAll');
  const go = async () => { await p.click('#btnDataSync'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk'); };
  await go(); await p.waitForSelector('#mDrift:not(.hidden)');
  ok('Hộp thoại nêu đúng bảng', /dbo\.Customers/.test(await text('#dfList'))); if (process.env.SHOT) await p.screenshot({ path: process.env.SHOT });
  await p.click('#mDrift [data-close]'); await p.waitForTimeout(200); ok('Đóng: không ghi gì', sql('SELECT COUNT(*) FROM dbo.Customers WHERE Id=2 AND Name=N\'Vừa sửa\'') === '1');
  await go(); await p.waitForSelector('#mDrift:not(.hidden)'); await p.click('#dfForce'); await p.waitForSelector('#mInfo:not(.hidden)'); await p.click('#mInfo [data-close]'); await idle();
  ok('Vẫn chạy: ghi được', sql('SELECT COUNT(*) FROM dbo.Customers WHERE Name=N\'Vừa sửa\'') === '0');
  // app đã quên phiên cũ
  await p.addInitScript(() => sessionStorage.setItem('sqlsync.session', JSON.stringify({ tab: 'data', data: { id: 'khong-co', sel: [] } })));
  await p.reload(); await p.waitForTimeout(800); ok('Phiên không còn: về màn hình trống, không lỗi', await p.isVisible('#dataEmpty'));
  console.log('errors:', errs, 'bad:', bad); await b.close(); process.exit(bad || errs.length ? 1 : 0);
})();
