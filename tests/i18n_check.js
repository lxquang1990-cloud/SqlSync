// Mọi thông điệp thu được từ server (COLLECT=file) phải có bản dịch. Dùng: node i18n_check.js <file>
const { chromium } = require('playwright'); const fs = require('fs');
(async () => {
  const l = [...new Set(fs.readFileSync(process.argv[2], 'utf8').trim().split('\n').map(x => JSON.parse(x).replace(/^\[[\d:]+\] /, '')))];
  const b = await chromium.launch(); const p = await b.newPage(); await p.goto('http://localhost:5080/?lang=en'); await p.waitForTimeout(500);
  const miss = await p.evaluate(l => { I18N.miss.clear(); l.forEach(x => I18N.t(x)); return [...I18N.miss]; }, l);
  // dữ liệu mẫu tiếng Việt trong thông điệp lỗi của SQL Server không tính
  console.log(miss.slice(0, 60).join('\n---\n')); console.log(`I18N: ${l.length} thông điệp, thiếu ${miss.length}`); await b.close(); process.exit(miss.length ? 1 : 0);
})();
