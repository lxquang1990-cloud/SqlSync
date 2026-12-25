// Các nút tải lại (↻): danh sách database, snapshot, bảng; và cache của giao diện
const { chromium } = require('playwright'); const { execSync } = require('child_process');
const sql = (c, q) => execSync(`docker exec ${c} /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Str0ng!Pass' -C -b -Q "${q}"`);
let bad = 0; const ok = (n, c, x = '') => { console.log(c ? '✔' : '✘', n, x); if (!c) bad++; };
(async () => {
  const b = await chromium.launch(); const p = await b.newPage({ viewport: { width: 1360, height: 850 } });
  const errs = []; p.on('pageerror', e => errs.push(e.message));
  p.setDefaultTimeout(8000);
  const U = 'http://localhost:5080';
  await p.goto(U); await p.evaluate(() => localStorage.clear()); await p.reload();
  for (const [s, port, db] of [['src', 14331, 'SalesSrc'], ['tgt', 14332, 'SalesTgt']])
    for (const [f, v] of [['server', 'localhost,' + port], ['user', 'sa'], ['password', 'Str0ng!Pass'], ['database', db]]) await p.fill(`#conn-${s} [data-f=${f}]`, v);
  const step = async (n, f) => { try { await f(); } catch (e) { ok(n, false, e.message.split('\n')[0]); } };
  await step('database', async () => {
    try { sql('sql14331', 'DROP DATABASE IF EXISTS ReloadTest'); } catch { }
    const opts = () => p.$$eval('#conn-src .dblist [role=option]', x => x.map(e => e.textContent.trim()));
    await p.click('#conn-src [data-act=dbs]'); await p.waitForSelector('#conn-src .dblist:not(.hidden) [role=option]');
    const a = await opts(); ok('Danh sách database hiện đủ dù ô đã có giá trị', a.length > 1 && a.includes('SalesSrc'), a.length);
    if (process.env.SHOT) await p.screenshot({ path: process.env.SHOT });
    sql('sql14331', 'CREATE DATABASE ReloadTest');
    await p.click('#conn-src [data-act=dbs]'); await p.waitForFunction(() => [...document.querySelectorAll('#conn-src .dblist [role=option]')].some(e => e.textContent.trim() === 'ReloadTest'));
    ok('Tải lại thấy database vừa tạo', true);
    await p.click('#conn-src .dblist [role=option]:has-text("ReloadTest")');
    ok('Chọn database từ danh sách', await p.inputValue('#conn-src [data-f=database]') === 'ReloadTest' && await p.isHidden('#conn-src .dblist'));
    ok('Lựa chọn được lưu', await p.evaluate(() => JSON.stringify(localStorage).includes('ReloadTest')));
    await p.fill('#conn-src [data-f=database]', 'sales'); ok('Gõ để lọc', (await opts()).every(x => /sales/i.test(x)));
    await p.press('#conn-src [data-f=database]', 'ArrowDown'); await p.press('#conn-src [data-f=database]', 'Enter');
    ok('Chọn bằng bàn phím', await p.inputValue('#conn-src [data-f=database]') === 'SalesSrc');
    sql('sql14331', 'DROP DATABASE ReloadTest');
  });
  await step('bảng', async () => {
    const n = () => p.$$eval('#tGrid tr[data-k]', x => x.length);
    await p.click('#tab-schema [data-pick-tables]'); await p.waitForSelector('#tGrid tr[data-k]'); const a = await n();
    sql('sql14331', 'CREATE TABLE SalesSrc.dbo.ReloadTbl(Id int PRIMARY KEY)');
    await p.click('#tReload'); await p.waitForSelector('#tGrid tr[data-k="dbo.ReloadTbl"]'); ok('Tải lại thấy bảng mới', await n() === a + 1);
    ok('Báo kết quả tải lại', /Đã tải lại/.test(await p.textContent('#tHint')));
    await p.click('#mTables [data-close]'); sql('sql14331', 'DROP TABLE SalesSrc.dbo.ReloadTbl');
    await p.click('#btnSchemaCompare'); await p.waitForSelector('#schemaGrid tr.grp');
    await p.click('#tab-schema [data-pick-tables]'); await p.waitForSelector('#tGrid tr[data-k]');
    ok('Mở lại sau khi so sánh: danh sách mới', !await p.$('#tGrid tr[data-k="dbo.ReloadTbl"]')); await p.click('#mTables [data-close]');
  });
  await step('snapshot', async () => {
    const snap = async () => { await p.evaluate(async () => { const c = { kind: 'db', conn: { server: 'localhost,14331', database: 'SalesSrc', auth: 'sql', user: 'sa', password: 'Str0ng!Pass', trustServerCertificate: true } };
      const { jobId } = await (await fetch('/api/snapshot', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ source: c }) })).json();
      while ((await (await fetch('/api/jobs/' + jobId)).json()).status === 'running') await new Promise(r => setTimeout(r, 200)); }); await p.waitForTimeout(1100); };
    const list = () => p.$$eval('#conn-src [data-f=snapList] option', o => o.map(x => x.value).filter(Boolean));
    await snap(); await p.click('#conn-src .seg [data-k=snapshot]'); await p.click('#conn-src [data-act=snaps]'); await p.waitForTimeout(500); const a = await list();
    await snap(); await p.click('#conn-src [data-act=snaps]'); await p.waitForTimeout(500); const c = await list(); ok('Tải lại thấy snapshot mới', c.length === a.length + 1);
    await p.selectOption('#conn-src [data-f=snapList]', c[1]); await p.reload(); await p.waitForTimeout(800);
    await p.selectOption('#conn-src [data-f=snapList]', c[0]);
    ok('Sau F5, đổi snapshot có tác dụng', await p.evaluate(() => getSpec('source').path) === c[0]);
  });
  const h = (await (await fetch(U + '/app.js')).headers.get('cache-control')) || ''; ok('Trình duyệt luôn kiểm tra bản giao diện mới', /no-cache/.test(h), h);
  console.log('errors:', errs, 'bad:', bad); await b.close(); process.exit(bad ? 1 : 0);
})();
