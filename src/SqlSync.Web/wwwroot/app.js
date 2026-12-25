'use strict';
/* SqlSync – UI (Schema Compare / Data Compare, kiểu Redgate SQL Compare) */
const $ = (s, el = document) => el.querySelector(s);
const $$ = (s, el = document) => [...el.querySelectorAll(s)];
const esc = s => s == null ? '' : String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const fmt = n => n == null ? '' : Number(n).toLocaleString(LOCALE);
const store = {
  get(k) { try { return JSON.parse(localStorage.getItem('sqlsync.' + k)); } catch { return null; } },
  set(k, v) { try { localStorage.setItem('sqlsync.' + k, JSON.stringify(v)); } catch { } }
};
const lines = s => (s || '').split(/\r?\n/).map(x => x.trim()).filter(Boolean);

async function api(path, body, method) {
  const opt = body === undefined ? { method: method || 'GET' } : { method: method || 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) };
  const res = await fetch(path, opt);
  let data = null;
  try { data = await res.json(); } catch { }
  if (!res.ok) throw new Error((data && (data.error || data.title)) || ('HTTP ' + res.status));
  return data;
}
function toast(msg, err = false) {
  const t = $('#toast');
  t.textContent = msg; t.className = 'toast' + (err ? ' err' : '');
  clearTimeout(toast._t); toast._t = setTimeout(() => t.classList.add('hidden'), err ? 8000 : 3500);
}
/** Dịch một dòng log, giữ nguyên giờ ở đầu dòng. */
const tl = l => l.replace(/^(\[[\d:]+\] )?(\s*)([\s\S]*)$/, (_, a, b, c) => (a || '') + b + I18N.t(c));
function logAll(ls) {
  if (!ls.length) return;
  const el = $('#logAll'); el.textContent += ls.map(tl).join('\n') + '\n'; el.scrollTop = el.scrollHeight;
}

/* ===================================================== NGUỒN (DB / SNAPSHOT / SCRIPTS) */
const SIDES = { source: $('#conn-src'), target: $('#conn-tgt') };
const FIELDS = ['server', 'auth', 'database', 'user', 'password', 'encrypt', 'trustServerCertificate', 'remember', 'connectionString'];
const sideName = s => s === 'source' ? 'Source' : 'Target';

function initConn(side) {
  const card = SIDES[side], body = $('.conn-body', card);
  body.appendChild($('#tplConn').content.cloneNode(true));
  initDbList(side, body);
  $$('.seg button', body).forEach(b => b.addEventListener('click', () => { setKind(side, b.dataset.k); saveConns(); }));
  $('[data-f=auth]', body).addEventListener('change', () => applyAuth(side));
  $('[data-act=cs]', body).addEventListener('click', e => { e.preventDefault(); $('.cs', body).classList.toggle('hidden'); });
  $('[data-act=test]', body).addEventListener('click', () => testConn(side));
  $('[data-act=dbs]', body).addEventListener('click', e => { e.preventDefault(); loadDbs(side); });
  $('[data-act=snaps]', body).addEventListener('click', async e => {
    e.preventDefault(); const btn = e.currentTarget;
    const n = await busy(btn, () => loadSnapshots(true)); if (n != null) toast(`Đã tải lại: ${n} snapshot`);
  });
  // danh sách và ô đường dẫn loại trừ nhau, nếu không đường dẫn cũ sẽ luôn được ưu tiên
  $('[data-f=snapList]', body).addEventListener('change', e => { if (e.target.value) $('[data-f=snapPath]', body).value = ''; });
  $('[data-f=snapPath]', body).addEventListener('input', e => { if (e.target.value.trim()) $('[data-f=snapList]', body).value = ''; });
  $('[data-act=snapshot]', body).addEventListener('click', () => takeSnapshot(side));
  $('[data-act=export]', body).addEventListener('click', () => exportScripts(side));
  body.addEventListener('change', () => saveConns());
  const saved = store.get('side.' + side) || {};
  setSpec(side, saved);
}
function kindOf(side) { return SIDES[side].dataset.kind || 'db'; }
function setKind(side, k) {
  const card = SIDES[side]; card.dataset.kind = k;
  $$('.seg button', card).forEach(b => b.classList.toggle('on', b.dataset.k === k));
  $$('[data-kind]', card).forEach(el => el.classList.toggle('khide', !el.dataset.kind.split(' ').includes(k)));
  $('[data-act=snapshot]', card).classList.toggle('hidden', k === 'snapshot');
  $('[data-act=export]', card).classList.toggle('hidden', k === 'scripts');
  $('[data-act=test]', card).classList.toggle('hidden', k === 'snapshot');
  updateDirLabel();
}
function getConn(side) {
  const c = {};
  for (const f of FIELDS) {
    const el = $(`[data-f=${f}]`, SIDES[side]);
    if (el) c[f] = el.type === 'checkbox' ? el.checked : el.value.trim();
  }
  if ($('.cs', SIDES[side]).classList.contains('hidden')) c.connectionString = '';
  if (kindOf(side) === 'scripts') c.database = '';
  return c;
}
function getSpec(side) {
  const k = kindOf(side), card = SIDES[side];
  const spec = { kind: k, conn: getConn(side), path: null };
  if (k === 'snapshot') spec.path = $('[data-f=snapPath]', card).value.trim() || $('[data-f=snapList]', card).value;
  if (k === 'scripts') spec.path = $('[data-f=folder]', card).value.trim();
  return spec;
}
function setSpec(side, spec) {
  const card = SIDES[side];
  const c = spec.conn || spec; // tương thích bản cũ
  for (const f of FIELDS) {
    const el = $(`[data-f=${f}]`, card);
    if (!el || c[f] === undefined || c[f] === null) continue;
    if (el.type === 'checkbox') el.checked = !!c[f]; else el.value = c[f];
  }
  $('.cs', card).classList.toggle('hidden', !c.connectionString);
  const k = spec.kind || 'db';
  if (k === 'snapshot' && spec.path) {
    const sel = $('[data-f=snapList]', card);
    const listed = [...sel.options].some(o => o.value === spec.path);
    sel.value = listed ? spec.path : ''; $('[data-f=snapPath]', card).value = listed ? '' : spec.path;
  }
  if (k === 'scripts') $('[data-f=folder]', card).value = spec.path || '';
  setKind(side, k); applyAuth(side);
}
function applyAuth(side) {
  const a = $('[data-f=auth]', SIDES[side]).value;
  $$('[data-auth]', SIDES[side]).forEach(el => el.classList.toggle('hidden', !el.dataset.auth.split(' ').includes(a)));
}
function saveConns() {
  for (const side of ['source', 'target']) {
    const s = getSpec(side);
    if (!s.conn.remember) {   // không lưu mật khẩu vào trình duyệt, kể cả khi nằm trong connection string
      s.conn.password = '';
      s.conn.connectionString = (s.conn.connectionString || '').replace(/\b(password|pwd)\s*=\s*("[^"]*"|'[^']*'|[^;]*);?/gi, '');
    }
    store.set('side.' + side, s);
  }
  updateDirLabel(); updateEnvTags();
}
function specLabel(s) {
  if (s.kind === 'snapshot') return '📸 ' + (s.path || '?').split(/[\\/]/).pop();
  if (s.kind === 'scripts') return '📁 ' + (s.path || '?');
  return s.conn.connectionString ? 'connection string' : `${s.conn.server || '?'} / ${s.conn.database || '?'}`;
}
function updateDirLabel() { try { document.title = `SqlSync – ${specLabel(getSpec('source'))} → ${specLabel(getSpec('target'))}`; } catch { } }
function connStatus(side, text, cls = '') {
  const s = $('[data-f=status]', SIDES[side]); s.textContent = text; s.className = 'status ' + cls; s.title = text;
}
function validSpec(side) {
  const s = getSpec(side);
  if (s.kind === 'db' && !s.conn.connectionString && (!s.conn.server || !s.conn.database)) { toast(`Thiếu Server / Database của ${sideName(side)}`, true); return null; }
  if (s.kind !== 'db' && !s.path) { toast(`Chưa chọn ${s.kind === 'snapshot' ? 'file snapshot' : 'thư mục script'} cho ${sideName(side)}`, true); return null; }
  return s;
}
async function testConn(side) {
  connStatus(side, 'Đang kết nối…');
  try {
    const c = getConn(side);
    const r = await api('/api/conn/test', kindOf(side) === 'scripts' ? { ...c, database: 'master' } : c);
    if (r.ok) connStatus(side, `✓ ${r.server} / ${r.database} · SQL ${r.version} · ${r.collation || ''}`, 'ok');
    else connStatus(side, '✗ ' + r.error, 'err');
  } catch (e) { connStatus(side, '✗ ' + e.message, 'err'); }
}
/** Chạy fn trong lúc nút hiện trạng thái đang tải; bỏ qua nếu đang chạy. */
async function busy(btn, fn) {
  if (btn.disabled) return null;
  btn.disabled = true; btn.classList.add('spin');
  try { return await fn(); } finally { btn.disabled = false; btn.classList.remove('spin'); }
}
/* Danh sách database tự vẽ: <datalist> của trình duyệt chỉ hiện mục khớp với giá trị đang có trong ô,
   nên khi ô đã có tên database thì tải lại danh sách trông như không có tác dụng. */
const DBL = { source: { all: [], at: -1 }, target: { all: [], at: -1 } };
function initDbList(side, body) {
  const inp = $('[data-f=database]', body), box = document.createElement('div');
  box.className = 'dblist hidden'; box.setAttribute('role', 'listbox'); box.id = 'dblist-' + side;
  inp.parentElement.appendChild(box);
  inp.setAttribute('role', 'combobox'); inp.setAttribute('aria-controls', box.id); inp.setAttribute('aria-expanded', 'false'); inp.autocomplete = 'off';
  inp.addEventListener('input', () => { if (DBL[side].all.length) showDbs(side, inp.value); });
  inp.addEventListener('keydown', e => {
    const open = !box.classList.contains('hidden'), items = $$('[role=option]', box);
    if (e.key === 'ArrowDown' && !open && DBL[side].all.length) { e.preventDefault(); showDbs(side, ''); }
    else if (open && items.length && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
      e.preventDefault();
      const n = items.length; DBL[side].at = e.key === 'ArrowDown' ? (DBL[side].at + 1) % n : (DBL[side].at - 1 + n) % n;
      items.forEach((x, i) => x.classList.toggle('on', i === DBL[side].at)); items[DBL[side].at].scrollIntoView({ block: 'nearest' });
    }
    else if (open && e.key === 'Enter' && items[DBL[side].at]) { e.preventDefault(); pickDb(side, items[DBL[side].at].textContent); }
    else if (open && e.key === 'Escape') { e.stopPropagation(); hideDbs(side); }
  });
  inp.addEventListener('blur', () => hideDbs(side));
  box.addEventListener('mousedown', e => e.preventDefault());   // giữ focus để ô không blur trước khi click
  box.addEventListener('click', e => { e.preventDefault(); const o = e.target.closest('[role=option]'); if (o) pickDb(side, o.textContent); });
}
function showDbs(side, q) {
  const inp = $('[data-f=database]', SIDES[side]), box = $('.dblist', SIDES[side]), f = q.trim().toLowerCase();
  const list = DBL[side].all.filter(d => d.toLowerCase().includes(f)); DBL[side].at = -1;
  box.innerHTML = list.map(d => `<div role="option" class="${d === inp.value ? 'cur' : ''}" aria-selected="${d === inp.value}">${esc(d)}</div>`).join('')
    || '<div class="none">Không có database phù hợp</div>';
  box.classList.remove('hidden'); inp.setAttribute('aria-expanded', 'true');
}
function hideDbs(side) { $('.dblist', SIDES[side]).classList.add('hidden'); $('[data-f=database]', SIDES[side]).setAttribute('aria-expanded', 'false'); }
function pickDb(side, name) { $('[data-f=database]', SIDES[side]).value = name; hideDbs(side); saveConns(); }
async function loadDbs(side) {
  connStatus(side, 'Đang tải danh sách database…');
  try {
    const r = await busy($('[data-act=dbs]', SIDES[side]), () => api('/api/conn/databases', getConn(side)));
    if (!r) return;
    if (!r.ok) { connStatus(side, '✗ ' + r.error, 'err'); return; }
    DBL[side].all = r.databases;
    connStatus(side, `✓ ${r.databases.length} database`, 'ok');
    $('[data-f=database]', SIDES[side]).focus(); showDbs(side, '');
  } catch (e) { connStatus(side, '✗ ' + e.message, 'err'); }
}
async function loadSnapshots(report) {
  try {
    const list = await api('/api/snapshots');
    for (const side of ['source', 'target']) {
      const sel = $('[data-f=snapList]', SIDES[side]), cur = sel.value || (store.get('side.' + side) || {}).path;
      sel.innerHTML = '<option value="">— chọn snapshot đã lưu —</option>' + list.map(s =>
        `<option value="${esc(s.path)}">${esc(s.name)} · ${new Date(s.date).toLocaleString(LOCALE)}</option>`).join('');
      if (cur && list.some(s => s.path === cur) && !$('[data-f=snapPath]', SIDES[side]).value.trim()) sel.value = cur;
    }
    return list.length;
  } catch (e) { if (report) toast('Không tải được danh sách snapshot: ' + e.message, true); return null; }
}
async function takeSnapshot(side) {
  const s = validSpec(side); if (!s) return;
  try {
    const r = await runJob('Lưu snapshot ' + sideName(side), api('/api/snapshot', { source: s }));
    toast(`✓ Đã lưu snapshot ${r.name} (${r.tables} bảng, ${r.modules} module)`);
    await loadSnapshots();
  } catch (e) { toast('Lỗi: ' + e.message, true); }
}
async function exportScripts(side) {
  const s = validSpec(side); if (!s) return;
  const r0 = await prompt2('Xuất ra thư mục script', 'Mỗi object được ghi thành 1 file .sql (Tables/, Views/, Stored Procedures/…), dùng để đưa vào Git hoặc làm Source/Target dạng "Thư mục script".',
    store.get('lastExport') || '', 'Xóa các file .sql cũ trong thư mục trước khi xuất');
  if (!r0) return;
  store.set('lastExport', r0.value);
  try {
    const r = await runJob('Xuất thư mục script', api('/api/scripts/export', { source: s, folder: r0.value, clean: r0.checked }));
    toast(`✓ Đã xuất ${r.count} object ra ${r.folder}`);
  } catch (e) { toast('Lỗi: ' + e.message, true); }
}
$('#btnSwap').addEventListener('click', () => {
  const s = getSpec('source'), t = getSpec('target');
  setSpec('source', t); setSpec('target', s);
  saveConns(); resetResults(); toast('Đã đảo chiều Source ↔ Target');
});

/* ===================================================== TABS & PANELS */
$$('.tab').forEach(b => b.addEventListener('click', () => {
  $$('.tab').forEach(x => x.classList.toggle('active', x === b));
  $$('.panel').forEach(p => p.classList.toggle('hidden', p.id !== 'tab-' + b.dataset.tab));
}));
$$('[data-toggle]').forEach(b => b.addEventListener('click', () => $('#' + b.dataset.toggle).classList.toggle('hidden')));

/* ===================================================== JOB / MODALS */
let currentJob = null;
async function runJob(title, startPromise) {
  const m = $('#mProgress');
  $('#pTitle').textContent = title; $('#pBar').style.width = '0%'; $('#pMsg').textContent = ''; $('#pLog').textContent = '';
  m.classList.remove('hidden');
  try {
    const { jobId } = await startPromise;
    currentJob = jobId;
    let n = 0;
    while (true) {
      const j = await api(`/api/jobs/${jobId}?log=${n}`);
      n = j.logCount;
      if (j.log.length) { $('#pLog').textContent += j.log.map(tl).join('\n') + '\n'; $('#pLog').scrollTop = 1e9; logAll(j.log); }
      $('#pBar').style.width = Math.round((j.progress || 0) * 100) + '%';
      $('#pMsg').textContent = j.message || '';
      if (j.status === 'done') return j.result;
      if (j.status === 'error') throw Object.assign(new Error(j.error), { code: j.errorCode, data: j.errorData });
      if (j.status === 'cancelled') throw new Error('Đã hủy');
      await new Promise(r => setTimeout(r, 400));
    }
  } finally { m.classList.add('hidden'); currentJob = null; }
}
$('#pCancel').addEventListener('click', () => { if (currentJob) api(`/api/jobs/${currentJob}/cancel`, {}); });
$$('[data-close]').forEach(b => b.addEventListener('click', () => b.closest('.modal').classList.add('hidden')));
document.addEventListener('keydown', e => { if (e.key === 'Escape') $$('.modal:not(#mProgress)').forEach(m => m.classList.add('hidden')); });

function confirmTarget(text, word) {
  return new Promise(resolve => {
    const m = $('#mConfirm');
    $('#cText').innerHTML = text; $('#cDb').textContent = word; $('#cInput').value = ''; $('#cOk').disabled = true;
    m.classList.remove('hidden'); $('#cInput').focus();
    $('#cInput').oninput = () => $('#cOk').disabled = $('#cInput').value.trim().toLowerCase() !== String(word).toLowerCase();
    $('#cOk').onclick = () => { m.classList.add('hidden'); resolve(true); };
    $$('[data-close]', m).forEach(b => b.onclick = () => { m.classList.add('hidden'); resolve(false); });
  });
}
/** Chạy thao tác ghi. start(force, ack) gửi yêu cầu. Hỏi thêm khi Target đã thay đổi hoặc thuộc môi trường được bảo vệ. */
async function runWrite(title, start, recompare) {
  let force = false, ack = null;
  while (true) {
    try { return await runJob(title, start(force, ack)); }
    catch (e) {
      if (e.code === 'confirm') {
        const r = await prompt2('Môi trường được bảo vệ', e.message, '', null, ack != null ? 'Tên chưa đúng, hãy gõ lại.' : `Gõ ${e.data.name} để tiếp tục.`);
        if (!r) return null;
        ack = r.value; continue;
      }
      if (e.code !== 'drift') throw e;
      const m = $('#mDrift');
      $('#dfText').textContent = e.message;
      $('#dfList').innerHTML = (e.data || []).map(x => `<tr><td class="nm">${esc(x.table)}</td><td>${esc(x.before)}</td><td>${esc(x.now)}</td></tr>`).join('');
      m.classList.remove('hidden');
      const act = await new Promise(res => {
        $('#dfRe').onclick = () => res('re'); $('#dfForce').onclick = () => res('force');
        $$('[data-close]', m).forEach(b => b.onclick = () => res(null));
      });
      m.classList.add('hidden');
      if (act === 'force') { force = true; continue; }
      if (act === 're') await recompare();
      return null;
    }
  }
}
function prompt2(title, text, value, chkLabel, hint) {
  return new Promise(resolve => {
    const m = $('#mPrompt');
    $('#prTitle').textContent = title; $('#prText').textContent = text || ''; $('#prHint').textContent = hint || ''; $('#prInput').value = value || '';
    $('#prChkWrap').classList.toggle('hidden', !chkLabel); $('#prChkLbl').textContent = chkLabel || ''; $('#prChk').checked = false;
    m.classList.remove('hidden'); $('#prInput').focus();
    const ok = () => { const v = $('#prInput').value.trim(); if (!v) return; m.classList.add('hidden'); resolve({ value: v, checked: $('#prChk').checked }); };
    $('#prOk').onclick = ok; $('#prInput').onkeydown = e => { if (e.key === 'Enter') ok(); };
    $$('[data-close]', m).forEach(b => b.onclick = () => { m.classList.add('hidden'); resolve(null); });
  });
}

/* ===================================================== SQL HIGHLIGHT / DIFF */
const KW = 'ADD|ALTER|AND|AS|BEGIN|BY|CASCADE|CHECK|CLUSTERED|COLLATE|COLUMN|CONSTRAINT|CREATE|DEFAULT|DELETE|DISABLE|DROP|ENABLE|END|EXEC|EXISTS|FOR|FOREIGN|FROM|FUNCTION|GO|IDENTITY|IDENTITY_INSERT|IF|INCLUDE|INDEX|INSERT|INTO|IS|KEY|NOCHECK|NONCLUSTERED|NOT|NULL|OFF|ON|OR|PRIMARY|PROCEDURE|REFERENCES|RESEED|RETURNS|ROWGUIDCOL|SCHEMA|SELECT|SEQUENCE|SET|SYNONYM|TABLE|TRIGGER|UNIQUE|UPDATE|USE|VALUES|VIEW|WHERE|WITH|JOIN|LEFT|INNER|GROUP|ORDER|RETURN|DECLARE';
const TOK = new RegExp(`(--[^\\n]*|/\\*[\\s\\S]*?\\*/)|(N?'(?:[^']|'')*')|\\b(${KW})\\b`, 'gi');
function highlight(sql) {
  if (!sql) return '';
  if (sql.length > 400000) return esc(sql);
  let out = '', last = 0, m; TOK.lastIndex = 0;
  while ((m = TOK.exec(sql))) {
    out += esc(sql.slice(last, m.index));
    out += m[1] ? `<span class="c">${esc(m[1])}</span>` : m[2] ? `<span class="s">${esc(m[2])}</span>` : `<span class="k">${esc(m[3])}</span>`;
    last = TOK.lastIndex;
  }
  return out + esc(sql.slice(last));
}
function lineDiff(a, b) {
  const A = a ? a.split('\n') : [], B = b ? b.split('\n') : [];
  const n = A.length, m = B.length;
  if (n * m > 6_000_000) { const rows = []; for (let i = 0; i < Math.max(n, m); i++) rows.push([A[i] ?? null, B[i] ?? null, A[i] === B[i] ? 'same' : 'chg']); return rows; }
  const dp = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1));
  for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--) dp[i][j] = A[i] === B[j] ? dp[i + 1][j + 1] + 1 : Math.max(dp[i + 1][j], dp[i][j + 1]);
  const rows = []; let i = 0, j = 0; const dels = [], adds = [];
  const flush = () => { const k = Math.max(dels.length, adds.length); for (let x = 0; x < k; x++) rows.push([dels[x] ?? null, adds[x] ?? null, dels[x] != null && adds[x] != null ? 'chg' : dels[x] != null ? 'del' : 'add']); dels.length = 0; adds.length = 0; };
  while (i < n || j < m) {
    if (i < n && j < m && A[i] === B[j]) { flush(); rows.push([A[i], B[j], 'same']); i++; j++; }
    else if (j < m && (i >= n || dp[i][j + 1] >= dp[i + 1][j])) { adds.push(B[j]); j++; }
    else { dels.push(A[i]); i++; }
  }
  flush(); return rows;
}
function renderDiff(sourceDdl, targetDdl, sLabel = 'SOURCE', tLabel = 'TARGET') {
  const rows = lineDiff(targetDdl || '', sourceDdl || '');
  let body = '', li = 0, ri = 0;
  const cell = (side, cls, no, text) => `<div class="ln ${side} ${cls}"><i>${no}</i><span>${esc(text ?? '')}</span></div>`;
  for (const [t, s, k] of rows) {   // mỗi dòng là 1 cặp ô trong grid nên 2 bên luôn thẳng hàng, kể cả khi dòng dài bị xuống dòng
    body += cell('l', k === 'same' ? '' : s == null ? 'pad' : k === 'chg' ? 'chg' : 'add', s == null ? '' : ++li, s);
    body += cell('r', k === 'same' ? '' : t == null ? 'pad' : k === 'chg' ? 'chg' : 'del', t == null ? '' : ++ri, t);
  }
  return `<div class="diff"><div class="hd l">${esc(sLabel)}</div><div class="hd">${esc(tLabel)}</div>${body}</div>`;
}

/* ===================================================== SCRIPT MODAL */
let scriptCtx = null;
function showScript(title, r, ctx) {
  scriptCtx = { ...ctx, file: r.file };
  $('#sTitle').textContent = title;
  $('#sInfo').textContent = `${r.file} · ${(r.size / 1024).toFixed(1)} KB`;
  $('#sCode').innerHTML = highlight(r.preview);
  $('#sDownload').href = '/api/files/' + encodeURIComponent(r.file); $('#sDownload').setAttribute('download', r.file);
  $('#sRun').classList.toggle('hidden', !ctx.canRun);
  $('#mScript').classList.remove('hidden');
}
$('#sCopy').addEventListener('click', async () => {
  try { await navigator.clipboard.writeText(await (await fetch('/api/files/' + encodeURIComponent(scriptCtx.file))).text()); toast('Đã copy script'); }
  catch (e) { toast('Không copy được: ' + e.message, true); }
});
$('#sRun').addEventListener('click', async () => {
  if (!scriptCtx) return;
  if (!await confirmTarget(`Script <b>${esc(scriptCtx.file)}</b> sẽ được thực thi trên <b>Target ${esc(scriptCtx.targetLabel)}</b>.`, scriptCtx.targetDb)) return;
  $('#mScript').classList.add('hidden');
  try {
    const ctx = scriptCtx, tx = $('#sTx').checked;
    if (!await runWrite('Thực thi script trên Target', (force, ack) => api('/api/execute', { file: ctx.file, compareId: ctx.compareId, useTransaction: tx, force, ack }), ctx.after)) return;
    toast('✓ Thực thi thành công – đang so sánh lại'); await scriptCtx.after?.();
  } catch (e) { toast('Thực thi lỗi: ' + e.message, true); }
});

/* ===================================================== SCHEMA COMPARE */
const ST_LABEL = { Different: 'Khác nhau', OnlyInSource: 'Chỉ có ở Source', OnlyInTarget: 'Chỉ có ở Target', Identical: 'Giống nhau' };
const ST_ARROW = { Different: '≠', OnlyInSource: '→', OnlyInTarget: '←', Identical: '=' };
const ST_ACTION = { Identical: '—', Different: 'Sửa (ALTER)', OnlyInSource: 'Tạo (CREATE)', OnlyInTarget: 'Xóa (DROP)' };
const TYPES = ['Table', 'View', 'Procedure', 'Function', 'Trigger', 'DdlTrigger', 'Sequence', 'Synonym', 'UserType', 'Schema', 'User', 'Role', 'Permission'];
const OPTS = ['IgnoreCollation', 'IgnoreWhitespace', 'IgnoreCase', 'IgnoreComments', 'IgnoreColumnOrder', 'IgnoreIdentitySeed', 'IgnoreConstraintNames', 'IgnoreTriggerState',
  'IgnoreIndexes', 'IgnoreForeignKeys', 'IgnoreChecks', 'IncludeDependencies', 'NoCheckNewConstraints', 'RefreshViews',
  'IgnoreStorage', 'DetectRenames', 'CompareUserTypes', 'CompareExtendedProperties', 'ComparePermissions', 'CompareUsersRoles', 'PreservePermissions', 'GenerateRollback'];
const DEFAULT_ON = ['IgnoreWhitespace', 'IgnoreColumnOrder', 'IgnoreIdentitySeed', 'IncludeDependencies', 'RefreshViews',
  'DetectRenames', 'CompareUserTypes', 'CompareExtendedProperties', 'PreservePermissions', 'GenerateRollback'];
const lc = k => k[0].toLowerCase() + k.slice(1);
/* ---------- Chọn bảng để so sánh (dùng chung cho cấu trúc & dữ liệu) ---------- */
const TS = { sel: new Set(), list: null, draft: null, q: '', schema: '', status: new Set(['Both', 'OnlyInSource', 'OnlyInTarget']) };
const TS_LABEL = { Both: 'Cả 2 bên', OnlyInSource: 'Chỉ Source', OnlyInTarget: 'Chỉ Target' };
function updateTableBadge() {
  $$('.tblsel').forEach(el => el.textContent = TS.sel.size ? `${TS.sel.size} bảng` + (TS.list ? `/${TS.list.length}` : '') : 'Tất cả');
}
async function loadTableList() {
  const source = validSpec('source'), target = validSpec('target');
  if (!source || !target) return false;
  $('#tHint').textContent = 'Đang tải danh sách bảng…';
  try {
    const r = await api('/api/tables', { source, target });
    if (!r.ok) { $('#tHint').textContent = 'Tải lại không thành công.'; toast('Không tải được danh sách bảng: ' + r.error, true); return false; }
    TS.list = r.tables;
    $('#tSchema').innerHTML = '<option value="">Tất cả schema</option>' + [...new Set(r.tables.map(t => t.schema))].sort().map(x => `<option>${esc(x)}</option>`).join('');
    $('#tSchema').value = TS.schema;
    // bỏ khỏi lựa chọn các bảng không còn tồn tại
    const keys = new Set(r.tables.map(t => t.key.toLowerCase()));
    TS.draft = new Set([...TS.draft].filter(k => keys.has(k.toLowerCase())));
    $('#tHint').textContent = '';
    return true;
  } catch (e) { $('#tHint').textContent = 'Tải lại không thành công.'; toast(e.message, true); return false; }
}
function tMatch(t) {
  const q = TS.q.trim().toLowerCase();
  let okQ = true;
  if (q) {
    if (q.includes('*') || q.includes('?')) {
      const rx = new RegExp('^' + q.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.') + '$', 'i');
      okQ = rx.test(t.key) || rx.test(t.name);
    } else okQ = t.key.toLowerCase().includes(q);
  }
  return okQ && (!TS.schema || t.schema === TS.schema) && TS.status.has(t.status)
    && (!$('#tHasRows').checked || (t.sourceRows || 0) + (t.targetRows || 0) > 0)
    && (!$('#tSelOnly').checked || TS.draft.has(t.key));
}
function renderTables() {
  const list = TS.list || [];
  const cnt = st => list.filter(t => t.status === st).length;
  $('#tStatus').innerHTML = Object.keys(TS_LABEL).map(st => `<button class="chip ${TS.status.has(st) ? 'on' : ''}" data-st="${st}">${TS_LABEL[st]} (${cnt(st)})</button>`).join('');
  $$('#tStatus .chip').forEach(c => c.onclick = () => { TS.status.has(c.dataset.st) ? TS.status.delete(c.dataset.st) : TS.status.add(c.dataset.st); renderTables(); });
  const rows = list.filter(tMatch);
  $('#tGrid tbody').innerHTML = rows.map(t => `<tr data-k="${esc(t.key)}">
      <td class="c"><input type="checkbox" ${TS.draft.has(t.key) ? 'checked' : ''}></td>
      <td class="nm">${esc(t.key)}</td>
      <td class="st-${t.status}">${TS_LABEL[t.status]}</td>
      <td class="r">${fmt(t.sourceRows)}</td><td class="r">${fmt(t.targetRows)}</td><td class="r">${t.columns}</td>
      <td>${t.hasKey ? '🔑' : '<span class="warn" title="Không có PK/Unique – so sánh dữ liệu toàn dòng">không</span>'}</td></tr>`).join('')
    || '<tr><td colspan="7" class="muted" style="text-align:center;padding:20px">Không có bảng phù hợp</td></tr>';
  $$('#tGrid tbody tr[data-k]').forEach(tr => tr.addEventListener('click', e => {
    const k = tr.dataset.k, cb = $('input', tr);
    if (e.target !== cb) cb.checked = !cb.checked;
    cb.checked ? TS.draft.add(k) : TS.draft.delete(k); updateTableInfo(rows);
  }));
  updateTableInfo(rows);
}
function updateTableInfo(rows) {
  const n = TS.draft.size, total = (TS.list || []).length;
  $('#tCount').textContent = `${total} bảng`;
  $('#tSelInfo').innerHTML = n ? `Đã chọn <b>${n}</b>/${total} bảng` : `<span class="muted">Chưa chọn bảng nào → so sánh <b>tất cả</b> ${total} bảng</span>`;
  $('#tHead').checked = rows.length > 0 && rows.every(t => TS.draft.has(t.key));
}
async function openTablePicker() {
  TS.draft = new Set(TS.sel);
  $('#mTables').classList.remove('hidden');
  if (!TS.list || TS.listFor !== JSON.stringify([getSpec('source'), getSpec('target')])) {
    $('#tGrid tbody').innerHTML = '<tr><td colspan="7" class="muted" style="text-align:center;padding:20px">Đang tải…</td></tr>';
    if (!await loadTableList()) { $('#mTables').classList.add('hidden'); return; }
    TS.listFor = JSON.stringify([getSpec('source'), getSpec('target')]);
  }
  renderTables(); $('#tSearch').focus();
}
$$('[data-pick-tables]').forEach(b => b.addEventListener('click', openTablePicker));
$('#tSearch').addEventListener('input', e => { TS.q = e.target.value; renderTables(); });
$('#tSchema').addEventListener('change', e => { TS.schema = e.target.value; renderTables(); });
$('#tHasRows').addEventListener('change', renderTables);
$('#tSelOnly').addEventListener('change', renderTables);
$('#tAll').addEventListener('click', () => { (TS.list || []).filter(tMatch).forEach(t => TS.draft.add(t.key)); renderTables(); });
$('#tNone').addEventListener('click', () => { (TS.list || []).filter(tMatch).forEach(t => TS.draft.delete(t.key)); renderTables(); });
$('#tInvert').addEventListener('click', () => { (TS.list || []).filter(tMatch).forEach(t => TS.draft.has(t.key) ? TS.draft.delete(t.key) : TS.draft.add(t.key)); renderTables(); });
$('#tHead').addEventListener('click', e => { (TS.list || []).filter(tMatch).forEach(t => e.target.checked ? TS.draft.add(t.key) : TS.draft.delete(t.key)); renderTables(); });
$('#tReload').addEventListener('click', async e => {
  if (!await busy(e.currentTarget, loadTableList)) return;
  TS.listFor = JSON.stringify([getSpec('source'), getSpec('target')]); renderTables(); updateTableBadge();
  $('#tHint').textContent = `Đã tải lại ${TS.list.length} bảng lúc ${new Date().toLocaleTimeString(LOCALE)}`;
});
$('#tClear').addEventListener('click', () => { TS.draft.clear(); renderTables(); });
$('#tApply').addEventListener('click', () => {
  TS.sel = new Set(TS.draft); $('#mTables').classList.add('hidden');
  updateTableBadge(); updateBadges();
  toast(TS.sel.size ? `Sẽ so sánh ${TS.sel.size} bảng đã chọn` : 'Sẽ so sánh tất cả bảng');
});
const S = { res: null, sel: new Set(), type: '', q: '', active: null, collapsed: new Set(['Identical']), view: 'sql' };

$('#fTypes').innerHTML = TYPES.map(t => `<label class="chk"><input type="checkbox" value="${t}" checked> ${t}</label>`).join('');
function getFilter() {
  const types = $$('#fTypes input').filter(x => x.checked).map(x => x.value);
  return {
    types: types.length === TYPES.length ? [] : types,
    includeSchemas: lines($('#fIncSchemas').value), excludeSchemas: lines($('#fExcSchemas').value),
    include: lines($('#fInclude').value), exclude: lines($('#fExclude').value),
    tables: [...TS.sel]
  };
}
function setFilter(f = {}) {
  $$('#fTypes input').forEach(x => x.checked = !f.types?.length || f.types.includes(x.value));
  $('#fIncSchemas').value = (f.includeSchemas || []).join('\n'); $('#fExcSchemas').value = (f.excludeSchemas || []).join('\n');
  $('#fInclude').value = (f.include || []).join('\n'); $('#fExclude').value = (f.exclude || []).join('\n');
  TS.sel = new Set(f.tables || []); updateTableBadge();
  updateBadges();
}
function schemaOptions() {
  const o = {}; for (const k of OPTS) o[lc(k)] = $('#o' + k).checked;
  o.backupBeforeDeploy = $('#oBackupBeforeDeploy').value;
  o.renameMap = lines($('#oRenameMap').value);
  o.filter = getFilter(); return o;
}
function setSchemaOptions(o = {}) {
  for (const k of OPTS) $('#o' + k).checked = o[lc(k)] ?? DEFAULT_ON.includes(k);
  $('#oBackupBeforeDeploy').value = o.backupBeforeDeploy || 'snapshot';
  $('#oRenameMap').value = (o.renameMap || []).join('\n');
  setFilter(o.filter); updateBadges();
}
function updateBadges() {
  const nOpt = OPTS.filter(k => $('#o' + k).checked !== DEFAULT_ON.includes(k)).length
    + ($('#oBackupBeforeDeploy').value !== 'snapshot' ? 1 : 0) + lines($('#oRenameMap').value).length;
  $('#optCount').textContent = nOpt || '';
  const f = getFilter();
  $('#filterCount').textContent = (f.types.length ? 1 : 0) + f.includeSchemas.length + f.excludeSchemas.length + f.include.length + f.exclude.length || '';
  store.set('schemaOptions', schemaOptions());
}
$('#pnlOptions').addEventListener('change', updateBadges);
$('#pnlOptions').addEventListener('input', updateBadges);
$('#btnOptDefault').addEventListener('click', () => { const f = getFilter(); setSchemaOptions({ filter: f }); toast('Đã khôi phục tùy chọn mặc định'); });
$('#pnlFilter').addEventListener('input', updateBadges);
$('#pnlFilter').addEventListener('change', updateBadges);

$('#btnSchemaCompare').addEventListener('click', compareSchema);
function setSchemaResult(r) {
  S.res = r; S.active = null;
  S.sel = new Set(r.items.filter(i => i.status !== 'Identical').map(i => i.id));
  const types = [...new Set(r.items.map(i => i.type))].sort();
  $('#schemaTypeFilter').innerHTML = '<option value="">Tất cả loại</option>' + types.map(t => `<option>${t}</option>`).join('');
  S.type = '';
  $('#schemaDetail').classList.add('hidden');
  $('#repHtml').href = `/api/schema/report/${r.compareId}?format=html&lang=${LANG}`;
  $('#repXlsx').href = `/api/schema/report/${r.compareId}?format=xlsx&lang=${LANG}`;
  $('#schemaReports').classList.remove('hidden');
  renderSchema();
}
async function compareSchema() {
  const source = validSpec('source'), target = validSpec('target');
  if (!source || !target) return;
  try {
    TS.listFor = null;   // cấu trúc / số dòng có thể đã đổi: lần mở sau tải lại danh sách bảng
    const r = await runJob('So sánh cấu trúc', api('/api/schema/compare', { source, target, options: schemaOptions() }));
    setSchemaResult(r);
  } catch (e) { toast('So sánh lỗi: ' + e.message, true); }
}

const nameOf = i => i.type === 'Schema' ? i.name : `${i.schema}.${i.name}`;
function visibleItems() {
  const q = S.q.toLowerCase();
  return S.res.items.filter(i => (!S.type || i.type === S.type) && (!q || nameOf(i).toLowerCase().includes(q)) && (i.status !== 'Identical' || $('#showIdentical').checked));
}
function renderSchema() {
  const r = S.res;
  $('#schemaResult').classList.toggle('hidden', !r); $('#schemaEmpty').classList.toggle('hidden', !!r);
  if (!r) return;
  const cnt = st => r.items.filter(i => i.status === st).length;
  $('#schemaSummary').innerHTML = `
    <div class="stat"><span>Source</span><div class="nm">${esc(r.source.label)}</div><span>SQL ${esc(r.source.version || '')} · ${esc(r.source.collation || '')}</span></div>
    <div class="stat"><span>Target</span><div class="nm">${esc(r.target.label)}</div><span>SQL ${esc(r.target.version || '')} · ${esc(r.target.collation || '')}</span></div>
    <div class="stat s-diff"><b>${cnt('Different')}</b><span>Khác nhau</span></div>
    <div class="stat s-add"><b>${cnt('OnlyInSource')}</b><span>Chỉ ở Source</span></div>
    <div class="stat s-del"><b>${cnt('OnlyInTarget')}</b><span>Chỉ ở Target</span></div>
    <div class="stat s-same"><b>${cnt('Identical')}</b><span>Giống nhau</span></div>`;
  const nt = r.notices || [], box = $('#schemaNotices');
  box.classList.toggle('hidden', !nt.length);
  $('summary', box).textContent = `⚠ ${nt.length} điểm không được so sánh hoặc cần biết`;
  $('ul', box).innerHTML = nt.map(n => `<li><span class="nm">${esc(n.object)}</span> <span class="muted">(${n.side === 'Both' ? 'cả hai bên' : n.side})</span> <span>${esc(n.message)}</span></li>`).join('');
  const items = visibleItems();
  let html = '';
  for (const st of ['Different', 'OnlyInSource', 'OnlyInTarget', 'Identical']) {
    const g = items.filter(i => i.status === st);
    if (!g.length) continue;
    const col = S.collapsed.has(st);
    const selectable = st !== 'Identical';
    const allSel = selectable && g.every(i => S.sel.has(i.id));
    html += `<tr class="grp" data-g="${st}"><td class="c">${selectable ? `<input type="checkbox" data-gsel="${st}" ${allSel ? 'checked' : ''}>` : ''}</td>
      <td colspan="6"><span class="tw">${col ? '▸' : '▾'}</span> <span class="badge b-${st}">${ST_LABEL[st]}</span> <span class="muted">${g.length} đối tượng</span></td></tr>`;
    if (col) continue;
    html += g.map(i => `
      <tr data-id="${esc(i.id)}" class="${S.active === i.id ? 'sel' : ''}">
        <td class="c">${selectable ? `<input type="checkbox" ${S.sel.has(i.id) ? 'checked' : ''}>` : ''}</td>
        <td>${esc(i.type)}</td>
        <td class="nm ${st === 'OnlyInTarget' ? 'gone' : ''}">${st === 'OnlyInTarget' ? '—' : esc(nameOf(i))}</td>
        <td class="arrow" ${i.targetName ? 'title="Đổi tên"' : ''}>${i.targetName ? '⇄' : ST_ARROW[st]}</td>
        <td class="nm ${st === 'OnlyInSource' ? 'gone' : ''}">${st === 'OnlyInSource' ? '—' : esc(i.targetName || nameOf(i))}</td>
        <td>${ST_ACTION[st]}</td>
        <td>${i.details.length ? `<span class="muted">${i.details.length} thay đổi</span>` : ''} ${i.warnings.length ? `<span class="warn" title="${esc(i.warnings.join('\n'))}">⚠ ${i.warnings.length}</span>` : ''}</td>
      </tr>`).join('');
  }
  $('#schemaGrid tbody').innerHTML = html || `<tr><td colspan="7" class="muted" style="text-align:center;padding:24px">${r.items.length ? 'Không có khác biệt (bật "Hiện đối tượng giống nhau" để xem tất cả)' : 'Không có đối tượng'}</td></tr>`;
  $$('#schemaGrid tr.grp').forEach(tr => tr.addEventListener('click', e => {
    if (e.target.matches('input')) return;
    const g = tr.dataset.g; S.collapsed.has(g) ? S.collapsed.delete(g) : S.collapsed.add(g); renderSchema();
  }));
  $$('#schemaGrid [data-gsel]').forEach(cb => cb.addEventListener('change', () => {
    items.filter(i => i.status === cb.dataset.gsel).forEach(i => cb.checked ? S.sel.add(i.id) : S.sel.delete(i.id)); renderSchema();
  }));
  $$('#schemaGrid tbody tr[data-id]').forEach(tr => {
    const id = tr.dataset.id; const cb = $('input', tr);
    if (cb) cb.addEventListener('click', e => { e.stopPropagation(); e.target.checked ? S.sel.add(id) : S.sel.delete(id); updateSchemaSel(); });
    tr.addEventListener('click', () => { S.active = id; $$('#schemaGrid tr.sel').forEach(x => x.classList.remove('sel')); tr.classList.add('sel'); showSchemaDetail(id); });
  });
  updateSchemaSel();
}
function updateSchemaSel() {
  const n = S.sel.size;
  const by = st => S.res.items.filter(i => S.sel.has(i.id) && i.status === st).length;
  $('#schemaSel').innerHTML = `Đã chọn <b>${n}</b> đối tượng · <span class="act-CREATE">+${by('OnlyInSource')}</span> · <span class="act-ALTER">~${by('Different')}</span> · <span class="act-DROP">−${by('OnlyInTarget')}</span>`;
  $('#btnSchemaScript').disabled = $('#btnSchemaDeploy').disabled = n === 0;
  $('#btnSchemaScript').classList.toggle('hidden', S.res.target.kind === 'scripts');
}
$('#schemaTypeFilter').addEventListener('change', e => { S.type = e.target.value; renderSchema(); });
$('#schemaSearch').addEventListener('input', e => { S.q = e.target.value; renderSchema(); });
$('#showIdentical').addEventListener('change', () => { if ($('#showIdentical').checked) S.collapsed.delete('Identical'); renderSchema(); });
$('#btnExpandAll').addEventListener('click', () => {
  const groups = ['Different', 'OnlyInSource', 'OnlyInTarget', 'Identical'];
  if (S.collapsed.size) S.collapsed.clear(); else groups.forEach(g => S.collapsed.add(g));
  renderSchema();
});

function showSchemaDetail(id) {
  const i = S.res.items.find(x => x.id === id), d = $('#schemaDetail');
  const cls = l => l.startsWith('+') ? 'add' : l.startsWith('-') ? 'del' : 'chg';
  d.innerHTML = `
    <h4>${esc(i.type)} <span class="nm">${esc(nameOf(i))}</span> <span class="badge b-${i.status}">${ST_LABEL[i.status]}</span>
      ${i.sourceRows != null || i.targetRows != null ? `<span class="muted" style="font-weight:400;font-size:12px">Dòng: Source ${fmt(i.sourceRows) || '–'} · Target ${fmt(i.targetRows) || '–'}</span>` : ''}
      <span class="grow"></span>
      <span class="dtabs"><button class="chip ${S.view === 'sql' ? 'on' : ''}" data-v="sql">SQL view</button><button class="chip ${S.view === 'sum' ? 'on' : ''}" data-v="sum">Summary view</button></span></h4>
    ${i.warnings.length ? `<div class="warn">⚠ ${i.warnings.map(esc).join('<br>⚠ ')}</div>` : ''}
    ${S.view === 'sum'
      ? (i.details.length ? `<ul>${i.details.map(l => `<li class="${cls(l)}">${esc(l)}</li>`).join('')}</ul>` : `<p class="muted">${i.status === 'OnlyInSource' ? 'Đối tượng mới – sẽ được CREATE ở Target.' : i.status === 'OnlyInTarget' ? 'Đối tượng chỉ có ở Target – sẽ bị DROP.' : i.status === 'Identical' ? 'Hai bên giống nhau.' : 'Định nghĩa khác nhau – xem SQL view.'}</p>`)
      : renderDiff(i.sourceDdl, i.targetDdl, 'SOURCE · ' + S.res.source.label, 'TARGET · ' + S.res.target.label)}`;
  d.classList.remove('hidden');
  $$('[data-v]', d).forEach(b => b.onclick = () => { S.view = b.dataset.v; showSchemaDetail(id); });
}

function schemaCtx() {
  return { compareId: S.res.compareId, targetDb: S.res.target.database, targetLabel: S.res.target.label, canRun: S.res.target.kind === 'db', after: compareSchema };
}
$('#btnSchemaScript').addEventListener('click', async () => {
  try { showScript('Script đồng bộ CẤU TRÚC', await api('/api/schema/script', { compareId: S.res.compareId, ids: [...S.sel] }), schemaCtx()); }
  catch (e) { toast(e.message, true); }
});

/* ---------- Deployment wizard ---------- */
let W = null;
$('#btnSchemaDeploy').addEventListener('click', openWizard);
async function openWizard() {
  try {
    const r = await runJob('Phân tích triển khai (review)', api('/api/schema/review', { compareId: S.res.compareId, ids: [...S.sel] }));
    W = r; W.step = 1;
    const kind = r.targetKind;
    $('#wTarget').textContent = '→ ' + r.target.label;
    $('#wCount').textContent = `(${r.items.length})`;
    const hi = r.warnings.filter(w => w.level === 'high').length;
    $('#wWarnCount').innerHTML = r.warnings.length ? `(<span style="color:var(--del)">${hi}</span>/${r.warnings.length})` : '(0)';
    $('#wItems tbody').innerHTML = r.items.map(i => `<tr><td class="act-${i.action}">${i.action}</td><td>${esc(i.type)}</td><td class="nm">${esc(nameOf(i))}</td>
      <td>${i.auto ? `<span class="auto">tự thêm</span> <span class="muted">${esc(i.reason)}</span>` : ''}</td></tr>`).join('');
    $('#wWarnings').innerHTML = r.warnings.length ? r.warnings.map(w => `<div class="wl ${w.level}"><span class="lv">${w.level === 'high' ? 'NGHIÊM TRỌNG' : w.level === 'medium' ? 'CẢNH BÁO' : 'THÔNG TIN'}</span>
        <span class="ob">${esc(w.object)}</span><span>${esc(w.message)}</span></div>`).join('')
      : `<div class="okmsg">✓ Không phát hiện rủi ro mất dữ liệu${r.dataChecked ? ' (đã kiểm tra trên dữ liệu Target)' : ''}.</div>`;
    $('#wScript').innerHTML = r.script ? highlight(r.script.preview)
      : `<span class="c">-- Target là thư mục script: các file .sql của ${r.items.length} đối tượng sẽ được tạo / cập nhật / xóa trong\n-- ${esc(r.target.path || '')}</span>`;
    const dl = $('#wDownload'); dl.classList.toggle('hidden', !r.script);
    if (r.script) { dl.href = '/api/files/' + encodeURIComponent(r.script.file); dl.setAttribute('download', r.script.file); }
    $('#wTxWrap').classList.toggle('hidden', kind !== 'db');
    $('#wDeploy').textContent = kind === 'scripts' ? 'Cập nhật thư mục script' : 'Triển khai lên Target';
    $('#wDeploy').disabled = kind === 'snapshot';
    const so = schemaOptions();
    const safety = kind !== 'db' ? '' : ` · Trước khi chạy: ${so.backupBeforeDeploy === 'full' ? 'BACKUP DATABASE' : so.backupBeforeDeploy === 'snapshot' ? 'snapshot cấu trúc' : 'không backup'}${so.generateRollback ? ' + script rollback' : ''}`;
    $('#wHint').textContent = (kind === 'snapshot' ? 'Target là snapshot – chỉ lưu được script.' : hi ? `⚠ ${hi} cảnh báo nghiêm trọng – kiểm tra trước khi triển khai.` : '') + safety;
    wStep(hi ? 2 : 1);
    $('#mDeploy').classList.remove('hidden');
  } catch (e) { toast('Review lỗi: ' + e.message, true); }
}
function wStep(n) {
  W.step = n;
  $$('#mDeploy .step').forEach(b => b.classList.toggle('on', +b.dataset.step === n));
  $$('#mDeploy [data-pane]').forEach(p => p.classList.toggle('hidden', +p.dataset.pane !== n));
  $('#wNext').classList.toggle('hidden', n === 3);
}
$$('#mDeploy .step').forEach(b => b.addEventListener('click', () => wStep(+b.dataset.step)));
$('#wNext').addEventListener('click', () => wStep(Math.min(3, W.step + 1)));
$('#wDeploy').addEventListener('click', async () => {
  const kind = W.targetKind;
  const word = kind === 'scripts' ? (W.target.path || '').split(/[\\/]/).filter(Boolean).pop() : W.target.database;
  const hi = W.warnings.filter(w => w.level === 'high').length;
  if (!await confirmTarget(`Triển khai <b>${W.items.length}</b> thay đổi vào <b>${esc(W.target.label)}</b>.` +
    (hi ? `<br><span class="warn">⚠ Còn ${hi} cảnh báo nghiêm trọng.</span>` : '') +
    (kind === 'db' && $('#wTx').checked ? '<br>Chạy trong transaction – lỗi sẽ rollback toàn bộ.' : ''), word)) return;
  $('#mDeploy').classList.add('hidden');
  try {
    const dr = await runWrite('Triển khai cấu trúc', (force, ack) => api('/api/schema/deploy', { force, ack, compareId: S.res.compareId, ids: W.finalIds, file: W.script?.file, useTransaction: $('#wTx').checked, backup: $('#oBackupBeforeDeploy').value, rollback: $('#oGenerateRollback').checked }), compareSchema);
    if (!dr) return;
    showDone('✓ Triển khai cấu trúc thành công', dr);
    await compareSchema();
  } catch (e) { toast('Triển khai lỗi: ' + e.message, true); }
});

function showDone(title, r) {
  const link = f => `<a href="/api/files/${encodeURIComponent(f)}" download="${esc(f)}">${esc(f)}</a>`;
  let html = '<ul class="donelist">';
  if (r?.file) html += `<li>Script đã chạy: ${link(r.file)}</li>`;
  if (r?.rollback) html += `<li><b>Script rollback:</b> ${link(r.rollback)} – chạy trên Target nếu cần quay lại trạng thái trước.</li>`;
  if (r?.backup) html += `<li><b>Backup:</b> <code>${esc(r.backup)}</code></li>`;
  if (r?.mode === 'scripts') html += `<li>Đã cập nhật thư mục script <code>${esc(r.folder)}</code></li>`;
  html += '</ul>';
  $('#iTitle').textContent = title; $('#iBody').innerHTML = html;
  $('#mInfo').classList.remove('hidden');
  toast(title + ' – đang so sánh lại');
}

/* ===================================================== DATA COMPARE */
const DT_LABEL = { Different: 'Khác nhau', Identical: 'Giống nhau', NoKey: 'Không có khóa', Error: 'Lỗi', Skipped: 'Bỏ qua' };
const D = { res: null, sel: new Set(), status: new Set(['Different', 'NoKey', 'Error', 'Skipped']), q: '', active: null, kind: 'update' };
function dataOptions() {
  return {
    syncInserts: $('#dInsert').checked, syncUpdates: $('#dUpdate').checked, syncDeletes: $('#dDelete').checked,
    disableForeignKeys: $('#dDisableFk').checked, disableTriggers: $('#dDisableTrg').checked, reseedIdentity: $('#dReseed').checked,
    batchSize: +$('#dBatch').value || 500, filter: getFilter(), tables: [...TS.sel],
    applyMode: $('#dApplyMode').value, generateRollback: $('#dRollback').checked,
    columnRules: lines($('#dRules').value), rowFilters: D.rowFilters || {}, rowSelections: D.rowSel ? rowSelectionsPayload() : {}
  };
}
function setDataOptions(o = {}) {
  const m = { syncInserts: 'dInsert', syncUpdates: 'dUpdate', syncDeletes: 'dDelete', disableForeignKeys: 'dDisableFk', disableTriggers: 'dDisableTrg', reseedIdentity: 'dReseed' };
  for (const [k, id] of Object.entries(m)) if (o[k] !== undefined) $('#' + id).checked = o[k];
  if (o.batchSize) $('#dBatch').value = o.batchSize;
  if (o.applyMode) $('#dApplyMode').value = o.applyMode;
  if (o.generateRollback !== undefined) $('#dRollback').checked = o.generateRollback;
  if (o.columnRules) { $('#dRules').value = o.columnRules.join('\n'); updateRules(); }
  if (o.rowFilters) { D.rowFilters = o.rowFilters; saveRowFilters(); }
}
function updateRules() { const l = lines($('#dRules').value).filter(x => !x.startsWith('#')); $('#ruleCount').textContent = l.length || ''; store.set('columnRules', $('#dRules').value); }
$('#dRules').addEventListener('input', updateRules);
$('#btnDataCompare').addEventListener('click', compareData);
async function compareData() {
  const source = validSpec('source'), target = validSpec('target');
  if (!source || !target) return;
  if (source.kind !== 'db' || target.kind !== 'db') { toast('So sánh dữ liệu cần Source và Target đều là Database.', true); return; }
  try {
    TS.listFor = null;
    const r = await runJob('So sánh dữ liệu', api('/api/data/compare', { source, target, options: dataOptions() }));
    setDataResult(r);
  } catch (e) { toast('So sánh lỗi: ' + e.message, true); }
}
function setDataResult(r) {
  D.res = r; D.active = null; D.rowSel = {};
  D.sel = new Set(r.tables.filter(t => t.status === 'Different').map(t => t.key));
  $('#drepHtml').href = `/api/data/report/${r.compareId}?format=html&lang=${LANG}`; $('#drepXlsx').href = `/api/data/report/${r.compareId}?format=xlsx&lang=${LANG}`;
  $('#dataReports').classList.remove('hidden');
  $('#dataDetail').classList.add('hidden');
  renderData();
}
function renderData() {
  const r = D.res;
  $('#dataResult').classList.toggle('hidden', !r); $('#dataEmpty').classList.toggle('hidden', !!r);
  if (!r) return;
  const sum = f => r.tables.reduce((a, t) => a + (t[f] || 0), 0);
  const cnt = st => r.tables.filter(t => t.status === st).length;
  $('#dataSummary').innerHTML = `
    <div class="stat"><b>${r.tables.length}</b><span>Bảng so sánh</span></div>
    <div class="stat s-same"><b>${cnt('Identical')}</b><span>Bảng giống nhau</span></div>
    <div class="stat s-diff"><b>${cnt('Different')}</b><span>Bảng khác nhau</span></div>
    <div class="stat s-diff"><b>${fmt(sum('different'))}</b><span>Dòng khác (UPDATE)</span></div>
    <div class="stat s-add"><b>${fmt(sum('onlyInSource'))}</b><span>Chỉ ở Source (INSERT)</span></div>
    <div class="stat s-del"><b>${fmt(sum('onlyInTarget'))}</b><span>Chỉ ở Target (DELETE)</span></div>`;
  $('#dataStatusFilter').innerHTML = Object.keys(DT_LABEL).filter(s => cnt(s) > 0 || s === 'Different' || s === 'Identical')
    .map(s => `<button class="chip ${D.status.has(s) ? 'on' : ''}" data-s="${s}">${DT_LABEL[s]} (${cnt(s)})</button>`).join('');
  $$('#dataStatusFilter .chip').forEach(c => c.onclick = () => { D.status.has(c.dataset.s) ? D.status.delete(c.dataset.s) : D.status.add(c.dataset.s); renderData(); });
  const q = D.q.toLowerCase();
  const rows = r.tables.filter(t => D.status.has(t.status) && (!q || t.key.toLowerCase().includes(q)));
  const badge = t => `<span class="badge b-${t.status === 'Different' ? 'Different' : t.status === 'Identical' ? 'Identical' : 'NoKey'}">${DT_LABEL[t.status]}</span>`;
  $('#dataGrid tbody').innerHTML = rows.map(t => `
    <tr data-k="${esc(t.key)}" class="${D.active === t.key ? 'sel' : ''}">
      <td class="c"><input type="checkbox" ${D.sel.has(t.key) ? 'checked' : ''} ${t.status !== 'Different' ? 'disabled' : ''}></td>
      <td class="nm">${esc(t.key)}${t.rowFilter ? ` <span class="badge b-Different" title="WHERE ${esc(t.rowFilter)}">lọc</span>` : ''}${['update', 'insert', 'delete'].some(k => selCount(t, k) !== (t[KIND_TOTAL[k]] || 0)) ? ' <span class="badge b-OnlyInSource" title="Đã chọn từng dòng">chọn dòng</span>' : ''}</td>
      <td class="nm muted">${t.keyColumns.length ? esc(t.keyColumns.join(', ')) : (t.status === 'Different' || t.status === 'Identical' ? '<i>toàn dòng</i>' : '–')}</td>
      <td class="r">${fmt(t.sourceRows)}</td><td class="r">${fmt(t.targetRows)}</td><td class="r">${fmt(t.identical)}</td>
      <td class="r" style="color:var(--diff)">${t.different ? fmt(t.different) : ''}</td>
      <td class="r" style="color:var(--add)">${t.onlyInSource ? fmt(t.onlyInSource) : ''}</td>
      <td class="r" style="color:var(--del)">${t.onlyInTarget ? fmt(t.onlyInTarget) : ''}</td>
      <td>${badge(t)} ${t.warnings.length ? `<span class="warn" title="${esc(t.warnings.join('\n'))}">⚠</span>` : ''}</td>
    </tr>`).join('') || `<tr><td colspan="10" class="muted" style="text-align:center;padding:20px">Không có bảng phù hợp bộ lọc</td></tr>`;
  $$('#dataGrid tbody tr[data-k]').forEach(tr => {
    const k = tr.dataset.k;
    $('input', tr).addEventListener('click', e => { e.stopPropagation(); e.target.checked ? D.sel.add(k) : D.sel.delete(k); updateDataSel(); });
    tr.addEventListener('click', () => { D.active = k; D.kind = null; renderData(); showDataDetail(k); });
  });
  const selectable = rows.filter(t => t.status === 'Different');
  $('#dataAll').checked = selectable.length > 0 && selectable.every(t => D.sel.has(t.key));
  updateDataSel();
}
function updateDataSel() {
  const t = D.res.tables.filter(x => D.sel.has(x.key)), s = k => t.reduce((a, x) => a + selCount(x, k), 0);
  const partial = t.some(x => ['update', 'insert', 'delete'].some(k => selCount(x, k) !== (x[KIND_TOTAL[k]] || 0)));
  $('#dataSel').innerHTML = `Đã chọn <b>${t.length}</b> bảng · <span class="act-CREATE">INSERT ${fmt(s('insert'))}</span> · <span class="act-ALTER">UPDATE ${fmt(s('update'))}</span> · <span class="act-DROP">DELETE ${fmt(s('delete'))}</span>${partial ? ' <span class="muted">(đã chọn từng dòng)</span>' : ''}`;
  $('#btnDataScript').disabled = $('#btnDataSync').disabled = t.length === 0;
}
$('#dataAll').addEventListener('change', e => {
  const q = D.q.toLowerCase();
  D.res.tables.filter(t => t.status === 'Different' && D.status.has(t.status) && (!q || t.key.toLowerCase().includes(q))).forEach(t => e.target.checked ? D.sel.add(t.key) : D.sel.delete(t.key));
  renderData();
});
$('#dataSearch').addEventListener('input', e => { D.q = e.target.value; renderData(); });

const cell = v => v == null ? '<span class="null">NULL</span>' : esc(v);
/* ---------- Chọn dòng & lọc dòng (WHERE) ---------- */
const KIND_TOTAL = { update: 'different', insert: 'onlyInSource', delete: 'onlyInTarget' };
const KIND_LBL = { update: 'Khác nhau (UPDATE)', insert: 'Chỉ ở Source (INSERT)', delete: 'Chỉ ở Target (DELETE)' };
D.rowSel = {}; D.rowFilters = store.get('rowFilters') || {}; D.page = { offset: 0, limit: 100, q: '' };
function rs(key, kind) { return ((D.rowSel[key] ||= {})[kind] ||= { base: true, except: new Set() }); }
function isRowSel(key, kind, id) { const s = rs(key, kind); return s.base !== s.except.has(id); }
function selCount(t, kind) { const s = D.rowSel[t.key]?.[kind]; const total = t[KIND_TOTAL[kind]] || 0; return !s ? total : s.base ? Math.max(0, total - s.except.size) : s.except.size; }
function rowSelectionsPayload() {
  const out = {};
  for (const [k, kinds] of Object.entries(D.rowSel))
    for (const [kind, s] of Object.entries(kinds))
      if (!(s.base && s.except.size === 0)) ((out[k] ||= {})[kind] = { base: s.base, except: [...s.except] });
  return out;
}
function saveRowFilters() { store.set('rowFilters', D.rowFilters); }

async function showDataDetail(key, keepPage) {
  const t = D.res.tables.find(x => x.key === key), d = $('#dataDetail');
  if (!keepPage) D.page = { offset: 0, limit: D.page.limit || 100, q: '' };
  const kinds = ['update', 'insert', 'delete'];
  if (!D.kind || !t[KIND_TOTAL[D.kind]]) D.kind = kinds.find(k => t[KIND_TOTAL[k]] > 0) || 'update';
  const filter = D.rowFilters[key] ?? t.rowFilter ?? '';
  const canSel = t.canSelectRows && t.status === 'Different';
  d.innerHTML = `
    <h4><span class="nm">${esc(t.key)}</span> <span class="badge b-${t.status === 'Different' ? 'Different' : t.status === 'Identical' ? 'Identical' : 'NoKey'}">${DT_LABEL[t.status]}</span>
      <span class="muted" style="font-weight:400;font-size:12px">${t.seconds}s${t.hashMode && t.keyColumns.length ? ' · chế độ hash' : ''}</span></h4>
    ${t.message ? `<div class="warn">⚠ ${esc(t.message)}</div>` : ''}
    ${t.warnings.length ? `<div class="warn">⚠ ${t.warnings.map(esc).join('<br>⚠ ')}</div>` : ''}
    <div class="rowfilter">
      <label>Lọc dòng (điều kiện WHERE, áp dụng cho cả Source và Target)
        <span class="inline"><input id="rfInput" class="nm" placeholder="vd: OrderDate >= '2024-01-01' AND Status <> 4" value="${esc(filter)}">
        <button class="btn ghost sm" id="rfApply">Áp dụng &amp; so sánh lại</button>${filter ? '<button class="btn ghost sm" id="rfClear">Bỏ lọc</button>' : ''}</span></label>
    </div>
    <details ${t.status === 'NoKey' || !t.keyColumns.length ? 'open' : ''}><summary class="muted" style="cursor:pointer;margin:6px 0">Chọn cột khóa so sánh (hiện tại: ${t.keyColumns.length ? esc(t.keyColumns.join(', ')) : 'không có'})</summary>
      <div class="keypick">${t.columns.map(c => `<label class="chk"><input type="checkbox" value="${esc(c)}" ${t.keyColumns.includes(c) ? 'checked' : ''}> ${esc(c)}</label>`).join('') || '<span class="muted">Không có cột</span>'}</div>
      <button class="btn ghost sm" id="btnRekey">So sánh lại bảng này với khóa đã chọn</button>
    </details>
    ${t.status === 'Different' ? `
    <div class="subtabs">${kinds.map(k => `<button class="chip ${D.kind === k ? 'on' : ''}" data-kind="${k}">${KIND_LBL[k]}: ${canSel ? `${fmt(selCount(t, k))}/` : ''}${fmt(t[KIND_TOTAL[k]])}</button>`).join('')}</div>
    <div class="rowtools">
      <input id="rowSearch" placeholder="🔍 Tìm trong dòng…" value="${esc(D.page.q)}">
      ${canSel ? `<button class="btn ghost sm" id="rowAll">Chọn tất cả ${KIND_LBL[D.kind].split(' (')[0].toLowerCase()}</button>
      <button class="btn ghost sm" id="rowNone">Bỏ chọn tất cả</button>
      <button class="btn ghost sm" id="rowPage">Đảo chọn trang này</button>` : '<span class="muted small">Bảng không có khóa: đồng bộ toàn bảng, không chọn từng dòng.</span>'}
      <span class="grow"></span>
      <span class="muted small" id="rowPos"></span>
      <button class="btn ghost sm" id="rowPrev">‹</button><button class="btn ghost sm" id="rowNext">›</button>
      <select id="rowLimit">${[50, 100, 200, 500].map(n => `<option ${n === D.page.limit ? 'selected' : ''}>${n}</option>`).join('')}</select>
    </div>
    <div class="tablewrap"><table class="grid samples" id="rowGrid"><thead><tr>${canSel ? '<th class="c"></th>' : ''}${t.columns.map(c => `<th>${esc(c)}${t.keyColumns.includes(c) ? ' 🔑' : ''}</th>`).join('')}</tr></thead>
      <tbody><tr><td colspan="${t.columns.length + 1}" class="muted">Đang tải…</td></tr></tbody></table></div>` : ''}`;
  d.classList.remove('hidden');

  $$('[data-kind]', d).forEach(b => b.onclick = () => { D.kind = b.dataset.kind; showDataDetail(key); });
  const recompare = async (cols, rowFilter) => {
    try {
      const nt = await runJob('So sánh lại ' + key, api('/api/data/recompare', { compareId: D.res.compareId, table: key, keyColumns: cols, rowFilter }));
      D.res.tables[D.res.tables.findIndex(x => x.key === key)] = nt;
      delete D.rowSel[key];
      nt.status === 'Different' ? D.sel.add(key) : D.sel.delete(key);
      D.kind = null; renderData(); showDataDetail(key);
    } catch (e) { toast(e.message, true); }
  };
  $('#btnRekey', d).onclick = () => recompare($$('.keypick input:checked', d).map(x => x.value), null);
  $('#rfApply', d).onclick = () => {
    const v = $('#rfInput', d).value.trim();
    if (v) D.rowFilters[key] = v; else delete D.rowFilters[key];
    saveRowFilters(); recompare(t.keyColumns, v);
  };
  $('#rfInput', d).onkeydown = e => { if (e.key === 'Enter') $('#rfApply', d).click(); };
  if ($('#rfClear', d)) $('#rfClear', d).onclick = () => { delete D.rowFilters[key]; saveRowFilters(); recompare(t.keyColumns, ''); };
  if (t.status !== 'Different') return;

  const refreshCounts = () => {
    $$('[data-kind]', d).forEach(b => { const k = b.dataset.kind; b.textContent = `${KIND_LBL[k]}: ${canSel ? `${fmt(selCount(t, k))}/` : ''}${fmt(t[KIND_TOTAL[k]])}`; });
    renderData();
  };
  if (canSel) {
    $('#rowAll', d).onclick = () => { const s = rs(key, D.kind); s.base = true; s.except.clear(); loadRows(); refreshCounts(); };
    $('#rowNone', d).onclick = () => { const s = rs(key, D.kind); s.base = false; s.except.clear(); loadRows(); refreshCounts(); };
    $('#rowPage', d).onclick = () => { $$('#rowGrid tbody tr[data-id]', d).forEach(tr => toggleRow(tr.dataset.id)); loadRows(); refreshCounts(); };
  }
  const toggleRow = id => { const s = rs(key, D.kind); s.except.has(id) ? s.except.delete(id) : s.except.add(id); };
  let timer;
  $('#rowSearch', d).oninput = e => { clearTimeout(timer); timer = setTimeout(() => { D.page.q = e.target.value; D.page.offset = 0; loadRows(); }, 300); };
  $('#rowPrev', d).onclick = () => { D.page.offset = Math.max(0, D.page.offset - D.page.limit); loadRows(); };
  $('#rowNext', d).onclick = () => { D.page.offset += D.page.limit; loadRows(); };
  $('#rowLimit', d).onchange = e => { D.page.limit = +e.target.value; D.page.offset = 0; loadRows(); };

  async function loadRows() {
    const kind = D.kind;
    try {
      const r = await api('/api/data/rows', { compareId: D.res.compareId, table: key, kind, q: D.page.q, offset: D.page.offset, limit: D.page.limit });
      if (D.active !== key || D.kind !== kind) return;
      const from = r.total ? r.offset + 1 : 0, to = r.offset + r.rows.length;
      $('#rowPos', d).textContent = `${fmt(from)}–${fmt(to)} / ${fmt(r.total)}`;
      $('#rowPrev', d).disabled = r.offset <= 0; $('#rowNext', d).disabled = to >= r.total;
      $('#rowGrid tbody', d).innerHTML = r.rows.map(s => {
        const sel = canSel && isRowSel(key, kind, s.id);
        const chk = canSel ? `<td class="c"><input type="checkbox" ${sel ? 'checked' : ''}></td>` : '';
        const cells = s.kind === 'update'
          ? t.columns.map((c, i) => s.diffCols.includes(i)
            ? `<td class="d" title="Target: ${esc(s.target[i] ?? 'NULL')}\nSource: ${esc(s.source[i] ?? 'NULL')}"><del>${cell(s.target[i])}</del> → <ins>${cell(s.source[i])}</ins></td>`
            : `<td>${cell(s.source[i])}</td>`).join('')
          : (s.kind === 'insert' ? s.source : s.target).map(v => `<td>${cell(v)}</td>`).join('');
        return `<tr data-id="${esc(s.id)}" class="${canSel && !sel ? 'unsel' : ''}">${chk}${cells}</tr>`;
      }).join('') || `<tr><td colspan="${t.columns.length + 1}" class="muted">Không có dòng</td></tr>`;
      if (canSel) $$('#rowGrid tbody tr[data-id]', d).forEach(tr => tr.addEventListener('click', e => {
        const cb = $('input', tr); if (e.target !== cb) cb.checked = !cb.checked;
        toggleRow(tr.dataset.id); tr.classList.toggle('unsel', !cb.checked); refreshCounts();
      }));
    } catch (e) { $('#rowGrid tbody', d).innerHTML = `<tr><td colspan="${t.columns.length + 1}" class="warn">${esc(e.message)}</td></tr>`; }
  }
  loadRows();
}

function dataCtx() {
  const tgt = D.res.targetInfo;
  return { compareId: D.res.compareId, targetDb: tgt.database, targetLabel: `${tgt.server} / ${tgt.database}`, canRun: true, after: compareData };
}
$('#btnDataScript').addEventListener('click', async () => {
  try { showScript('Script đồng bộ DỮ LIỆU', await runJob('Sinh script dữ liệu', api('/api/data/script', { compareId: D.res.compareId, tables: [...D.sel], options: dataOptions() })), dataCtx()); }
  catch (e) { toast(e.message, true); }
});
$('#btnDataSync').addEventListener('click', async () => {
  const ctx = dataCtx(), t = D.res.tables.filter(x => D.sel.has(x.key)), s = f => fmt(t.reduce((a, x) => a + x[f], 0)), o = dataOptions();
  if (!await confirmTarget(`Đồng bộ dữ liệu <b>${t.length}</b> bảng vào <b>Target ${esc(ctx.targetLabel)}</b>:<br>
    ${o.syncInserts ? `INSERT ${s('onlyInSource')}` : ''} ${o.syncUpdates ? `· UPDATE ${s('different')}` : ''} ${o.syncDeletes ? `· <span class="warn">DELETE ${s('onlyInTarget')}</span>` : ''} dòng.
    ${$('#dTx').checked ? '<br>Chạy trong transaction – lỗi sẽ rollback toàn bộ.' : ''}`, ctx.targetDb)) return;
  try {
    const dr = await runWrite('Đồng bộ dữ liệu', (force, ack) => api('/api/data/apply', { force, ack, compareId: D.res.compareId, tables: [...D.sel], options: o, useTransaction: $('#dTx').checked }), compareData);
    if (!dr) return;
    showDone('✓ Đồng bộ dữ liệu thành công', dr); await compareData();
  } catch (e) { toast('Đồng bộ lỗi: ' + e.message, true); }
});

/* ===================================================== MÔI TRƯỜNG ĐƯỢC BẢO VỆ */
let envTimer;
function updateEnvTags() {
  clearTimeout(envTimer);
  envTimer = setTimeout(async () => {
    for (const side of ['source', 'target']) {
      const el = $('.envtag', SIDES[side]); let env = null;
      const s = getSpec(side);
      if (s.kind === 'db' && (s.conn.server || s.conn.connectionString)) try { env = (await api('/api/environments/match', s.conn)).env; } catch { }
      el.classList.toggle('hidden', !env);
      if (env) { el.textContent = '🛡 ' + env.name; el.className = 'envtag ' + env.mode; el.title = env.mode === 'readonly' ? 'Chỉ xem: SqlSync không ghi vào đây' : 'Phải gõ tên môi trường trước khi ghi'; }
    }
  }, 150);
}
function envRow(r = {}) {
  const tr = document.createElement('tr');
  tr.innerHTML = `<td><input data-e="name" placeholder="PRODUCTION" value="${esc(r.name || '')}"></td><td><input data-e="server" class="nm" placeholder="10.0.0.5* hoặc PROD-SQL*" value="${esc(r.server || '')}"></td>
    <td><input data-e="database" class="nm" placeholder="*" value="${esc(r.database || '')}"></td>
    <td><select data-e="mode"><option value="confirm">Phải gõ tên để xác nhận</option><option value="readonly">Chặn (chỉ xem)</option></select></td><td><button class="btn ghost sm" title="Xóa dòng này">🗑</button></td>`;
  $('select', tr).value = r.mode || 'confirm';
  $('button', tr).onclick = () => tr.remove();
  $('#eGrid tbody').appendChild(tr);
  return tr;
}
$('#btnEnv').addEventListener('click', async () => {
  try {
    const l = await api('/api/environments');
    $('#eGrid tbody').innerHTML = ''; l.forEach(envRow);
    if (!l.length) envRow({ server: getConn('target').server });
    $('#mEnv').classList.remove('hidden');
  } catch (e) { toast(e.message, true); }
});
$('#eAdd').addEventListener('click', () => $('input', envRow()).focus());
$('#eSave').addEventListener('click', async () => {
  const rules = $$('#eGrid tbody tr').map(tr => Object.fromEntries($$('[data-e]', tr).map(i => [i.dataset.e, i.value.trim()]))).filter(r => r.name || r.server || r.database);
  try { await api('/api/environments', rules, 'PUT'); $('#mEnv').classList.add('hidden'); updateEnvTags(); toast('Đã lưu môi trường được bảo vệ'); }
  catch (e) { toast(e.message, true); }
});

/* ===================================================== LỊCH SỬ */
const H = { list: [] };
const H_KIND = { schema: 'Cấu trúc', data: 'Dữ liệu', script: 'Chạy script', rollback: 'Hoàn tác' };
async function loadHistory() {
  try { H.list = await api('/api/history'); renderHistory(); } catch (e) { toast(e.message, true); }
}
function renderHistory() {
  const q = $('#hSearch').value.trim().toLowerCase();
  const file = f => f ? `<a href="/api/files/${encodeURIComponent(f)}" download="${esc(f)}">${esc(f)}</a>` : '';
  const rows = H.list.filter(({ entry: e }) => !q || [e.server, e.database, e.source, e.environment, e.user, ...e.items].join(' ').toLowerCase().includes(q));
  $('#hGrid tbody').innerHTML = rows.map(({ entry: e, canRollback }) => `<tr data-h="${e.id}">
      <td>${new Date(e.time).toLocaleString(LOCALE)}<div class="muted small">${e.seconds}s</div></td>
      <td>${H_KIND[e.kind] || e.kind}</td>
      <td><span class="nm">${esc(e.server)} / ${esc(e.database)}</span>${e.environment ? ` <span class="envtag">🛡 ${esc(e.environment)}</span>` : ''}${e.source ? `<div class="muted small">từ <span class="nm">${esc(e.source)}</span></div>` : ''}</td>
      <td><span class="nm">${e.kind === 'schema' || e.kind === 'data' ? esc(e.summary) : ''}</span>${e.items.length ? `<details><summary>${e.kind === 'data' ? `${e.items.length} bảng` : `${e.items.length} đối tượng`}</summary><div class="items nm">${e.items.map(esc).join('<br>')}</div></details>` : ''}
        <div class="small nm">${[file(e.script), file(e.rollback)].filter(Boolean).join('<br>')}</div></td>
      <td>${e.status === 'done' ? (e.rolledBackBy ? '<span class="badge b-Identical">Đã hoàn tác</span>' : '<span class="badge b-OnlyInSource">Thành công</span>') : `<span class="badge b-OnlyInTarget">Lỗi</span><details><summary>Chi tiết</summary><div class="items">${esc(e.error)}</div></details>`}</td>
      <td>${esc(e.user)}<div class="muted small">${esc(e.machine)} · ${e.via === 'cli' ? 'dòng lệnh' : 'giao diện'}</div></td>
      <td>${canRollback ? '<button class="btn ghost sm" data-rb>↶ Hoàn tác</button>' : ''}</td></tr>`).join('')
    || '<tr><td colspan="7" class="muted" style="text-align:center;padding:24px">Chưa có lần đồng bộ nào.</td></tr>';
  $$('#hGrid [data-rb]').forEach(b => b.onclick = () => rollbackEntry(b.closest('tr').dataset.h));
}
async function rollbackEntry(id) {
  const { entry: e } = H.list.find(x => x.entry.id === id);
  const later = H.list.filter(x => x.entry.time > e.time && x.entry.status === 'done' && x.entry.server === e.server && x.entry.database === e.database && !x.entry.rolledBackBy && x.entry.kind !== 'rollback').length;
  const t = getSpec('target');
  if (t.kind !== 'db' || (!t.conn.server && !t.conn.connectionString)) { toast('Nhập kết nối Target của database cần hoàn tác trước.', true); return; }
  if (!await confirmTarget(`Hoàn tác lần đồng bộ lúc <b>${new Date(e.time).toLocaleString(LOCALE)}</b> trên <b>${esc(e.server)} / ${esc(e.database)}</b>.` +
    (later ? `<br><span class="warn">⚠ Có ${later} lần đồng bộ mới hơn trên database này. Nên hoàn tác lần mới nhất trước.</span>` : '') +
    (e.kind === 'schema' ? '<br>Dữ liệu của cột hoặc bảng đã bị DROP không khôi phục được bằng script này.' : '<br>Các dòng này sẽ trở về giá trị cũ, kể cả khi đã được sửa sau đó.'), e.database)) return;
  try {
    const r = await runWrite('Hoàn tác', (force, ack) => api(`/api/history/${id}/rollback`, { target: t.conn, ack }), async () => { });
    if (r) toast('✓ Đã hoàn tác'); await loadHistory();
  } catch (x) { toast('Hoàn tác lỗi: ' + x.message, true); loadHistory(); }
}
$('#hReload').addEventListener('click', e => busy(e.currentTarget, loadHistory));
$('#hSearch').addEventListener('input', renderHistory);
$('.tab[data-tab=history]').addEventListener('click', loadHistory);

/* ===================================================== GIỮ KẾT QUẢ SAU KHI F5 */
// Kết quả nằm ở server; tab trình duyệt chỉ nhớ mã phiên và lựa chọn (sessionStorage: riêng từng tab, mất khi đóng tab)
const SS = 'sqlsync.session';
window.addEventListener('pagehide', () => {
  const o = { tab: $('.tab.active')?.dataset.tab };
  if (S.res) o.schema = { id: S.res.compareId, sel: [...S.sel], active: S.active };
  if (D.res) o.data = { id: D.res.compareId, sel: [...D.sel], active: D.active, rows: rowSelectionsPayload() };
  try { sessionStorage.setItem(SS, JSON.stringify(o)); } catch { }
});
async function restoreSession() {
  let o; try { o = JSON.parse(sessionStorage.getItem(SS)); } catch { }
  if (!o) return;
  const load = async (kind, id) => { try { return await api(`/api/session/${kind}/${id}`); } catch { return null; } };   // app đã khởi động lại hoặc phiên quá cũ
  if (o.tab) $(`.tab[data-tab="${o.tab}"]`)?.click();
  if (o.schema) { const r = await load('schema', o.schema.id); if (r) { setSchemaResult(r); S.sel = new Set(o.schema.sel); renderSchema(); if (o.schema.active) { S.active = o.schema.active; renderSchema(); showSchemaDetail(S.active); } } }
  if (o.data) {
    const r = await load('data', o.data.id);
    if (r) {
      setDataResult(r); D.sel = new Set(o.data.sel);
      for (const [k, kinds] of Object.entries(o.data.rows || {})) for (const [kind, s] of Object.entries(kinds)) Object.assign(rs(k, kind), { base: s.base, except: new Set(s.except) });
      D.active = o.data.active; renderData(); if (D.active) showDataDetail(D.active);
    }
  }
}

/* ===================================================== PROJECT */
async function loadProjects(selectName) {
  try {
    const list = await api('/api/projects');
    const sel = $('#projSelect');
    sel.innerHTML = '<option value="">— chưa lưu —</option>' + list.map(p => `<option value="${esc(p.name)}" title="${esc(p.source)} → ${esc(p.target)}">${esc(p.name)}</option>`).join('');
    sel.value = selectName ?? store.get('project') ?? '';
  } catch { }
}
function collectProject(name) {
  return { name, source: getSpec('source'), target: getSpec('target'), schemaOptions: schemaOptions(), dataOptions: dataOptions() };
}
async function saveProject(name) {
  try {
    await api('/api/projects', collectProject(name));
    store.set('project', name); await loadProjects(name);
    toast(`✓ Đã lưu project "${name}"` + (getConn('source').remember || getConn('target').remember ? ' (mật khẩu được mã hóa)' : ' (không lưu mật khẩu)'));
  } catch (e) { toast(e.message, true); }
}
$('#btnProjSave').addEventListener('click', async () => {
  const name = $('#projSelect').value;
  if (name) return saveProject(name);
  const r = await prompt2('Lưu project', 'Lưu cặp Source/Target, tùy chọn và bộ lọc để mở lại nhanh.', '');
  if (r) saveProject(r.value);
});
$('#btnProjSaveAs').addEventListener('click', async () => {
  const r = await prompt2('Lưu project thành…', 'Tên project mới:', $('#projSelect').value ? $('#projSelect').value + ' (copy)' : '');
  if (r) saveProject(r.value);
});
$('#btnProjOpen').addEventListener('click', openProject);
$('#projSelect').addEventListener('change', openProject);
async function openProject() {
  const name = $('#projSelect').value; if (!name) return;
  try {
    const p = await api('/api/projects/' + encodeURIComponent(name));
    await loadSnapshots();
    setSpec('source', p.source || {}); setSpec('target', p.target || {});
    setSchemaOptions(p.schemaOptions); setDataOptions(p.dataOptions);
    store.set('project', name); saveConns(); resetResults();
    toast(`Đã mở project "${name}"`);
  } catch (e) { toast(e.message, true); }
}
$('#btnProjDel').addEventListener('click', async () => {
  const name = $('#projSelect').value; if (!name) return;
  if (!confirm(I18N.t(`Xóa project "${name}"?`))) return;
  await api('/api/projects/' + encodeURIComponent(name), undefined, 'DELETE');
  store.set('project', ''); loadProjects(''); toast('Đã xóa project');
});

/* ===================================================== INIT */
function resetResults() {
  S.res = null; D.res = null;
  $('#schemaDetail').classList.add('hidden'); $('#dataDetail').classList.add('hidden');
  $('#schemaReports').classList.add('hidden'); $('#dataReports').classList.add('hidden');
  renderSchema(); renderData();
}
(async () => {
  initConn('source'); initConn('target');
  setSchemaOptions(store.get('schemaOptions') || {});
  await loadSnapshots();
  for (const side of ['source', 'target']) { const s = store.get('side.' + side); if (s) setSpec(side, s); }
  await loadProjects();
  $('#dRules').value = store.get('columnRules') || ''; updateRules();
  updateDirLabel(); updateEnvTags();
  await restoreSession();
})();
