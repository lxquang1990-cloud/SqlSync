const { chromium } = require('playwright');
(async () => {
  const b = await chromium.launch();
  const p = await b.newPage({ viewport: { width: 1440, height: 1100 } });
  const errs = []; p.on('pageerror', e => errs.push(e.message)); p.on('console', m => m.type()==='error' && errs.push(m.text()));
  const waitIdle = () => p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 90000 });
  await p.goto('http://localhost:5080');
  await p.evaluate(() => localStorage.clear()); await p.reload();
  const fill = (side, f, v) => p.fill(`#conn-${side} [data-f=${f}]`, v);
  await fill('src','server','localhost,14331'); await fill('src','user','sa'); await fill('src','password','Str0ng!Pass'); await fill('src','database','SalesSrc');
  await fill('tgt','server','localhost,14332'); await fill('tgt','user','sa'); await fill('tgt','password','Str0ng!Pass'); await fill('tgt','database','SalesTgt');
  await p.click('.tab[data-tab=data]');
  await p.click('#btnDataCompare'); await waitIdle(); await p.waitForSelector('#dataGrid tbody tr[data-k]');
  // lọc dòng sales.Orders
  await p.click('#dataGrid tbody tr[data-k="sales.Orders"]'); await p.waitForSelector('#rfInput');
  await p.fill('#rfInput', 'OrderId <= 3'); await p.click('#rfApply'); await waitIdle(); await p.waitForTimeout(500);
  console.log('Orders sau lọc:', await p.textContent('#dataGrid tbody tr[data-k="sales.Orders"]'));
  // chọn dòng dbo.Customers
  await p.click('#dataGrid tbody tr[data-k="dbo.Customers"]'); await p.waitForSelector('#rowGrid tbody tr[data-id]');
  await p.click('#rowGrid tbody tr[data-id] >> nth=1');           // bỏ chọn 1 dòng UPDATE
  await p.click('#dataDetail [data-kind=insert]'); await p.waitForTimeout(400);
  await p.click('#rowNone'); await p.waitForTimeout(400);
  await p.click('#rowGrid tbody tr[data-id] >> nth=0');           // chỉ chọn 1 dòng INSERT
  await p.click('#dataDetail [data-kind=delete]'); await p.waitForTimeout(400); await p.click('#rowNone'); await p.waitForTimeout(300);
  await p.click('#dataDetail [data-kind=update]'); await p.waitForTimeout(500);
  await p.screenshot({ path: '/tmp/sqlsync/shots/rows_detail.png', fullPage: true });
  console.log('kinds:', await p.$$eval('#dataDetail [data-kind]', x => x.map(e => e.textContent)));
  console.log('sel:', (await p.textContent('#dataSel')).replace(/\s+/g, ' '));
  // chỉ đồng bộ 2 bảng
  await p.click('#dataAll'); await p.click('#dataAll');  // chọn lại tất cả
  for (const k of ['dbo.Counters','dbo.GuidKeyed','dbo.Logs','dbo.OnlySrc','dbo.OrderItems','dbo.Products']) await p.click(`#dataGrid tbody tr[data-k="${k}"] input`);
  await p.click('#btnDataSync'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk');
  try { await p.waitForSelector('#mInfo:not(.hidden)', { timeout: 60000 }); } catch (e) { console.log('TOAST:', await p.textContent('#toast')); console.log(await p.textContent('#logAll')); throw e; } await p.click('#mInfo [data-close]');
  await waitIdle(); await p.waitForTimeout(1500);
  console.log('Customers sau đồng bộ:', (await p.textContent('#dataGrid tbody tr[data-k="dbo.Customers"]')).replace(/\s+/g, ' '));
  console.log('Bảng còn khác:', await p.$$eval('#dataGrid tbody tr[data-k]', r => r.map(x => x.dataset.k + ': ' + x.textContent.replace(/\s+/g,' '))));
  console.log('errors:', errs);
  await b.close();
})();
