'use strict';
/* Giao diện viết bằng tiếng Việt. Khi chọn EN, lớp này dịch chữ trên trang theo en.json (dùng chung với dòng lệnh và báo cáo).
   Dữ liệu, tên đối tượng và SQL không bao giờ được dịch. */
const LANG = (() => {
  const q = new URLSearchParams(location.search).get('lang');
  try { if (q === 'en' || q === 'vi') localStorage.setItem('sqlsync.lang', q); return localStorage.getItem('sqlsync.lang') === 'en' ? 'en' : 'vi'; } catch { return q === 'en' ? 'en' : 'vi'; }
})();
const LOCALE = LANG === 'en' ? 'en-US' : 'vi-VN';
const I18N = (() => {
  const RAW = '.nm, pre, code, .diff, .dblist, #rowGrid tbody td:not(.warn):not(.muted), .keypick label, script, style, textarea, option[data-raw], [data-raw]';
  const VI = /[ăâđêôơưàảãáạằẳẵắặầẩẫấậèẻẽéẹềểễếệìỉĩíịòỏõóọồổỗốộờởỡớợùủũúụừửữứựỳỷỹýỵ]/i;
  let exact = {}, pats = [];
  const miss = new Set();
  function build(d) {
    for (const [k, v] of Object.entries(d)) if (!k.includes('{0}')) exact[k] = v;
    pats = Object.entries(d).filter(([k]) => k.includes('{0}')).sort((a, b) => b[0].length - a[0].length)
      .map(([k, v]) => [new RegExp('^' + k.replace(/[.*+?^$()|[\]\\]/g, '\\$&').replace(/\{\d\}/g, '([\\s\\S]*?)') + '$'), v]);
  }
  function one(s) {
    if (s in exact) return exact[s];
    if (s.startsWith('⚠ ')) { const r = one(s.slice(2)); if (r !== s.slice(2)) return '⚠ ' + r; }
    for (const [rx, to] of pats) { const m = rx.exec(s); if (m) return to.replace(/\{(\d)\}/g, (_, i) => one(m[+i + 1])); }
    return s;
  }
  function t(s) {
    if (LANG !== 'en' || !s) return s;
    const core = s.trim(); if (!core) return s;
    const r = one(core.replace(/\s+/g, ' '));
    if (VI.test(r)) miss.add(r);
    return r === core ? s : s.slice(0, s.indexOf(core)) + r + s.slice(s.indexOf(core) + core.length);
  }
  const attrs = ['placeholder', 'title'];
  function visit(n) {
    if (n.nodeType === 3) {
      if (n.parentElement && !n.parentElement.closest(RAW)) { const r = t(n.data); if (r !== n.data) n.data = r; }
      return;
    }
    if (n.nodeType !== 1 && n.nodeType !== 11) return;
    if (n.nodeType === 1) for (const a of attrs) if (n.hasAttribute(a) && !n.closest('#rowGrid tbody')) { const v = n.getAttribute(a), r = v.split('\n').map(t).join('\n'); if (r !== v) n.setAttribute(a, r); }
    if (n.nodeName === 'TEMPLATE') { visit(n.content); return; }
    for (const c of [...n.childNodes]) visit(c);
  }
  async function start() {
    document.documentElement.lang = LANG;
    if (LANG !== 'en') return;
    try { build(await (await fetch('en.json')).json()); } catch { return; }
    visit(document.body);
    new MutationObserver(l => { for (const m of l) { if (m.type === 'childList') m.addedNodes.forEach(visit); else visit(m.target); } })
      .observe(document.body, { childList: true, characterData: true, subtree: true, attributes: true, attributeFilter: attrs });
  }
  return { t, start, miss };
})();
I18N.start();
document.addEventListener('DOMContentLoaded', () => {
  const b = document.querySelector('#btnLang'); b.textContent = LANG === 'en' ? 'VI' : 'EN';
  b.onclick = () => { try { localStorage.setItem('sqlsync.lang', LANG === 'en' ? 'vi' : 'en'); } catch { } location.href = location.pathname; };
});
