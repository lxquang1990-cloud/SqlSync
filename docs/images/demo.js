// Quay demo.gif: so sánh -> diff -> review -> triển khai -> đồng bộ dữ liệu -> giống hệt nhau.
// Cần tests/erp/reset_erp.sh chạy ngay trước đó (script này GHI vào ErpTgt).
const { chromium } = require('playwright'); const fs = require('fs'); const path = require('path');
const dir = process.argv[2] || '/tmp/sqlsync/demo'; fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true });
(async () => {
  const b = await chromium.launch(); const p = await b.newPage({ viewport: { width: 1200, height: 750 } });
  let n = 0; const list = [];
  const f = async ms => { const name = `${String(n++).padStart(2, '0')}.png`; await p.screenshot({ path: path.join(dir, name) }); list.push([name, ms]); };
  const idle = async () => { await p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 180000 }); await p.waitForTimeout(600); };
  const top = (s, o = 84) => p.evaluate(([s, o]) => window.scrollTo(0, document.querySelector(s).getBoundingClientRect().top + scrollY - o), [s, o]);
  await p.goto('http://localhost:5080'); await f(900);
  for (const [s, srv, db] of [['src', 'localhost,14331', 'ErpSrc'], ['tgt', 'localhost,14332', 'ErpTgt']]) {
    for (const [k, v] of [['server', srv], ['user', 'sa'], ['password', 'Str0ng!Pass'], ['database', db]]) await p.fill(`#conn-${s} [data-f=${k}]`, v);
    await f(700);
  }
  await p.click('#btnSchemaCompare'); await p.waitForTimeout(300); await idle(); await f(1600);
  await p.click('#schemaGrid tbody tr[data-id="Table:hr.Employee"]'); await p.waitForTimeout(400); await top('#schemaDetail'); await f(2600);
  await p.click('#btnSchemaDeploy'); await p.waitForTimeout(300); await idle();
  await p.click('#mDeploy .step[data-step="2"]'); await f(2200); await p.click('#mDeploy .step[data-step="3"]'); await f(1800);
  await p.click('#wDeploy'); await p.fill('#cInput', 'ErpTgt'); await f(1400); await p.click('#cOk');
  await p.waitForSelector('#mInfo:not(.hidden)', { timeout: 120000 }); await idle(); await f(2000); await p.click('#mInfo [data-close]');
  await p.evaluate(() => scrollTo(0, 0)); await f(1600);
  await p.click('.tab[data-tab=data]'); await p.click('#btnDataCompare'); await p.waitForTimeout(300); await idle(); await top('.tabs', 70); await f(2200);
  await p.click('#dataGrid tbody tr[data-k="hr.Employee"]'); await p.waitForSelector('#rowGrid tbody tr[data-id]'); await p.waitForTimeout(400); await top('#dataDetail'); await f(2400);
  await p.click('#btnDataSync'); await p.fill('#cInput', 'ErpTgt'); await f(1200); await p.click('#cOk');
  await p.waitForSelector('#mInfo:not(.hidden)', { timeout: 180000 }); await idle(); await f(2200); await p.click('#mInfo [data-close]'); await p.waitForTimeout(500); await top('.tabs', 70); await f(3500);
  fs.writeFileSync(path.join(dir, 'list.json'), JSON.stringify(list)); await b.close();
})();
