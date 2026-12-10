'use strict';
/* Via.Imagia Teleradiology Gateway – klient. Všetok text z údajov sa vkladá cez textContent (bez innerHTML). © 2026 VIAIMAGIA.COM & Claude */
const S = { user: null, state: null, access: [], timer: null };
const KIND = { Epacs: 'ePACS', Mdex: 'mDEX', T3c: 'T3C', Ai: 'AI' };
// Text na tlačidle služby = typ + popiska (ak popiska už začína názvom typu, nezdvojuje sa).
const instLabel = (kind, name) => { const k = KIND[kind] ?? kind ?? ''; const n = (name || '').trim(); return !k || n.toLowerCase().startsWith(k.toLowerCase()) ? n : `${k} ${n}`; };

// Názov produktu sa vo všetkých jazykoch NEPREKLADÁ.
const APP_NAME = 'Via.Imagia Teleradiology Gateway';
function h(tag, props, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') e.className = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'value') e.value = v;
    else if (k === 'checked') e.checked = !!v;
    else if (k === 'disabled') e.disabled = !!v;
    else e.setAttribute(k, v === true ? '' : (k === 'placeholder' || k === 'title' || k === 'aria-label') ? tr(v) : v);
  }
  for (const c of kids.flat(Infinity)) if (c !== null && c !== undefined && c !== false) e.append(c.nodeType ? c : document.createTextNode(tr(String(c))));
  return e;
}
const $ = s => document.querySelector(s);

async function api(method, url, body, raw) {
  const opt = { method, headers: { 'X-Requested-With': 'StudySender' }, credentials: 'same-origin' };
  if (raw !== undefined) { opt.body = raw; }
  else if (body !== undefined) { opt.headers['Content-Type'] = 'application/json'; opt.body = JSON.stringify(body); }
  const r = await fetch('/api' + url, opt);
  if (r.status === 401 && url !== '/login') { S.user = null; render(); throw new Error(tr('Prihlásenie vypršalo.')); }
  const ct = r.headers.get('content-type') || '';
  const data = ct.includes('json') ? await r.json() : await r.text();
  if (!r.ok) throw new Error(tr((data && data.chyba) || 'Chyba ') + (data && data.chyba ? '' : r.status));
  return data;
}
const act = async (p, okMsg) => { try { const r = await p; toast(okMsg || (r && r.sprava) || 'Hotovo.'); return r; } catch (e) { toast(e.message, true); return null; } };

function toast(msg, err) {
  const t = h('div', { class: 't' + (err ? ' e' : '') }, msg);
  $('#toast').append(t); setTimeout(() => t.remove(), err ? 8000 : 4000);
}
function modal(title, body, buttons, opts) {
  const bg = h('div', { class: 'modal-bg', onclick: e => { if (e.target === bg) bg.remove(); } });
  const close = () => bg.remove();
  const acts = h('div', { class: 'acts' }, buttons(close));
  bg.append(h('div', { class: 'modal' + (opts && opts.grid ? ' mgrid' : ''), style: opts && opts.width ? 'max-width:' + opts.width + 'px' : null, role: 'dialog', 'aria-label': title }, h('div', { class: 'ch' }, title), h('div', { class: 'cb' + (opts && opts.grid ? ' g12' : '') }, body), acts));
  document.body.append(bg); return close;
}
const fmtDate = d => !d ? '' : /^\d{8}$/.test(d) ? `${+d.slice(6)}.${+d.slice(4, 6)}.${d.slice(0, 4)}` : d;
const fmtTime = t => t ? new Date(t).toLocaleString(fmtLocale()) : '';
const pname = n => (n || '').replace(/\^/g, ' ').trim();
// [ZMENA 0.6.1 DIALÓGY] Kompaktné dialógy: 12-stĺpcová mriežka (gf = pole so šírkou v stĺpcoch, gs = nadpis skupiny, gsw = prepínač).
const gf = (label, input, span) => h('label', { class: 'f', style: `grid-column:span ${span}` }, h('span', { class: 'lb' }, label), input);
const gs = title => h('div', { class: 'gsec' }, title);
const gsw = (label, cb, span) => h('label', { class: 'gsw', style: `grid-column:span ${span}` }, cb, h('span', { class: 'sw' }), h('span', {}, label));
const field = (label, input, cls) => h('label', { class: 'f ' + (cls || '') }, h('span', { class: 'lb' }, label), input);
const inp = (v, p) => h('input', { class: 'in', value: v ?? '', ...(p || {}) });
const sel = (opts, v, p) => { const s = h('select', { class: 'in', ...(p || {}) }, opts.map(o => h('option', { value: o[0] }, o[1]))); s.value = v; return s; };
const card = (title, body, right) => h('section', { class: 'card' }, title || right ? h('div', { class: 'ch' }, title, h('span', { class: 'grow', style: 'flex:1' }), right) : null, h('div', { class: 'cb' }, body));
const badge = (t, k) => h('span', { class: 'bd ' + k }, t);
const jobBadge = s => badge(s, { 'Hotovo': 'ok', 'Chyba': 'err', 'Prebieha': 'info', 'Čaká': 'warn', 'Zrušené': 'off' }[s] || 'off');
const toB64 = f => new Promise((res, rej) => { const r = new FileReader(); r.onload = () => res(r.result.split(',')[1]); r.onerror = rej; r.readAsDataURL(f); });
const readText = f => new Promise((res, rej) => { const r = new FileReader(); r.onload = () => res(r.result); r.onerror = rej; r.readAsText(f, 'utf-8'); });

// ---------- navigácia ----------
const NAV = [   // [id, názov, viditeľnosť, skupina] – poradie a názvy podľa schváleného dizajnu
  ['odoslat', 'Odoslanie na Telerádiologické služby', () => true, 'Práca'],
  ['ai', 'Odoslanie do AI', u => !!u.ai, 'Práca'],   // [ZMENA 0.8.0 AI]
  ['fronta', 'Fronta prenosov', () => true, 'Práca'],
  ['dennik', 'Denník', () => true, 'Práca'],
  ['ucastnici', 'Zoznam účastníkov', u => u.role === 'Admin', 'Správa'],
  ['sluzby', 'Služby a inštancie', u => u.role === 'Admin', 'Správa'],
  ['pouzivatelia', 'Používatelia a roly', u => u.role === 'Admin', 'Správa'],
  ['server', 'Server a SSL', u => u.role === 'Admin', 'Správa'],
  ['notifikacie', 'Notifikácie (SMTP)', u => u.role === 'Admin', 'Správa'],
];
const VIEWS = {};
const route = () => (location.hash.slice(1) || 'odoslat');

const langSelect = onpick => { const s = h('select', { class: 'ah-lang', 'aria-label': 'Jazyk', title: 'Jazyk' }, I18N.langs.map(([c, n]) => h('option', { value: c }, n))); s.value = I18N.cur; s.addEventListener('change', () => onpick(s.value)); return s; };

async function boot() {
  try { S.state = await api('GET', '/state'); S.user = S.state.user; } catch { S.state = { setup: false }; }
  // [ZMENA 0.6.0 JAZYKY] Jazyk pridelený používateľovi má prednosť; ak ešte nemá, uloží sa mu aktuálny výber z prihlasovacej stránky.
  if (S.user) { if (S.user.lang) I18N.set(S.user.lang); else api('POST', '/me/lang', { lang: I18N.cur }).catch(() => { }); }
  if (S.user) { try { S.access = await api('GET', '/me/access'); } catch { S.access = []; } }
  render();
}
window.addEventListener('hashchange', render);

function render() {
  clearInterval(S.timer);
  const root = $('#app'); root.replaceChildren();
  if (!S.user) return root.append(loginView());
  const cur = route();
  const items = NAV.filter(n => n[2](S.user));
  const view = cur === 'oaplikacii' ? ['oaplikacii', 'O aplikácii'] : (items.find(n => n[0] === cur) || items[0]);
  const main = h('main', {});
  const logo = () => { const n = 'http://www.w3.org/2000/svg', svg = document.createElementNS(n, 'svg'); svg.setAttribute('width', 30); svg.setAttribute('height', 30); svg.setAttribute('viewBox', '0 0 30 30'); svg.setAttribute('aria-hidden', 'true');
    [['15', '15', '9', 'none', '#fff', '4'], ['15', '15', '5', '#0A9BB0'], ['23', '7', '3', '#E6007E']].forEach(([cx, cy, r, fill, st, sw]) => { const c = document.createElementNS(n, 'circle'); c.setAttribute('cx', cx); c.setAttribute('cy', cy); c.setAttribute('r', r); c.setAttribute('fill', fill); if (st) { c.setAttribute('stroke', st); c.setAttribute('stroke-width', sw); } svg.append(c); }); return svg; };
  // [ZMENA 0.5.9 DIZAJN] Tmavá horná lišta cez celú šírku (logo, stav služby, používateľ), pod ňou menu a obsah – podľa schváleného dizajnu.
  root.append(h('div', { class: 'shell' },
    h('header', { class: 'apphead' }, logo(), h('div', {}, h('div', { class: 'ah-name' }, 'Via.Imagia'), h('div', { class: 'ah-sub' }, 'Teleradiology Gateway')),
      h('span', { style: 'flex:1' }),
      h('span', { class: 'ah-pill' }, h('i', { class: 'dot ok' }), tr('Služba beží') + (S.state.port ? ' · ' + tr('port') + ' ' + S.state.port : '')),
      h('span', { class: 'ah-user' }, `${S.user.username || S.user.display} · ${tr(S.user.role)}`),
      langSelect(async l => { I18N.set(l); try { await api('POST', '/me/lang', { lang: l }); } catch { } render(); }),
      h('button', { class: 'ah-link', onclick: changePassword }, 'Zmeniť heslo'),
      h('button', { class: 'ah-link', onclick: async () => { await api('POST', '/logout'); S.user = null; render(); } }, 'Odhlásiť')),
    h('div', { class: 'body' },
      h('nav', { class: 'side' },
        items.map((n, i) => [i === 0 || items[i - 1][3] !== n[3] ? h('div', { class: 'lb navgrp' }, n[3]) : null, h('a', { class: 'nv' + (n[0] === view[0] ? ' on' : ''), href: '#' + n[0] }, n[1])]),
        h('div', { class: 'grow' }),
        h('div', { class: 'foot' }, S.state.https ? '🔒 HTTPS' : '⚠ Bez HTTPS'),
        h('div', { class: 'foot sidefoot' }, h('a', { class: 'infobtn' + (view[0] === 'oaplikacii' ? ' on' : ''), href: '#oaplikacii', title: 'O aplikácii', 'aria-label': 'O aplikácii' }, 'i'), h('span', {}, 'v' + (S.state.version || '')))),
      h('div', {}, h('div', { class: 'top' }, h('h1', {}, view[1])), main))));
  Promise.resolve().then(() => VIEWS[view[0]](main)).catch(e => toast(e.message, true));
}

function loginView() {
  const setup = S.state.setup;
  const dr = S.draft || {}; S.draft = null;   // pri zmene jazyka sa vyplnené polia zachovajú
  const code = inp(dr.code || '', { autocomplete: 'off', placeholder: 'XXXX-XXXX-XXXX' }), u = inp(dr.u || '', { autocomplete: 'username', autofocus: true }), p = inp(dr.p || '', { type: 'password', autocomplete: setup ? 'new-password' : 'current-password' });
  const err = h('div', { class: 'err' });
  const go = async () => {
    err.textContent = '';
    try {
      if (setup) await api('POST', '/setup', { username: u.value, display: u.value, password: p.value, code: code.value });
      const r = await api('POST', '/login', { username: u.value, password: p.value });
      S.user = r.user; S.state = await api('GET', '/state'); S.user = S.state.user; if (S.user && S.user.lang) I18N.set(S.user.lang); else if (S.user) api('POST', '/me/lang', { lang: I18N.cur }).catch(() => { }); S.access = await api('GET', '/me/access'); location.hash = ''; render();
    } catch (e) { err.textContent = e.message; }
  };
  // [ZMENA 0.5.12 PRIHLÁSENIE] Prihlasovacia karta v štýle Via.Deporto: tmavá hlavička s logom, polia, tlačidlo na celú šírku, pätička so serverom.
  const ns = 'http://www.w3.org/2000/svg', lg = document.createElementNS(ns, 'svg'); lg.setAttribute('width', 40); lg.setAttribute('height', 40); lg.setAttribute('viewBox', '0 0 30 30'); lg.setAttribute('aria-hidden', 'true');
  [['15', '15', '9', 'none', '#fff', '4'], ['15', '15', '5', '#0A9BB0'], ['23', '7', '3', '#E6007E']].forEach(([cx, cy, r, fill, st, sw]) => { const c = document.createElementNS(ns, 'circle'); c.setAttribute('cx', cx); c.setAttribute('cy', cy); c.setAttribute('r', r); c.setAttribute('fill', fill); if (st) { c.setAttribute('stroke', st); c.setAttribute('stroke-width', sw); } lg.append(c); });
  const go2 = () => go();
  return h('div', { class: 'loginwrap' }, h('div', { class: 'logincard' },
    h('div', { class: 'lc-head' }, lg, h('div', { style: 'flex:1' }, h('div', { class: 'lc-name' }, 'Via.Imagia'), h('div', { class: 'lc-sub' }, 'Teleradiology Gateway')), langSelect(l => { S.draft = { code: code.value, u: u.value, p: p.value }; I18N.set(l); render(); })),
    h('form', { class: 'lc-body', onsubmit: e => { e.preventDefault(); go2(); } },
      h('h2', {}, setup ? 'Prvé spustenie – vytvorenie správcu' : 'Prihlásenie'),
      h('p', { class: 'lc-lead' }, setup ? 'Kód nájdete na serveri v súbore setup-code.txt v priečinku s údajmi služby (predvolene C:\\ProgramData\\StudySender). Heslo musí mať aspoň 10 znakov.' : 'Prihláste sa účtom služby alebo doménovým účtom (LDAP).'),
      setup ? field('Kód na prvé spustenie', code) : null, field(setup ? 'Používateľské meno správcu' : 'Používateľské meno', u), field('Heslo', p), err,
      h('button', { class: 'btn pri lc-btn', type: 'submit' }, setup ? 'Vytvoriť a prihlásiť' : 'Prihlásiť'),
      h('div', { class: 'lc-hint' }, setup ? 'Kód sa po vytvorení správcu zneplatní.' : 'Po 5 neúspešných pokusoch sa prihlásenie na 10 minút zablokuje.')),
    h('div', { class: 'lc-foot' }, h('span', {}, 'Server ' + (S.state.host || location.hostname) + ' · :' + (S.state.port || location.port)), h('span', {}, (S.state.https ? '🔒 HTTPS' : '⚠ Bez HTTPS') + ' · v' + (S.state.version || '')))));
}

function changePassword() {
  const o = inp('', { type: 'password' }), n = inp('', { type: 'password' });
  modal('Zmena hesla', [field('Súčasné heslo', o), field('Nové heslo (aspoň 10 znakov)', n)], close => [
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', '/password', { old: o.value, new: n.value }))) close(); } }, 'Zmeniť')]);
}

// ---------- odosielanie ----------
VIEWS.oaplikacii = main => {
  // Technológie: [názov, použitie]
  const techs = [
    ['.NET 10 · ASP.NET Core (Kestrel)', 'webový server a API, beh ako služba Windows'],
    ['fo-dicom 5', 'DICOM: C-FIND, C-GET, C-MOVE a C-STORE'],
    ['SQLite (WAL)', 'konfigurácia, fronta prenosov a denník'],
    ['MailKit', 'e-mailové notifikácie (SMTP, TLS, staršie interné CA)'],
    ['LDAP / Active Directory', 'prihlasovanie cez adresárovú službu'],
    ['ASP.NET Core Data Protection (DPAPI)', 'ochrana hesiel a tajomstiev na serveri'],
    ['QRCoder', 'QR kód podpory vývoja'],
    ['HTML · CSS · JavaScript', 'webové rozhranie bez externých knižníc'],
    ['xUnit · GitHub Actions', 'automatické testy a zostavenie inštalátora'],
    ['Inno Setup', 'grafický inštalátor pre Windows'],
    ['Claude (Anthropic)', 'vývoj aplikácie'],
  ];
  main.append(h('div', { class: 'crumb' }, h('a', { href: '#odoslat' }, 'Prehľad'), ' › O aplikácii'),
    card(null, h('div', {}, h('div', { class: 'muted' }, 'Autor'), h('div', { class: 'authorname' }, 'VIAIMAGIA.COM & Claude'))));
  // Podpora vývoja: adresa aj text sa nastavujú v konfigurácii (About:SupportUrl, About:SupportText), v zdrojových kódoch nie sú.
  if (S.state.supportUrl) main.append(card(null, h('div', { class: 'support' },
    h('img', { src: '/api/about/qr.svg', width: 140, height: 140, alt: 'QR kód podpory vývoja' }),
    h('div', {}, h('a', { href: S.state.supportUrl, target: '_blank', rel: 'noopener noreferrer', class: 'supportlink' }, S.state.supportText || 'Podporte prosím vývoj'),
      h('div', { class: 'muted', style: 'margin-top:8px' }, S.state.supportUrl.replace(/^https:\/\//, ''))))));
  main.append(card('Použité technológie', h('table', {}, h('thead', {}, h('tr', {}, h('th', {}, 'Technológia'), h('th', {}, 'Použitie'))),
    h('tbody', {}, techs.map(([n, u]) => h('tr', {}, h('td', {}, h('b', {}, n)), h('td', { class: 'muted' }, u)))))),
    h('div', { class: 'muted' }, `${APP_NAME} · verzia ${S.state.version || ''} · © 2026 VIAIMAGIA.COM & Claude`));
};

VIEWS.odoslat = main => senderView(main, 'ts');
VIEWS.ai = main => senderView(main, 'ai');   // [ZMENA 0.8.0 AI] rovnaký výber štúdií, cieľom je pevný uzol AI

function senderView(main, mode) {
  const AI = mode === 'ai';
  const acc = S.access.filter(a => (a.kind === 'Ai') === AI);
  if (!acc.length) return main.append(card('Nemáte pridelený prístup', h('div', { class: 'muted' }, S.user.role === 'Admin' ? 'Správca vidí všetky aktívne zdroje a služby, no zatiaľ žiadne nie sú nastavené. Pridajte ich v časti Služby a inštancie.' : 'Správca vám zatiaľ nepridelil žiadny zdroj a službu. Obráťte sa na správcu.')));
  const q = AI ? (S.aiSender ||= { kind: null, inst: null, pacs: null, picked: new Set(), rcp: null, filter: 'all', studies: [], ser: {} }) : (S.sender ||= { kind: null, inst: null, pacs: null, picked: new Set(), rcp: null, filter: 'all', studies: [], ser: {} });
  q.ser ||= {};
  // [ZMENA 0.5.9 DIZAJN] Cieľová služba: každá nastavená služba má vlastné tlačidlo (typ + popiska), tlačidlá sú rovnako široké a zalamujú sa.
  const svc = [...new Map(acc.map(a => [a.instanceId, { id: a.instanceId, kind: a.kind, label: instLabel(a.kind, a.instance) }])).values()];
  if (!svc.some(x => x.id === q.inst)) { q.inst = svc[0].id; q.kind = svc[0].kind; q.rcp = null; }
  const insts = svc.map(x => [x.id, x.label]);
  const pacsList = acc.filter(a => a.instanceId === q.inst);
  if (!pacsList.some(a => a.pacsId === q.pacs)) q.pacs = pacsList[0].pacsId;

  const pacsSel = sel(pacsList.map(a => [a.pacsId, a.pacs]), q.pacs, { onchange: e => { q.pacs = +e.target.value; q.studies = []; q.picked.clear(); q.ser = {}; render(); } });
  main.append(card(AI ? 'Cieľ AI a zdroj' : 'Cieľová služba a zdroj', [
    h('div', { class: 'svcgrid' }, svc.map(x => h('button', { class: 'svcbtn' + (x.id === q.inst ? ' on' : ''), 'data-k': x.kind, 'aria-pressed': x.id === q.inst ? 'true' : 'false',
      onclick: () => { if (x.id === q.inst) return; q.inst = x.id; q.kind = x.kind; q.picked.clear(); q.ser = {}; q.rcp = null; q.studies = []; render(); } }, h('i', { class: 'dot' }), h('span', {}, x.label)))),
    h('div', { class: 'row', style: 'margin-top:12px' }, field('Zdroj (PACS)', pacsSel))]));

  // štúdie
  const f = { name: inp('', { placeholder: 'napr. Novák*' }), id: inp(''), from: inp('', { type: 'date' }), to: inp('', { type: 'date' }), mod: inp('', { placeholder: 'CT, MR…' }), acc: inp('') };
  const tbl = h('div', { class: 'tw' });
  const info = h('span', { class: 'muted' });
  // [ZMENA 0.5.0 SÉRIE] Štúdium sa dá rozbaliť na série; odoslať sa dá celé štúdium alebo len vybrané série.
  const full = e => e.state === 'ok' && e.list.length > 0 && e.picked.size === e.list.length;
  const partial = e => e && e.state === 'ok' && e.list.length > 0 && e.picked.size > 0 && e.picked.size < e.list.length;
  const syncStudy = uid => { const e = q.ser[uid]; if (e && e.state === 'ok' && e.list.length) { e.picked.size > 0 ? q.picked.add(uid) : q.picked.delete(uid); } };
  const seriesPayload = () => { const o = {}; for (const uid of q.picked) { const e = q.ser[uid]; if (partial(e)) o[uid] = [...e.picked]; } return o; };
  const toggleOpen = async s => {
    const e = q.ser[s.studyUid] ||= { open: false, state: '', list: [], picked: new Set(), msg: '' };
    e.open = !e.open;
    if (e.open && e.state !== 'ok') {
      e.state = 'loading'; drawStudies();
      try {
        e.list = await api('GET', `/studies/series?pacsId=${q.pacs}&studyUid=${encodeURIComponent(s.studyUid)}`);
        e.picked = new Set(q.picked.has(s.studyUid) ? e.list.map(x => x.seriesUid) : []); e.state = 'ok';
      } catch (err) { e.state = 'err'; e.msg = err.message; toast(err.message, true); }
    }
    drawStudies(); drawSend();
  };
  const studyRow = s => {
    const uid = s.studyUid, e = q.ser[uid], open = !!e?.open;
    const cb = h('input', { type: 'checkbox', checked: q.picked.has(uid) && !partial(e), 'aria-label': 'Vybrať celé štúdium', onchange: ev => {
      const on = ev.target.checked;
      if (e && e.state === 'ok' && e.list.length) e.picked = new Set(on ? e.list.map(x => x.seriesUid) : []);
      on ? q.picked.add(uid) : q.picked.delete(uid); drawStudies(); drawSend(); } });
    cb.indeterminate = partial(e);
    const exp = h('button', { class: 'exp', 'aria-expanded': String(open), 'aria-label': open ? 'Skryť série' : 'Zobraziť série', title: open ? 'Skryť série' : 'Zobraziť série a vybrať len niektoré', onclick: () => toggleOpen(s) }, open ? '▾' : '▸');
    const badge = partial(e) ? h('span', { class: 'pill on', style: 'margin-left:8px;cursor:default', title: 'Odošle sa len časť sérií' }, T('{a}/{b} sérií', { a: e.picked.size, b: e.list.length })) : null;
    const rows = [h('tr', { class: q.picked.has(uid) ? 'sel' : '' }, h('td', {}, cb), h('td', {}, exp, ' ', pname(s.patientName), badge), h('td', { class: 'mono' }, s.patientId), h('td', {}, fmtDate(s.studyDate)), h('td', {}, s.description), h('td', {}, s.modalities), h('td', {}, s.instances || ''), h('td', { class: 'eyecell' }, S.user.preview ? h('button', { class: 'eyebtn', title: 'Náhľad štúdie', 'aria-label': 'Náhľad štúdie', onclick: () => openPreview(q, s, () => { drawStudies(); drawSend(); }) }, EYE()) : null))];
    if (open) {
      if (!e || e.state === 'loading') rows.push(h('tr', { class: 'ser' }, h('td', {}), h('td', { colspan: 7, class: 'muted' }, 'Načítavam série…')));
      else if (e.state === 'err') rows.push(h('tr', { class: 'ser' }, h('td', {}), h('td', { colspan: 7 }, h('span', { class: 'muted' }, 'Série sa nepodarilo načítať. '), h('button', { class: 'btn sm', onclick: () => { e.open = false; toggleOpen(s); } }, 'Skúsiť znova'))));
      else if (!e.list.length) rows.push(h('tr', { class: 'ser' }, h('td', {}), h('td', { colspan: 7, class: 'muted' }, 'Zdroj nevrátil žiadne série. Štúdium sa odošle celé.')));
      else {
        rows.push(h('tr', { class: 'ser' }, h('td', {}), h('td', { colspan: 7 }, h('button', { class: 'btn sm', onclick: () => { e.picked = new Set(e.list.map(x => x.seriesUid)); syncStudy(uid); drawStudies(); drawSend(); } }, 'Všetky série'), ' ',
          h('button', { class: 'btn sm', onclick: () => { e.picked = new Set(); syncStudy(uid); drawStudies(); drawSend(); } }, 'Žiadna'))));
        for (const se of e.list) {
          const on = e.picked.has(se.seriesUid);
          rows.push(h('tr', { class: 'ser' + (on ? ' sel' : '') },
            h('td', {}, h('input', { type: 'checkbox', checked: on, 'aria-label': T('Vybrať sériu {a}', { a: se.number }), onchange: ev => { ev.target.checked ? e.picked.add(se.seriesUid) : e.picked.delete(se.seriesUid); syncStudy(uid); drawStudies(); drawSend(); } })),
            h('td', { class: 'sername' }, T('Séria {a}', { a: se.number || '–' })), h('td', {}, ''), h('td', {}, ''), h('td', {}, [se.description, se.bodyPart].filter(Boolean).join(' · ')), h('td', {}, se.modality), h('td', {}, se.instances || ''), h('td', {})));
        }
      }
    }
    return rows;
  };
  const drawStudies = () => {
    tbl.replaceChildren(h('table', {}, h('thead', {}, h('tr', {}, ['', 'Pacient', 'ID', 'Dátum', 'Popis', 'Mod.', 'Objekty', S.user.preview ? 'Náhľad' : ''].map(t => h('th', {}, t)))),
      h('tbody', {}, q.studies.flatMap(studyRow))));
    const parts = Object.keys(seriesPayload()).length;
    info.textContent = q.studies.length ? T('Nájdených štúdií: {a}, vybraných: {b}', { a: q.studies.length, b: q.picked.size }) + (parts ? ' ' + T('(z toho {a} len s výberom sérií)', { a: parts }) : '') : '';
  };
  const search = async () => {
    q.picked.clear(); q.ser = {}; info.textContent = 'Hľadám…';
    try { q.studies = await api('POST', '/studies/search', { pacsId: q.pacs, patientName: f.name.value, patientId: f.id.value, dateFrom: f.from.value, dateTo: f.to.value, modality: f.mod.value, accession: f.acc.value }); if (!q.studies.length) info.textContent = 'Nič sa nenašlo.'; else drawStudies(); }
    catch (e) { info.textContent = ''; toast(e.message, true); q.studies = []; }
    drawStudies(); drawSend();
  };
  main.append(card('1 · Štúdie na odoslanie', [h('div', { class: 'row' }, field('Meno pacienta', f.name), field('ID pacienta', f.id), field('Od', f.from, 's'), field('Do', f.to, 's'), field('Modalita', f.mod, 's'), field('Accession', f.acc, 's'),
    h('button', { class: 'btn pri', onclick: search }, 'Hľadať')), info, tbl]));

  // príjemca
  const rq = inp('', { placeholder: 'Hľadať od 2 znakov: názov, skratka, mesto alebo AE' });
  const list = h('div', { class: 'tw' });
  const pills = h('div', { class: 'pills' });
  const loadRcp = async () => {
    try {
      const r = await api('GET', `/recipients?instance=${q.inst}&q=${encodeURIComponent(rq.value)}&filter=${q.filter}`);
      list.replaceChildren(r.rows.length ? h('table', {}, h('thead', {}, h('tr', {}, ['', 'Názov', 'Mesto', 'AE'].map(t => h('th', {}, t)))),
        h('tbody', {}, r.rows.map(x => h('tr', { class: q.rcp?.ae === x.ae ? 'sel' : '', style: 'cursor:pointer', onclick: () => { q.rcp = x; loadRcp(); drawSend(); } },
          h('td', {}, h('button', { class: 'star' + (x.favorite ? ' on' : ''), 'aria-label': 'Obľúbený', onclick: async e => { e.stopPropagation(); await api('POST', '/recipients/favorite', { instance: q.inst, ae: x.ae }); loadRcp(); } }, '★')),
          h('td', {}, x.name), h('td', {}, x.city), h('td', { class: 'mono' }, x.ae))))) : h('div', { class: 'muted', style: 'padding:12px' }, q.filter === 'all' && rq.value.trim().length < 2 ? 'Zadajte aspoň 2 znaky.' : 'Nenašiel sa žiadny príjemca.'));
      if (r.truncated) list.append(h('div', { class: 'muted', style: 'padding:8px 12px' }, T('Zobrazených prvých 200 z {a}. Spresnite hľadanie.', { a: r.total })));
    } catch (e) { toast(e.message, true); }
  };
  const drawPills = () => pills.replaceChildren(...[['all', 'Všetci'], ['fav', 'Obľúbení'], ['recent', 'Naposledy']].map(([k, t]) => h('span', { class: 'pill' + (q.filter === k ? ' on' : ''), onclick: () => { q.filter = k; drawPills(); loadRcp(); } }, t)));
  let tm; rq.addEventListener('input', () => { clearTimeout(tm); tm = setTimeout(loadRcp, 250); });
  drawPills();
  if (!AI) main.append(card('2 · Príjemca', [rq, pills, list]));
  const tgt = acc.find(a => a.instanceId === q.inst && a.pacsId === q.pacs) || acc.find(a => a.instanceId === q.inst);
  if (AI) main.append(aiTargetCard(tgt));

  const send = h('div', {});
  const drawSend = () => {
    const n = q.picked.size, ok = n > 0 && (AI || q.rcp);
    const sp = seriesPayload(), k = Object.keys(sp).length, m = Object.values(sp).reduce((a, l) => a + l.length, 0);
    const extra = k ? ' ' + T('(z toho {k} s výberom {m} {w})', { k, m, w: plural(m, 'série', 'sérií', 'sérií') }) : '';
    if (AI) { const tg = acc.find(a => a.instanceId === q.inst && a.pacsId === q.pacs) || acc.find(a => a.instanceId === q.inst); return send.replaceChildren(h('div', { class: 'sentence' }, n > 0 ? T('Odoslať {n} {w}{extra} do AI: {name} (AE {ae}).', { n, w: plural(n, 'štúdium', 'štúdie', 'štúdií'), extra, name: tg.instance, ae: tg.calledAe }) : 'Vyberte štúdie na odoslanie do AI.'), h('div', { style: 'margin-top:12px' }, h('button', { class: 'btn pri', disabled: n === 0, onclick: () => confirmAi(tg, sp) }, 'Odoslať do AI…'))); }
    send.replaceChildren(h('div', { class: 'sentence' }, ok ? T('Odoslať {n} {w}{extra} príjemcovi {name} ({ae}) cez {svc}.', { n, w: plural(n, 'štúdium', 'štúdie', 'štúdií'), extra, name: q.rcp.name, ae: q.rcp.ae, svc: insts.find(i => i[0] === q.inst)[1] }) : 'Vyberte štúdie a príjemcu.'),
      h('div', { style: 'margin-top:12px' }, h('button', { class: 'btn pri', disabled: !ok, onclick: confirmSend }, 'Odoslať…')));
  };
  const confirmSend = () => {
    const cb = h('input', { type: 'checkbox', id: 'cf' });
    const rows = [['Služba', insts.find(i => i[0] === q.inst)[1]], ['Zdroj', pacsList.find(a => a.pacsId === q.pacs).pacs], ['Príjemca', q.rcp.name], ['AE Title', q.rcp.ae], ['Mesto', q.rcp.city || '–'], ['Počet štúdií', q.picked.size]];
    const sp = seriesPayload(), kk = Object.keys(sp).length;
    if (kk) rows.push(['Výber sérií', T('{k} {w} čiastočne – spolu {s} sérií (ostatné série sa neodošlú)', { k: kk, w: plural(kk, 'štúdium', 'štúdie', 'štúdií'), s: Object.values(sp).reduce((a, l) => a + l.length, 0) })]);
    modal('Potvrdenie odoslania', [h('div', { class: 'kv' }, rows.map(([k, v]) => [h('span', { class: 'muted' }, k), h('b', {}, v)])),
      h('label', { style: 'display:flex;gap:8px;align-items:flex-start' }, cb, h('span', {}, 'Overil(a) som príjemcu – názov, mesto a AE Title zodpovedajú zamýšľanému adresátovi.'))], close => {
      const go = h('button', { class: 'btn pri', disabled: true, onclick: async () => {
        const r = await act(api('POST', '/send', { pacsId: q.pacs, instanceId: q.inst, recipientAe: q.rcp.ae, studyUids: [...q.picked], series: sp, confirmed: true }));
        if (r) { close(); q.picked.clear(); q.ser = {}; drawStudies(); drawSend(); loadJobs(); }
      } }, 'Odoslať');
      cb.addEventListener('change', () => { go.disabled = !cb.checked; });
      return [h('button', { class: 'btn', onclick: close }, 'Zrušiť'), go];
    });
  };
  main.append(h('section', { class: 'card' }, h('div', { class: 'cb' }, send)));

  const jobsBox = h('div', { class: 'tw' });
  const loadJobs = async () => { try { jobsBox.replaceChildren(jobsTable((await api('GET', '/jobs')).filter(j => (j.kind === 'Ai') === AI), loadJobs, 8)); } catch { } };
  main.append(card('Posledné prenosy', jobsBox, h('a', { href: '#fronta', class: 'btn sm' }, 'Celá fronta')));
  drawStudies(); drawSend(); loadJobs(); S.timer = setInterval(loadJobs, 3000);

  // [ZMENA 0.8.0 AI] Potvrdenie odoslania do AI (ak je pri cieli zapnuté), inak sa odošle hneď.
  function confirmAi(tg, sp) {
    const doSend = async close => { const r = await act(api('POST', '/ai/send', { pacsId: q.pacs, instanceId: q.inst, studyUids: [...q.picked], series: sp, confirmed: true })); if (r) { close && close(); q.picked.clear(); q.ser = {}; drawStudies(); drawSend(); loadJobs(); } };
    if (!tg.confirm) return doSend();
    const cb = h('input', { type: 'checkbox' });
    const chosen = q.studies.filter(s => q.picked.has(s.studyUid));
    const part = uid => { const e = q.ser[uid]; return partial(e) ? h('span', { class: 'bd info', style: 'margin-left:6px' }, T('{a}/{b} sérií', { a: e.picked.size, b: e.list.length })) : null; };
    modal('Potvrdenie odoslania do AI', [
      h('div', { class: 'aibox' }, h('div', { class: 'lb' }, 'Cieľ AI · zdroj'), h('b', {}, `${tg.instance} · ${tg.pacs}`), h('div', { class: 'mono' }, `${tg.address} · Called AE ${tg.calledAe}`)),
      h('div', { class: 'lb', style: 'margin-top:10px' }, T('Štúdie ({a})', { a: chosen.length })),
      h('div', { class: 'aistudies' }, chosen.map(s => h('div', {}, [pname(s.patientName), s.description, fmtDate(s.studyDate)].filter(Boolean).join(' · '), part(s.studyUid)))),
      h('div', { class: 'aiwarn' }, 'Údaje pacienta sa odošlú do systému AI mimo služieb teleradiológie. DICOM sa neupravuje ani neanonymizuje. Záznam sa uloží do denníka (bez mien pacientov).'),
      h('label', { style: 'display:flex;gap:8px;align-items:flex-start;font-weight:600' }, cb, h('span', {}, 'Overil(a) som cieľ AI – názov, adresa a AE Title zodpovedajú zamýšľanému systému.'))], close => {
      const go = h('button', { class: 'btn pri', disabled: true, onclick: () => doSend(close) }, 'Odoslať do AI');
      cb.addEventListener('change', () => { go.disabled = !cb.checked; });
      return [h('button', { class: 'btn', onclick: close }, 'Zrušiť'), go];
    });
  }
}

function jobsTable(rows, reload, limit) {
  rows = limit ? rows.slice(0, limit) : rows;
  if (!rows.length) return h('div', { class: 'muted', style: 'padding:12px' }, 'Zatiaľ žiadne prenosy.');
  return h('table', {}, h('thead', {}, h('tr', {}, ['Čas', 'Používateľ', 'Služba', 'Zdroj', 'Príjemca', 'Stav', 'Priebeh', 'Správa', ''].map(t => h('th', {}, t)))),
    h('tbody', {}, rows.map(j => h('tr', {}, h('td', {}, fmtTime(j.created)), h('td', {}, j.user), h('td', {}, j.kind === 'Ai' ? h('span', { class: 'bd ok', style: 'margin-right:6px' }, 'AI') : null, j.instance), h('td', {}, j.pacs), h('td', { class: 'mono' }, j.recipientAe), h('td', {}, jobBadge(j.status)),
      h('td', {}, j.total ? h('div', { class: 'prog', title: `${j.sent}/${j.total}` }, h('i', { style: `width:${Math.round(100 * j.sent / j.total)}%` })) : ''),
      h('td', {}, j.message), h('td', {}, (j.status === 'Čaká' || j.status === 'Prebieha') && h('button', { class: 'btn sm dng', onclick: async () => { await act(api('POST', `/jobs/${j.id}/cancel`)); reload(); } }, 'Zrušiť'))))));
}

VIEWS.fronta = main => {
  const box = h('div', { class: 'tw', style: 'max-height:none' });
  const load = async () => { try { box.replaceChildren(jobsTable(await api('GET', '/jobs'), load)); } catch { } };
  main.append(card(S.user.role === 'Admin' ? 'Všetky prenosy' : 'Vaše prenosy', box)); load(); S.timer = setInterval(load, 3000);
};

VIEWS.dennik = main => {
  const full = ['Admin', 'Marketing'].includes(S.user.role);
  const who = inp('', { placeholder: 'používateľ' }), action = inp('', { placeholder: 'akcia, napr. odoslanie' });
  const box = h('div', { class: 'tw', style: 'max-height:none' });
  const load = async () => {
    try {
      const rows = await api('GET', `/journal?who=${encodeURIComponent(who.value)}&action=${encodeURIComponent(action.value)}`);
      box.replaceChildren(h('table', {}, h('thead', {}, h('tr', {}, ['Čas', 'Používateľ', 'Akcia', 'Služba', 'Detail'].map(t => h('th', {}, t)))),
        h('tbody', {}, rows.map(r => h('tr', {}, h('td', {}, fmtTime(r.time)), h('td', {}, r.user), h('td', {}, r.action), h('td', {}, r.instance), h('td', {}, r.detail))))));
    } catch (e) { toast(e.message, true); }
  };
  main.append(card(full ? 'Celý denník' : 'Vaše záznamy', [h('div', { class: 'row' }, full && field('Používateľ', who), field('Akcia', action), h('button', { class: 'btn', onclick: load }, 'Filtrovať'),
    full && h('a', { class: 'btn', href: '/api/journal.csv' }, 'Export CSV')), h('div', { class: 'muted' }, 'V denníku nie sú mená ani údaje pacientov.'), box]));
  load();
};
document.addEventListener('DOMContentLoaded', () => { });
boot();


// ---------- [ZMENA 0.8.0 AI] karta vybraného cieľa AI ----------
const EYE = () => { const n = 'http://www.w3.org/2000/svg', svg = document.createElementNS(n, 'svg'); svg.setAttribute('width', 18); svg.setAttribute('height', 18); svg.setAttribute('viewBox', '0 0 24 24'); svg.setAttribute('fill', 'none'); svg.setAttribute('stroke', 'currentColor'); svg.setAttribute('stroke-width', 2); svg.setAttribute('stroke-linecap', 'round'); svg.setAttribute('stroke-linejoin', 'round'); svg.setAttribute('aria-hidden', 'true');
  const p = document.createElementNS(n, 'path'); p.setAttribute('d', 'M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12z'); const c = document.createElementNS(n, 'circle'); c.setAttribute('cx', 12); c.setAttribute('cy', 12); c.setAttribute('r', 3); svg.append(p, c); return svg; };

function aiTargetCard(t) {
  const out = h('span', { class: 'muted' });
  const kv = (k, v, m) => h('div', {}, h('div', { class: 'lb' }, k), h('div', { class: m ? 'mono' : '', style: 'font-weight:600;margin-top:2px' }, v));
  return card('2 · Cieľ AI', [
    h('div', { class: 'aigrid' }, kv('Názov', t.instance), kv('Called AE', t.calledAe, 1), kv('Adresa', (t.address || '').replace(':', ' : '), 1), kv('Calling AE', t.callingAe, 1)),
    h('div', { class: 'row', style: 'margin-top:12px;align-items:center' }, h('button', { class: 'btn', onclick: async e => { e.target.disabled = true; out.className = 'muted'; out.textContent = tr('Testujem…');
      try { const r = await api('POST', '/ai/echo', { pacsId: t.pacsId, instanceId: t.instanceId }); out.className = 'okt'; out.textContent = '✓ ' + r.sprava; } catch (x) { out.className = 'err'; out.textContent = '✗ ' + x.message; } e.target.disabled = false; } }, 'Otestovať (C-ECHO)'), out),
    h('div', { class: 'aiinfo' }, 'DICOM sa odosiela nezmenený – bez anonymizácie a bez úprav. Výsledky AI posiela AI systém späť do PACS sám, bránou sa nesledujú.')]);
}

// ---------- [ZMENA 0.8.0 NÁHĽAD] okno náhľadu štúdie ----------
function openPreview(q, s, onApply) {
  const uid = s.studyUid, e0 = q.ser[uid];
  const st = { list: null, picked: new Set(), cur: 0, auto: true, closed: false, urls: [], thumbs: {}, inst: {}, idx: {}, win: {}, zoom: 1 };
  const left = h('div', { class: 'pv-left' }, h('div', { class: 'muted' }, 'Načítavam série…'));
  const view = h('div', { class: 'pv-view' });
  const foot = h('span', {});
  const root = h('div', { class: 'pv' }, left, view);
  const url = (path, o) => `/api/preview/${path}?pacsId=${q.pacs}&studyUid=${encodeURIComponent(uid)}` + Object.entries(o || {}).map(([k, v]) => v == null ? '' : `&${k}=${encodeURIComponent(v)}`).join('');
  const kindOf = se => ({ SR: 'sr', DOC: 'pdf', KO: 'none', PR: 'none' }[se.modality] || se.kind || 'image');
  const iconOf = se => ({ sr: 'SR', pdf: 'PDF', none: se.modality }[kindOf(se)] || se.modality);
  const imgFetch = async u => {
    const r = await fetch(u, { credentials: 'same-origin' });
    if (!r.ok) { let d = {}; try { d = await r.json(); } catch { } const er = new Error(tr(d.chyba || 'Chyba ') + (d.chyba ? '' : r.status)); er.typ = d.typ; throw er; }
    const b = await r.blob(), o = URL.createObjectURL(b); st.urls.push(o);
    return { url: o, frames: +r.headers.get('X-Frames') || 1, win: (r.headers.get('X-Window') || '').split(';').map(Number) };
  };
  const instances = async se => st.inst[se.seriesUid] ||= (await api('GET', `/preview/instances?pacsId=${q.pacs}&studyUid=${encodeURIComponent(uid)}&seriesUid=${encodeURIComponent(se.seriesUid)}`));
  const count = () => st.list.filter(x => st.picked.has(x.seriesUid)).reduce((a, x) => a + (x.instances || 0), 0);
  const drawFoot = () => { if (st.list) foot.textContent = T('Vybrané série: {a} z {b} ({c} obrázkov)', { a: st.picked.size, b: st.list.length, c: count() }); };

  const drawLeft = () => {
    left.replaceChildren(h('div', { class: 'pv-lh' }, h('span', { class: 'lb', style: 'flex:1' }, T('Série ({a})', { a: st.list.length })),
      h('a', { href: '#', class: 'lnk', onclick: ev => { ev.preventDefault(); st.list.forEach(x => st.picked.add(x.seriesUid)); drawLeft(); drawFoot(); } }, 'všetky'), h('span', { style: 'width:8px;display:inline-block' }),
      h('a', { href: '#', class: 'lnk', onclick: ev => { ev.preventDefault(); st.picked.clear(); drawLeft(); drawFoot(); } }, 'žiadna')),
      ...st.list.map((se, i) => {
        const th = st.thumbs[se.seriesUid];
        const box = h('div', { class: 'pv-th' }, th ? h('img', { src: th, alt: '' }) : h('span', {}, kindOf(se) === 'image' ? '' : iconOf(se)));
        return h('div', { class: 'pv-s' + (i === st.cur ? ' on' : ''), onclick: () => { st.cur = i; drawLeft(); drawView(); } },
          h('input', { type: 'checkbox', checked: st.picked.has(se.seriesUid), 'aria-label': T('Vybrať sériu {a}', { a: se.number }), onclick: ev => ev.stopPropagation(), onchange: ev => { ev.target.checked ? st.picked.add(se.seriesUid) : st.picked.delete(se.seriesUid); drawFoot(); } }),
          box, h('div', {}, h('div', { class: 'pv-sn' }, T('Séria {a}', { a: se.number || '–' }) + ' · ' + se.modality), h('div', { class: 'pv-sd' }, [se.description, se.bodyPart].filter(Boolean).join(' · ')), h('div', { class: 'muted pv-sd' }, kindOf(se) === 'image' ? T('{a} obrázkov', { a: se.instances || '?' }) : (se.instances || 1) + ' ' + tr('objekt') + (kindOf(se) === 'none' ? ' · ' + tr('bez náhľadu') : ''))));
      }));
  };

  let seq = 0;   // zrušenie neaktuálneho vykresľovania
  const drawView = async () => {
    const my = ++seq, se = st.list[st.cur]; if (!se) return;
    view.replaceChildren(h('div', { class: 'muted' }, 'Načítavam…'));
    try {
      let kind = kindOf(se);
      if (kind === 'none') return view.replaceChildren(h('div', { class: 'pv-msg' }, 'Pre tento typ objektu nie je náhľad. Sériu možno vybrať a odoslať.'));
      const ins = (await instances(se)).items; if (my !== seq) return;
      if (!ins.length) return view.replaceChildren(h('div', { class: 'pv-msg' }, 'Séria neobsahuje objekty.'));
      if (kind === 'pdf') return view.replaceChildren(h('iframe', { class: 'pv-pdf', src: url('pdf', { seriesUid: se.seriesUid, sop: ins[0] }), title: 'PDF dokument' }));
      if (kind === 'sr') {
        const tree = await api('GET', `/preview/sr?pacsId=${q.pacs}&studyUid=${encodeURIComponent(uid)}&seriesUid=${encodeURIComponent(se.seriesUid)}&sop=${encodeURIComponent(ins[0])}`); if (my !== seq) return;
        const node = (n, d) => h('div', { class: 'sr-n', style: `margin-left:${d ? 18 : 0}px` }, h('div', { class: 'sr-l' }, h('span', { class: n.children.length && !n.value ? 'sr-h' : 'sr-k' }, n.name ? n.name + (n.value ? ':' : '') : ''), ' ', n.value ? h('span', {}, n.value) : null), n.children.map(c => node(c, d + 1)));
        return view.replaceChildren(h('div', { class: 'pv-sr' }, h('div', { class: 'muted' }, 'Zjednodušený strom hodnôt z objektu SR (čistý text). Zložité SR sa nemusia zobraziť ako vo viewere.'), node(tree, 0)));
      }
      // obraz: posun po sériách, okno/úroveň ťahaním myšou
      const n = ins.length, idx = st.idx[se.seriesUid] ??= Math.floor((n - 1) / 2);
      const img = h('img', { class: 'pv-img', alt: '', draggable: 'false' }), ov1 = h('div', { class: 'pv-ov l' }), ov2 = h('div', { class: 'pv-ov r' });
      const slider = h('input', { type: 'range', min: 1, max: n, value: idx + 1, class: 'pv-rng', 'aria-label': 'Posun obrazov' });
      const pos = h('span', { class: 'mono pv-pos' });
      let timer, busy = 0;
      const show = async () => {
        const i = st.idx[se.seriesUid], t = ++busy;
        pos.textContent = `${i + 1} / ${n}`;
        try {
          const w = st.win[se.seriesUid] || {};
          const r = await imgFetch(url('image', { seriesUid: se.seriesUid, sop: ins[i], max: 640, wc: w.c, ww: w.w })); if (t !== busy || my !== seq) return;
          img.src = r.url; img.style.transform = `scale(${st.zoom})`; if (r.win[1] && !w.w) st.win[se.seriesUid] = { c: r.win[0], w: r.win[1], auto: true };
          ov1.textContent = `${[se.modality, se.description].filter(Boolean).join(' · ')}`; ov2.textContent = `${tr('Séria')} ${se.number}\n${tr('Obraz')} ${i + 1} / ${n}\nW ${Math.round((st.win[se.seriesUid] || {}).w || 0)} · L ${Math.round((st.win[se.seriesUid] || {}).c || 0)}`;
          if (!st.thumbs[se.seriesUid]) { st.thumbs[se.seriesUid] = r.url; drawLeft(); }
        } catch (er) {
          if (t !== busy) return;
          if (er.typ && er.typ !== 'image') { se.kind = er.typ; return drawView(); }
          view.replaceChildren(h('div', { class: 'pv-msg' }, er.message));
        }
      };
      const go = i => { st.idx[se.seriesUid] = Math.max(0, Math.min(n - 1, i)); slider.value = st.idx[se.seriesUid] + 1; clearTimeout(timer); timer = setTimeout(show, 40); };
      slider.addEventListener('input', () => go(+slider.value - 1));
      const stage = h('div', { class: 'pv-stage', tabindex: 0 }, img, ov1, ov2);
      stage.addEventListener('wheel', ev => { ev.preventDefault(); go(st.idx[se.seriesUid] + (ev.deltaY > 0 ? 1 : -1)); }, { passive: false });
      stage.addEventListener('keydown', ev => { if (ev.key === 'ArrowRight' || ev.key === 'ArrowDown') { ev.preventDefault(); go(st.idx[se.seriesUid] + 1); } if (ev.key === 'ArrowLeft' || ev.key === 'ArrowUp') { ev.preventDefault(); go(st.idx[se.seriesUid] - 1); } });
      let drag = null;
      stage.addEventListener('pointerdown', ev => { const w = st.win[se.seriesUid]; if (!w) return; drag = { x: ev.clientX, y: ev.clientY, c: w.c, w: w.w }; stage.setPointerCapture(ev.pointerId); stage.focus(); });
      stage.addEventListener('pointermove', ev => { if (!drag) return; const w = st.win[se.seriesUid]; w.w = Math.max(1, drag.w + (ev.clientX - drag.x) * Math.max(1, drag.w / 300)); w.c = drag.c + (ev.clientY - drag.y) * Math.max(1, drag.w / 300); w.auto = false; clearTimeout(timer); timer = setTimeout(show, 120); });
      stage.addEventListener('pointerup', () => { drag = null; });
      const zoom = d => { st.zoom = Math.max(0.5, Math.min(4, st.zoom + d)); img.style.transform = `scale(${st.zoom})`; zl.textContent = Math.round(st.zoom * 100) + ' %'; };
      const zl = h('span', { class: 'mono', style: 'width:52px;text-align:center' }, Math.round(st.zoom * 100) + ' %');
      view.replaceChildren(stage, h('div', { class: 'pv-bar' }, h('button', { class: 'btn sm', onclick: () => go(st.idx[se.seriesUid] - 1) }, '◂'), slider, h('button', { class: 'btn sm', onclick: () => go(st.idx[se.seriesUid] + 1) }, '▸'), pos,
        h('button', { class: 'btn sm', title: 'Oddialiť', onclick: () => zoom(-0.25) }, '−'), zl, h('button', { class: 'btn sm', title: 'Priblížiť', onclick: () => zoom(0.25) }, '+'),
        h('button', { class: 'btn sm', title: 'Obnoviť okno/úroveň', onclick: () => { delete st.win[se.seriesUid]; st.zoom = 1; zl.textContent = '100 %'; show(); } }, 'Auto')),
        h('div', { class: 'muted pv-hint' }, 'Koleso myši alebo šípky = posun · ťahanie myšou = okno/úroveň (W/L) · len kontrolný náhľad, nie diagnostické zobrazenie'));
      show();
    } catch (er) { if (my === seq) view.replaceChildren(h('div', { class: 'pv-msg' }, er.message)); }
  };

  const close = modal('Náhľad štúdie', [h('div', { class: 'muted', style: 'margin-bottom:8px' }, [pname(s.patientName), s.description, fmtDate(s.studyDate)].filter(Boolean).join(' · ')), root],
    cl => [foot, h('span', { style: 'flex:1' }), h('button', { class: 'btn', onclick: cl }, 'Zavrieť bez zmeny'), h('button', { class: 'btn pri', onclick: () => { apply(); cl(); } }, 'Použiť výber')], { width: 1180 });
  const apply = () => {
    const e = q.ser[uid] ||= { open: false, state: 'ok', list: st.list, picked: new Set(), msg: '' };
    e.list = st.list; e.state = 'ok'; e.picked = new Set(st.picked);
    e.picked.size > 0 ? q.picked.add(uid) : q.picked.delete(uid);
    onApply();
  };
  // načítanie sérií (zároveň záznam o otvorení náhľadu do denníka)
  (async () => {
    try {
      const r = await api('GET', `/preview/open?pacsId=${q.pacs}&studyUid=${encodeURIComponent(uid)}`);
      st.list = r.series; st.auto = r.auto;
      st.picked = new Set(e0 && e0.state === 'ok' ? e0.picked : (q.picked.has(uid) ? st.list.map(x => x.seriesUid) : []));
      if (!st.list.length) return left.replaceChildren(h('div', { class: 'muted' }, 'Zdroj nevrátil žiadne série.'));
      st.cur = Math.max(0, st.list.findIndex(x => kindOf(x) === 'image')); drawLeft(); drawFoot(); drawView();
      // miniatúry ostatných sérií: po jednej, aby sa PACS nezaťažoval
      if (st.auto) for (const [i, se] of st.list.entries()) {
        if (st.closed || !root.isConnected) break;
        if (kindOf(se) !== 'image' || st.thumbs[se.seriesUid]) continue;
        try {
          const ins = (await instances(se)).items; if (!ins.length) continue;
          const r2 = await imgFetch(url('image', { seriesUid: se.seriesUid, sop: ins[Math.floor((ins.length - 1) / 2)], max: 128 }));
          st.thumbs[se.seriesUid] = r2.url; if (root.isConnected) drawLeft();
        } catch (er) { if (er.typ && er.typ !== 'image') { se.kind = er.typ; drawLeft(); } }
      }
    } catch (er) { left.replaceChildren(h('div', { class: 'err' }, er.message)); }
  })();
  const obs = new MutationObserver(() => { if (!root.isConnected) { st.closed = true; st.urls.forEach(URL.revokeObjectURL); obs.disconnect(); } });
  obs.observe(document.body, { childList: true, subtree: true });
}
