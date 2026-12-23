const { chromium } = require('playwright');
(async () => {
  const b = await chromium.launch();
  const p = await b.newPage({ viewport: { width: 1440, height: 1000 } });
  const errs = []; p.on('pageerror', e => errs.push(e.message)); p.on('console', m => m.type()==='error' && errs.push(m.text()));
  const shot = n => p.screenshot({ path: `/tmp/sqlsync/shots/v2_${n}.png` });
  const waitIdle = () => p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 90000 });
  await p.goto('http://localhost:5080');
  const fill = (side, f, v) => p.fill(`#conn-${side} [data-f=${f}]`, v);
  await fill('src','server','localhost,14331'); await fill('src','user','sa'); await fill('src','password','Str0ng!Pass'); await fill('src','database','SalesSrc');
  await fill('tgt','server','localhost,14332'); await fill('tgt','user','sa'); await fill('tgt','password','Str0ng!Pass'); await fill('tgt','database','SalesTgt');
  await p.check('#conn-src [data-f=remember]');
  // options + filter
  await p.click('[data-toggle=pnlOptions]'); await p.click('[data-toggle=pnlFilter]');
  await p.fill('#fExclude', 'dbo.sales_tmp');
  await p.screenshot({ path: '/tmp/sqlsync/shots/v2_0_options.png', fullPage: true });
  await p.click('[data-toggle=pnlOptions]'); await p.click('[data-toggle=pnlFilter]');
  await p.click('#btnSchemaCompare'); await waitIdle(); await p.waitForSelector('#schemaGrid tr.grp');
  await p.click('#schemaGrid tbody tr[data-id="Table:dbo.Customers"]');
  await shot('1_grid');
  await p.click('#schemaDetail [data-v=sum]'); await p.waitForTimeout(200);
  await p.screenshot({ path: '/tmp/sqlsync/shots/v2_2_summary.png', fullPage: true });
  // wizard
  await p.click('#btnSchemaDeploy'); await waitIdle(); await p.waitForSelector('#mDeploy:not(.hidden)');
  await shot('3_warnings');
  await p.click('#mDeploy .step[data-step="1"]'); await shot('4_items');
  await p.click('#wDeploy'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk');
  await p.waitForFunction(() => document.querySelector('#toast')?.textContent.includes('thành công'), null, { timeout: 90000 });
  await waitIdle(); await p.waitForTimeout(1500);
  await shot('4b_done'); console.log('done dialog:', (await p.textContent('#iBody')).replace(/\s+/g,' '));
  await p.click('#mInfo [data-close]');
  console.log('after deploy:', (await p.textContent('#schemaSummary')).replace(/\s+/g,' '));
  // project save
  await p.click('#btnProjSave'); await p.fill('#prInput', 'Sales Src→Tgt'); await p.click('#prOk'); await p.waitForTimeout(800);
  console.log('projects:', await p.$$eval('#projSelect option', o => o.map(x => x.textContent)));
  // snapshot of source
  await p.click('#conn-src [data-act=snapshot]'); await waitIdle(); await p.waitForTimeout(500);
  // export target to scripts folder, then switch target to scripts kind
  await p.click('#conn-tgt [data-act=export]'); await p.fill('#prInput', '/tmp/sqlsync/repoT'); await p.check('#prChk'); await p.click('#prOk'); await waitIdle();
  await p.click('#conn-tgt .seg button[data-k=scripts]'); await p.fill('#conn-tgt [data-f=folder]', '/tmp/sqlsync/repoT');
  await p.click('#conn-src .seg button[data-k=snapshot]'); await p.waitForTimeout(300);
  const opt = await p.$$eval('#conn-src [data-f=snapList] option', o => o.map(x => x.value).filter(Boolean));
  await p.selectOption('#conn-src [data-f=snapList]', opt[0]);
  await p.click('#btnSchemaCompare'); await waitIdle(); await p.waitForTimeout(500);
  console.log('snapshot vs folder:', (await p.textContent('#schemaSummary')).replace(/\s+/g,' '));
  await p.check('#showIdentical'); await p.waitForTimeout(200);
  await shot('5_snap_vs_folder');
  // reopen project → back to db/db
  await p.selectOption('#projSelect', 'Sales Src→Tgt'); await p.waitForTimeout(800);
  console.log('after open project kinds:', await p.$eval('#conn-src', e => e.dataset.kind), await p.$eval('#conn-tgt', e => e.dataset.kind), 'pwd:', await p.inputValue('#conn-src [data-f=password]'), 'exclude:', await p.inputValue('#fExclude'));
  // data
  await p.click('.tab[data-tab=data]'); await p.click('#btnDataCompare'); await waitIdle(); await p.waitForSelector('#dataGrid tbody tr[data-k]');
  await shot('6_data');
  console.log('errors:', errs);
  await b.close();
})();
