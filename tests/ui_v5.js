// Môi trường được bảo vệ, quy tắc cột, lịch sử + hoàn tác, giao diện tiếng Anh. Cần: reset.sh
const { chromium } = require('playwright'); const { execSync } = require('child_process');
const sql = q => execSync(`docker exec sql14332 /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P 'Str0ng!Pass' -C -b -I -d SalesTgt -h -1 -Q "SET NOCOUNT ON; ${q}"`).toString().trim();
let bad = 0; const ok = (n, c, x = '') => { console.log(c ? '✔' : '✘', n, c ? '' : x); if (!c) bad++; };
const shot = process.env.SHOTS;
(async () => {
  const b = await chromium.launch(); const p = await b.newPage({ viewport: { width: 1360, height: 900 } }); p.setDefaultTimeout(30000);
  const errs = []; p.on('pageerror', e => errs.push(e.message));
  const idle = async () => { await p.waitForTimeout(250); await p.waitForFunction(() => document.querySelector('#mProgress').classList.contains('hidden'), null, { timeout: 90000 }); await p.waitForTimeout(300); };
  const text = s => p.textContent(s).then(x => x.replace(/\s+/g, ' ').trim()); const snap = n => shot && p.screenshot({ path: `${shot}/${n}.png` });
  const conn = async () => { for (const [s, port, db] of [['src', 14331, 'SalesSrc'], ['tgt', 14332, 'SalesTgt']]) for (const [f, v] of [['server', 'localhost,' + port], ['user', 'sa'], ['password', 'Str0ng!Pass'], ['database', db]]) await p.fill(`#conn-${s} [data-f=${f}]`, v); };
  // không còn chữ tiếng Việt nào trên màn hình, trừ dữ liệu
  const vi = async n => { const l = await p.evaluate(() => { const VI = /[ăâđêôơưàảãáạằẳẵắặầẩẫấậèẻẽéẹềểễếệìỉĩíịòỏõóọồổỗốộờởỡớợùủũúụừửữứựỳỷỹýỵ]/i, out = [];
      const w = document.createTreeWalker(document.body, NodeFilter.SHOW_ELEMENT); while (w.nextNode()) { const e = w.currentNode; if (e.closest('.nm,pre,code,.diff,script,style,#rowGrid tbody,.dblist')) continue;
        for (const c of e.childNodes) if (c.nodeType === 3 && VI.test(c.data)) out.push(c.data.trim()); for (const a of ['title', 'placeholder']) if (VI.test(e.getAttribute(a) || '')) out.push(a + ':' + e.getAttribute(a)); } return [...new Set(out)]; });
    ok('EN: ' + n, !l.length, l.slice(0, 8)); };
  await p.goto('http://localhost:5080'); await p.evaluate(() => localStorage.clear()); await p.evaluate(() => fetch('/api/environments', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: '[]' })); await p.reload();
  await p.click('#btnLang'); await p.waitForFunction(() => document.querySelector('#btnSchemaCompare').textContent.includes('Compare schema')); ok('Chuyển sang tiếng Anh', await text('#btnLang') === 'VI');
  await p.click('[data-toggle=pnlOptions]'); await p.click('[data-toggle=pnlFilter]'); await vi('tùy chọn, bộ lọc'); await p.click('[data-toggle=pnlOptions]'); await p.click('[data-toggle=pnlFilter]');
  await conn(); await p.click('#conn-tgt [data-act=test]'); await p.waitForSelector('#conn-tgt .status.ok');
  // môi trường
  await p.click('#btnEnv'); await p.fill('#eGrid [data-e=name]', 'PRODUCTION'); await p.fill('#eGrid [data-e=server]', '*14332'); await vi('môi trường'); await snap('environments'); await p.click('#eSave');
  await p.waitForSelector('#conn-tgt .envtag:not(.hidden)'); ok('Nhãn môi trường trên Target', /PRODUCTION/.test(await text('#conn-tgt .envtag')) && await p.isHidden('#conn-src .envtag'));
  // cấu trúc
  await p.click('#btnSchemaCompare'); await idle(); await p.click('#schemaGrid tr[data-id="Table:dbo.Customers"]'); await p.click('#schemaDetail [data-v=sum]'); await vi('kết quả cấu trúc');
  await p.click('#schemaDetail [data-v=sql]'); await p.click('#btnSchemaDeploy'); await idle(); await p.click('#mDeploy .step[data-step="2"]'); await vi('cảnh báo'); await snap('review-en'); await p.click('#mDeploy .step[data-step="1"]'); await vi('danh sách đối tượng');
  await p.click('#wDeploy'); await vi('xác nhận'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk'); await p.waitForSelector('#mPrompt:not(.hidden)'); ok('Hỏi tên môi trường', /PRODUCTION/.test(await text('#prText'))); await vi('hỏi tên môi trường');
  await p.fill('#prInput', 'sai'); await p.click('#prOk'); await p.waitForFunction(() => /match/.test(document.querySelector('#prHint').textContent) && !document.querySelector('#mPrompt').classList.contains('hidden')); ok('Gõ sai: hỏi lại', true);
  await p.fill('#prInput', 'production'); await p.click('#prOk'); await p.waitForSelector('#mInfo:not(.hidden)'); await vi('triển khai xong'); await p.click('#mInfo [data-close]'); await idle(); ok('Gõ đúng: triển khai', await text('#schemaSummary .s-diff b') === '0');
  // dữ liệu + quy tắc cột
  await p.click('.tab[data-tab=data]'); await p.click('[data-toggle=pnlRules]'); await p.fill('#dRules', 'dbo.Customers.Email = email\ndbo.Customers.Name = ignore'); ok('Đếm quy tắc', await text('#ruleCount') === '2'); await vi('quy tắc cột'); await snap('rules');
  await p.click('#btnDataCompare'); await idle(); await p.click('#dataGrid tr[data-k="dbo.Customers"]'); await p.waitForSelector('#rowGrid tr[data-id]'); await vi('kết quả dữ liệu');
  ok('Email được che ngay trên màn hình', /@example\.com/.test(await text('#rowGrid')), await text('#rowGrid')); await p.click('#dataGrid tr[data-k="dbo.Logs"]'); await p.waitForTimeout(400); await vi('bảng không khóa');
  await p.click('#btnDataSync'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk'); await p.waitForSelector('#mPrompt:not(.hidden)'); await p.fill('#prInput', 'PRODUCTION'); await p.click('#prOk'); await p.waitForSelector('#mInfo:not(.hidden)'); await p.click('#mInfo [data-close]'); await idle();
  ok('Đồng bộ với dữ liệu đã che', +sql("SELECT COUNT(*) FROM dbo.Customers WHERE Email LIKE '%@example.com'") > 0);
  await p.reload(); await p.waitForFunction(() => document.querySelector('#btnDataCompare').textContent.includes('Compare data')); ok('F5: giữ quy tắc cột', await text('#ruleCount') === '2');
  // bảng, nhật ký
  await p.fill('#conn-src [data-f=password]', 'Str0ng!Pass'); await p.fill('#conn-tgt [data-f=password]', 'Str0ng!Pass'); await p.click('.tab[data-tab=schema]'); await p.click('#tab-schema [data-pick-tables]'); await p.waitForSelector('#tGrid tr[data-k]'); await vi('chọn bảng'); await p.click('#mTables [data-close]');
  // lịch sử
  await p.click('.tab[data-tab=history]'); await p.waitForSelector('#hGrid tr[data-h]'); await vi('lịch sử'); await snap('history-en');
  const n = await p.$$eval('#hGrid tr[data-h]', r => r.length); const before = sql('SELECT COUNT(*) FROM dbo.Customers');
  await p.click('#hGrid tr[data-h] [data-rb] >> nth=0'); await vi('xác nhận hoàn tác'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk'); await p.waitForSelector('#mPrompt:not(.hidden)'); await p.fill('#prInput', 'PRODUCTION'); await p.click('#prOk'); await idle();
  await p.waitForFunction(n => document.querySelectorAll('#hGrid tr[data-h]').length > n, n); ok('Hoàn tác dữ liệu', sql("SELECT COUNT(*) FROM dbo.Customers WHERE Email LIKE '%@example.com'") === '0' && sql('SELECT COUNT(*) FROM dbo.Customers') !== before);
  ok('Đánh dấu đã hoàn tác', /Undone/.test(await text('#hGrid')));
  // chỉ xem
  await p.click('#btnEnv'); await p.selectOption('#eGrid [data-e=mode]', 'readonly'); await p.click('#eSave'); await p.waitForSelector('#conn-tgt .envtag.readonly');
  await p.click('.tab[data-tab=data]'); await p.click('#btnDataCompare'); await idle(); await p.click('#btnDataSync'); await p.fill('#cInput', 'SalesTgt'); await p.click('#cOk'); await p.waitForFunction(() => /read-only/.test(document.querySelector('#toast').textContent)); ok('Chỉ xem: bị chặn, có thông báo', true); await vi('thông báo chặn');
  await p.click('.tab[data-tab=log]'); ok('EN: nhật ký', !/[ăđơưạảấầẩẫậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ]/i.test((await p.textContent('#logAll')).replace(/N'.*?'/g, '')), (await p.textContent('#logAll')).split('\n').filter(l => /[ăđơưạảấầậếềệọốồộớờợụủứừựỳ]/i.test(l)).slice(0, 5));
  const miss = await p.evaluate(() => [...I18N.miss]); ok('EN: không thiếu bản dịch', !miss.length, miss);
  await p.evaluate(() => fetch('/api/environments', { method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: '[]' }));
  await p.click('#btnLang'); await p.waitForFunction(() => document.querySelector('#btnSchemaCompare').textContent.includes('So sánh cấu trúc')); ok('Quay lại tiếng Việt', true);
  await p.click('.tab[data-tab=history]'); await p.waitForSelector('#hGrid tr[data-h]'); await snap('history-vi');
  console.log('errors:', errs, 'bad:', bad); await b.close(); process.exit(bad || errs.length ? 1 : 0);
})();
