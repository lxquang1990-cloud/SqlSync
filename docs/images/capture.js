// Chụp lại screenshot cho README. Cần: test container đang chạy, tests/erp/reset_erp.sh, tests/restart.sh
// Dùng: node docs/images/capture.js
const { chromium } = require('playwright'); const path = require('path');
const out = n => path.join(__dirname, n);
(async () => {
  const b = await chromium.launch();
  for (const scheme of ['light', 'dark']) {
    const c = await b.newContext({ viewport: { width: 1360, height: 850 }, deviceScaleFactor: 2, colorScheme: scheme });
    const p = await c.newPage();
    p.on('pageerror', e => console.log('ERR', e.message));
    const idle = async () => { await p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 180000 }); await p.waitForTimeout(500); };
    const shot = n => p.screenshot({ path: out(`${n}-${scheme}.png`) });
    const top = (sel, off = 84) => p.evaluate(([s, o]) => window.scrollTo(0, document.querySelector(s).getBoundingClientRect().top + scrollY - o), [sel, off]);
    await p.goto('http://localhost:5080');
    for (const [s, srv, db] of [['src', 'localhost,14331', 'ErpSrc'], ['tgt', 'localhost,14332', 'ErpTgt']])
      for (const [f, v] of [['server', srv], ['user', 'sa'], ['password', 'Str0ng!Pass'], ['database', db]]) await p.fill(`#conn-${s} [data-f=${f}]`, v);
    await p.click('#btnSchemaCompare'); await p.waitForTimeout(300); await idle(); await p.waitForSelector('#schemaGrid tr.grp');
    await shot('overview');
    const ids = await p.$$eval('#schemaGrid tbody tr[data-id]', r => r.map(x => x.dataset.id)); if (scheme === 'light') console.log(ids.join('\n'));
    await p.click(`#schemaGrid tbody tr[data-id="${process.env.OBJ || ids[0]}"]`); await p.waitForTimeout(400); await top('#schemaDetail'); await p.waitForTimeout(200);
    await shot('schema-diff');
    await p.click('#btnSchemaDeploy'); await p.waitForTimeout(300); await idle(); await p.waitForSelector('#mDeploy:not(.hidden)');
    await p.click('#mDeploy .step[data-step="2"]'); await p.waitForTimeout(200); await shot('review'); await p.click('#mDeploy [data-close]');
    await p.click('.tab[data-tab=data]'); await p.click('#btnDataCompare'); await p.waitForTimeout(300); await idle(); await p.waitForSelector('#dataGrid tbody tr[data-k]');
    await p.click('#dataGrid tbody tr[data-k="hr.Employee"]'); await p.waitForSelector('#rowGrid tbody tr[data-id]'); await p.waitForTimeout(400);
    for (const i of [1, 4]) if (await p.locator("#rowGrid tbody tr[data-id]").count() > i) await p.click(`#rowGrid tbody tr[data-id] >> nth=${i}`);
    await top('.tabs', 70); await p.waitForTimeout(200); await shot('data');
    await top('#dataDetail'); await p.waitForTimeout(200); await shot('rows');
    await p.evaluate(() => scrollTo(0, 0)); await p.click('#tab-data [data-pick-tables]'); await p.waitForSelector('#tGrid tbody tr'); await p.waitForTimeout(500); await shot('tables');
    await p.click('#mTables [data-close]');
    // 5.0: quy tắc cột, môi trường, lịch sử (cần đã có vài lần đồng bộ trong lịch sử)
    await p.click('[data-toggle=pnlRules]'); await p.fill('#dRules', '*.UpdatedAt = ignore\nhr.Employee.Email = email\nhr.Employee.Salary = fixed:1000'); await p.click('#btnDataCompare'); await p.waitForTimeout(300); await idle();
    await p.click('#dataGrid tbody tr[data-k="hr.Employee"]'); await p.waitForSelector('#rowGrid tbody tr[data-id]'); await p.waitForTimeout(400); await top('.tabs', 70); await p.waitForTimeout(200); await shot('rules');
    await p.evaluate(() => scrollTo(0, 0)); await p.click('#btnEnv'); await p.waitForSelector('#mEnv:not(.hidden)'); await p.$$eval('#eGrid tbody tr', r => r.forEach(x => x.remove()));
    for (const [n, s, d, m] of [['PRODUCTION', 'PROD-SQL*', '*', 'readonly'], ['STAGING', '10.0.0.5*', 'Erp*', 'confirm']]) { await p.click('#eAdd'); const r = p.locator('#eGrid tbody tr').last(); await r.locator('[data-e=name]').fill(n); await r.locator('[data-e=server]').fill(s); await r.locator('[data-e=database]').fill(d); await r.locator('[data-e=mode]').selectOption(m); }
    await shot('environments'); await p.click('#mEnv [data-close]');
    await p.click('.tab[data-tab=history]'); await p.waitForTimeout(500); await top('.tabs', 70); await p.waitForTimeout(200); await shot('history');
    await c.close();
  }
  await b.close();
})();
