'use strict';
/* Administrácia: účastníci, služby, používatelia, server, notifikácie. © 2026 VIAIMAGIA.COM & Claude */
const KINDN = ['ePACS', 'mDEX', 'T3C', 'AI'];
const ROLES = ['Recepcia', 'Laborant', 'Lekár', 'Marketing', 'Admin'];
const KN4 = ['Epacs', 'Mdex', 'T3c', 'Ai'];
const num = v => (v === '' || v == null) ? null : +v;

// ---------- zoznam účastníkov ----------
VIEWS.ucastnici = async main => {
  const insts = await api('GET', '/admin/instances');
  if (!insts.length) return main.append(card('Zoznam účastníkov', h('div', { class: 'muted' }, 'Najprv vytvorte službu v časti „Služby a zdroje“.')));
  const st = S.part ||= { inst: insts[0].inst.id, q: '', origin: '', state: '', page: 0 };
  if (!insts.some(i => i.inst.id === st.inst)) st.inst = insts[0].inst.id;
  const cur = insts.find(i => i.inst.id === st.inst), inst = cur.inst;
  const body = h('div', {});
  main.append(card('Služba', h('div', { class: 'row' }, field('Zoznam patrí službe', sel(insts.map(i => [i.inst.id, `${KINDN[i.inst.kind]} · ${i.inst.name} (` + T('{a} aktívnych', { a: i.active }) + ')']), st.inst, { onchange: e => { st.inst = +e.target.value; st.page = 0; render(); } })))), body);

  const last = cur.last;
  const status = last ? h('span', {}, badge(last.ok ? 'OK' : 'Zamietnuté', last.ok ? 'ok' : 'err'), ' ', fmtTime(last.time), ' · ', last.message) : h('span', { class: 'muted' }, 'Zatiaľ nebola žiadna aktualizácia.');
  const xmlFile = h('input', { type: 'file', accept: '.xml', style: 'display:none', onchange: async e => { const f = e.target.files[0]; if (!f) return; await act(api('POST', `/admin/instances/${inst.id}/upload`, undefined, await f.arrayBuffer())); render(); } });
  const csvFile = h('input', { type: 'file', accept: '.csv,.txt', style: 'display:none', onchange: async e => {
    const f = e.target.files[0]; if (!f) return; const r = await api('POST', `/admin/instances/${inst.id}/csv`, { text: await readText(f) }).catch(x => ({ sprava: x.message, ok: false }));
    toast(r.sprava + (r.chyby?.length ? ' · ' + r.chyby.slice(0, 3).join(' | ') : ''), !r.ok); render(); } });
  main.append(card('Naplnenie zoznamu', [
    h('div', { class: 'muted' }, inst.listUrl ? ['Adresa zoznamu: ', h('span', { class: 'mono' }, inst.listUrl)] : 'Adresa zoznamu nie je nastavená (zadá sa v časti „Služby a zdroje“). Zoznam možno naplniť aj súborom XML, CSV alebo ručne.'),
    status,
    h('div', { class: 'row' },
      h('button', { class: 'btn pri', disabled: !inst.listUrl, onclick: async () => { await act(api('POST', `/admin/instances/${inst.id}/sync`)); render(); } }, 'Aktualizovať teraz'),
      h('button', { class: 'btn', onclick: () => xmlFile.click() }, 'Načítať súbor XML (getae)'), xmlFile,
      h('button', { class: 'btn', onclick: () => csvFile.click() }, 'Import CSV'), csvFile,
      h('a', { class: 'btn', href: `/api/admin/instances/${inst.id}/csv` }, 'Export CSV')),
    h('div', { class: 'muted' }, 'Formát CSV: AE;Názov;Mesto;IP;Port;Aktívny;Poznámka, alebo s hlavičkou (napr. Názov;AE;IP ako v mDEX). IP a port sa dajú doplniť ručne.')]));

  // ručné pridanie
  const m = { ae: inp(''), name: inp(''), city: inp(''), host: inp(''), port: inp('', { type: 'number', min: 1, max: 65535 }), note: inp('') };
  main.append(card('Pridať účastníka ručne', h('div', { class: 'row' }, field('AE Title', m.ae), field('Názov', m.name), field('Mesto', m.city), field('IP / host', m.host), field('Port', m.port, 's'), field('Poznámka', m.note),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', `/admin/instances/${inst.id}/manual`, { ae: m.ae.value, name: m.name.value, city: m.city.value, host: m.host.value, port: num(m.port.value), note: m.note.value, active: true }))) render(); } }, 'Pridať')),
    h('div', { class: 'muted' }, 'Ručné záznamy sa pri synchronizácii nikdy nedeaktivujú.')));

  // tabuľka
  const q = inp(st.q, { placeholder: 'Hľadať názov, mesto, AE…' });
  const tb = h('div', { class: 'tw', style: 'max-height:520px' });
  const pager = h('div', { class: 'row' });
  const load = async () => {
    const r = await api('GET', `/admin/instances/${inst.id}/participants?q=${encodeURIComponent(q.value)}&origin=${st.origin}&state=${st.state}&page=${st.page}`);
    tb.replaceChildren(h('table', {}, h('thead', {}, h('tr', {}, ['AE Title', 'Názov', 'Mesto', 'Adresa', 'Pôvod', 'Stav', ''].map(t => h('th', {}, t)))),
      h('tbody', {}, r.rows.map(p => h('tr', {}, h('td', { class: 'mono' }, p.ae), h('td', {}, p.name), h('td', {}, p.city), h('td', { class: 'mono' }, p.host ? `${p.host}:${p.port ?? ''}` : ''),
        h('td', {}, badge({ List: 'zoznam', Csv: 'CSV', Manual: 'ručne' }[p.origin], p.origin === 'List' ? 'info' : 'warn')), h('td', {}, p.active ? badge(p.accept ? 'aktívny' : 'neprijíma', p.accept ? 'ok' : 'warn') : badge('neaktívny', 'off')),
        h('td', {}, p.origin !== 'List' && [h('button', { class: 'btn sm', onclick: () => editManual(inst.id, p, load) }, 'Upraviť'), ' ', h('button', { class: 'btn sm dng', onclick: async () => { if (ask(T('Odstrániť {a}?', { a: p.ae }))) { await act(api('DELETE', `/admin/instances/${inst.id}/manual/${encodeURIComponent(p.ae)}`)); load(); } } }, 'Zmazať')]))))));
    const pages = Math.ceil(r.total / 100);
    pager.replaceChildren(h('span', { class: 'muted' }, T('Spolu {a}', { a: r.total })), ...(pages > 1 ? [h('button', { class: 'btn sm', disabled: st.page === 0, onclick: () => { st.page--; load(); } }, '‹'), `${st.page + 1}/${pages}`, h('button', { class: 'btn sm', disabled: st.page + 1 >= pages, onclick: () => { st.page++; load(); } }, '›')] : []));
  };
  let tm; q.addEventListener('input', () => { st.q = q.value; st.page = 0; clearTimeout(tm); tm = setTimeout(load, 250); });
  main.append(card('Účastníci', [h('div', { class: 'row' }, field('Hľadať', q),
    field('Pôvod', sel([['', 'Všetci'], ['list', 'Zo zoznamu'], ['manual', 'Ručne / CSV']], st.origin, { onchange: e => { st.origin = e.target.value; st.page = 0; load(); } }), 's'),
    field('Stav', sel([['', 'Všetci'], ['active', 'Aktívni'], ['inactive', 'Neaktívni']], st.state, { onchange: e => { st.state = e.target.value; st.page = 0; load(); } }), 's')), tb, pager]));

  const runs = h('div', { class: 'tw' });
  api('GET', `/admin/instances/${inst.id}/runs`).then(r => runs.replaceChildren(h('table', {}, h('thead', {}, h('tr', {}, ['Čas', 'Výsledok', 'Správa'].map(t => h('th', {}, t)))),
    h('tbody', {}, r.map(x => h('tr', {}, h('td', {}, fmtTime(x.time)), h('td', {}, badge(x.ok ? 'OK' : 'Zamietnuté', x.ok ? 'ok' : 'err')), h('td', {}, x.message)))))));
  main.append(card('História aktualizácií', runs));

  main.append(card('Údržba', h('div', { class: 'row' }, h('button', { class: 'btn dng', onclick: () => clearDb(inst, render) }, 'Vymazať databázu účastníkov…')),
    ));
  load();
};

function editManual(instId, p, reload) {
  const f = { name: inp(p.name), city: inp(p.city), host: inp(p.host || ''), port: inp(p.port ?? '', { type: 'number' }), note: inp(p.note || ''), active: h('input', { type: 'checkbox', checked: p.active }) };
  modal(T('Upraviť {a}', { a: p.ae }), [field('Názov', f.name), field('Mesto', f.city), field('IP / host', f.host), field('Port', f.port), field('Poznámka', f.note), h('label', {}, f.active, ' Aktívny')], close => [
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('PUT', `/admin/instances/${instId}/manual`, { ae: p.ae, name: f.name.value, city: f.city.value, host: f.host.value, port: num(f.port.value), note: f.note.value, active: f.active.checked }))) { close(); reload(); } } }, 'Uložiť')]);
}

function clearDb(inst, done) {
  const manual = h('input', { type: 'checkbox' }), c = inp('', { placeholder: 'VYMAZAŤ' });
  modal(T('Vymazať databázu: {a}', { a: inst.name }), [h('div', {}, 'Odstránia sa účastníci zo zoznamu, história a záznamy aktualizácií. Ďalšia aktualizácia načíta zoznam nanovo.'),
    h('label', {}, manual, ' Vymazať aj ručne pridaných a importovaných z CSV'), field('Na potvrdenie napíšte VYMAZAŤ', c)], close => [
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn dng', onclick: async () => { if (await act(api('POST', `/admin/instances/${inst.id}/clear`, { includeManual: manual.checked, confirm: c.value }))) { close(); done(); } } }, 'Vymazať')]);
}

// ---------- služby a zdroje ----------
VIEWS.sluzby = async main => {
  const [pacs, insts, gen] = await Promise.all([api('GET', '/admin/pacs'), api('GET', '/admin/instances'), api('GET', '/admin/general')]);
  main.append(card('Zdroje (PACS)', [h('table', {}, h('thead', {}, h('tr', {}, ['Názov', 'Adresa', 'AE Title', 'Stav', ''].map(t => h('th', {}, t)))),
    h('tbody', {}, pacs.map(p => h('tr', {}, h('td', {}, p.name), h('td', { class: 'mono' }, `${p.host}:${p.port}`), h('td', { class: 'mono' }, p.ae), h('td', {}, badge(p.active ? 'aktívny' : 'vypnutý', p.active ? 'ok' : 'off')),
      h('td', {}, h('button', { class: 'btn sm', onclick: () => pacsDialog(p) }, 'Upraviť'), ' ', h('button', { class: 'btn sm', onclick: () => act(api('POST', `/admin/pacs/${p.id}/echo`)) }, 'Test spojenia')))))),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => pacsDialog({ id: 0, name: '', host: '', port: 104, ae: '', active: true }) }, 'Pridať PACS'))],
    null));
  main.append(card('Inštancie služieb', [h('table', {}, h('thead', {}, h('tr', {}, ['Služba', 'Typ', 'Adresa', 'Zoznam', 'Stav', ''].map(t => h('th', {}, t)))),
    h('tbody', {}, insts.filter(x => x.inst.kind !== 3).map(({ inst: i }) => h('tr', {}, h('td', {}, instLabel(KN4[i.kind], i.name)), h('td', {}, badge(KINDN[i.kind], 'info')), h('td', { class: 'mono' }, i.mode === 1 ? T('pevná {a}', { a: i.routerHost + ':' + i.routerPort }) : (i.routerHost ? T('zo zoznamu (záloha {a})', { a: i.routerHost + ':' + (i.routerPort ?? '') }) : 'zo zoznamu')),
      h('td', {}, i.listUrl ? (i.listIntervalMin ? T('každých {a} min', { a: i.listIntervalMin }) : 'ručne') : '–'), h('td', {}, badge(i.active ? 'aktívna' : 'vypnutá', i.active ? 'ok' : 'off')),
      h('td', {}, h('button', { class: 'btn sm', onclick: () => instDialog(i) }, 'Upraviť'), ' ', h('button', { class: 'btn sm', onclick: () => act(api('POST', `/admin/instances/${i.id}/echo`)) }, 'Test spojenia')))))),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => instDialog({ id: 0, kind: 0, name: '', callingAe: '', testAe: '', routerHost: '', routerPort: null, mode: 0, listUrl: '', listIntervalMin: 0, active: true }) }, 'Pridať inštanciu')),
    h('div', { class: 'muted' }, 'ePACS: IP a port zo zoznamu. mDEX: IP zo zoznamu, port z inštancie. T3C: IP aj port z inštancie. Režim „pevná adresa“ použije vždy adresu inštancie.')]));

  // [ZMENA 0.8.0 AI] Ciele AI: zoznam s aktiváciou/deaktiváciou, pridanie cieľa a globálny vypínač sekcie „Odoslanie do AI“.
  const feat = await api('GET', '/admin/features');
  const aiRows = insts.filter(x => x.inst.kind === 3);
  const toggle = (on, onchange) => h('label', { class: 'gsw tgl' }, h('input', { type: 'checkbox', checked: on, onchange: e => onchange(e.target.checked, e.target) }), h('span', { class: 'sw' }));
  const gAi = toggle(feat.aiEnabled, async (v, el) => { feat.aiEnabled = v; if (!await act(api('PUT', '/admin/features', feat))) { feat.aiEnabled = !v; el.checked = !v; } });
  main.append(card('Ciele AI (Odoslanie do AI)', [
    h('div', { class: 'row', style: 'align-items:center' }, gAi, h('div', {}, h('b', {}, 'Odoslanie do AI povoliť globálne'), h('div', { class: 'muted' }, 'Po vypnutí zmizne celá sekcia „Odoslanie do AI“ z menu pre všetkých. Ciele a pridelenia ostanú zachované.'))),
    aiRows.length ? h('table', {}, h('thead', {}, h('tr', {}, ['Cieľ', 'Adresa', 'AE title', 'Potvrdenie', 'Aktívny', ''].map(t => h('th', {}, t)))),
      h('tbody', {}, aiRows.map(({ inst: i }) => h('tr', {}, h('td', {}, h('b', {}, i.name)), h('td', { class: 'mono' }, `${i.routerHost}:${i.routerPort}`), h('td', { class: 'mono' }, i.testAe), h('td', {}, i.confirm ? 'áno' : 'nie'),
        h('td', {}, toggle(i.active, async (v, el) => { const r = await act(api('POST', '/admin/instances', { ...i, active: v })); if (!r) el.checked = !v; else i.active = v; })),
        h('td', {}, h('button', { class: 'btn sm', onclick: () => aiDialog(i) }, 'Upraviť'), ' ', h('button', { class: 'btn sm', onclick: () => act(api('POST', `/admin/instances/${i.id}/echo`)) }, 'Test spojenia')))))) : h('div', { class: 'muted' }, 'Zatiaľ nie je nastavený žiadny cieľ AI.'),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => aiDialog({ id: 0, kind: 3, name: '', callingAe: '', testAe: '', routerHost: '', routerPort: 104, mode: 1, listUrl: '', listIntervalMin: 0, active: true, timeoutSec: 60, confirm: true }) }, 'Pridať cieľ AI')),
    h('div', { class: 'muted' }, 'Cieľ AI je pevný DICOM uzol (bez zoznamu účastníkov). Prideľuje sa používateľom v časti „Používatelia a roly“ rovnako ako ePACS, mDEX a T3C.')]));

  const g = { ae: inp(gen.localAe), batch: inp(gen.storeBatch, { type: 'number' }), cache: inp(gen.cacheDir), scp: inp(gen.moveScpPort, { type: 'number' }) };
  main.append(card('Všeobecné nastavenia', [h('div', { class: 'row' }, field('AE Title služby (Calling AE)', g.ae), field('Dávka C-STORE (objekty na spojenie)', g.batch, 's'), field('Priečinok cache', g.cache), field('Port SCP pre C-MOVE (0 = vypnuté)', g.scp, 's')),
    h('div', { class: 'muted' }, 'Štúdie sa najprv stiahnu do cache (C-GET, pri neúspechu C-MOVE na AE služby) a po úspešnom odoslaní sa z nej zmažú. Limity prenosov nie sú.'),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => act(api('PUT', '/admin/general', { localAe: g.ae.value, storeBatch: +g.batch.value, cacheDir: g.cache.value, moveScpPort: +g.scp.value })) }, 'Uložiť'))]));
};

function pacsDialog(p) {
  const f = { name: inp(p.name), host: inp(p.host), port: inp(p.port, { type: 'number' }), ae: inp(p.ae), active: h('input', { type: 'checkbox', checked: p.active }) };
  modal(p.id ? T('Upraviť {a}', { a: p.name }) : 'Nový PACS', [gf('Názov (napr. PACS1)', f.name, 7), gsw('Aktívny', f.active, 5), gf('IP / host', f.host, 6), gf('Port', f.port, 2), gf('AE Title PACS', f.ae, 4)], close => [
    p.id ? h('button', { class: 'btn dng', onclick: async () => { if (ask('Zmazať PACS aj pridelené prístupy?')) { await act(api('DELETE', `/admin/pacs/${p.id}`)); close(); render(); } } }, 'Zmazať') : null,
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', '/admin/pacs', { id: p.id, name: f.name.value, host: f.host.value, port: +f.port.value, ae: f.ae.value, active: f.active.checked }))) { close(); render(); } } }, 'Uložiť')], { grid: true, width: 520 });
}

function instDialog(i) {
  const f = { name: inp(i.name), kind: sel([[0, 'ePACS'], [1, 'mDEX'], [2, 'T3C']], i.kind), calling: inp(i.callingAe, { placeholder: 'prázdne = AE služby' }), test: inp(i.testAe, { placeholder: 'napr. test1.epweb' }),
    mode: sel([[0, 'Podľa zoznamu účastníkov'], [1, 'Pevná adresa routera']], i.mode), host: inp(i.routerHost || ''), port: inp(i.routerPort ?? '', { type: 'number' }),
    url: inp(i.listUrl || '', { placeholder: 'http://192.0.2.10:2388/downloads/getae.xml' }), iv: inp(i.listIntervalMin, { type: 'number', min: 0 }), active: h('input', { type: 'checkbox', checked: i.active }) };
  const prev = h('div', { class: 'gp' });
  const KN = KN4;
  const drawPrev = () => { prev.replaceChildren(h('span', { class: 'gp-l' }, tr('Na tlačidle:')), h('b', { class: 'gp-b' }, instLabel(KN[+f.kind.value] || 'Epacs', f.name.value) || '…')); };
  f.name.addEventListener('input', drawPrev); f.kind.addEventListener('change', drawPrev); drawPrev();
  modal(i.id ? T('Upraviť {a}', { a: i.name }) : 'Nová inštancia', [gf('Popiska (text na tlačidle, napr. (MLN))', f.name, 5), gf('Typ', f.kind, 3), h('div', { class: 'gprev', style: 'grid-column:span 4' }, prev),
    gs('DICOM adresa'), gf('Režim adresy', f.mode, 5), gf('Router IP / host (záloha)', f.host, 4), gf('Router port', f.port, 3),
    gs('Identifikácia (AE)'), gf('Calling AE', f.calling, 4), gf('Testovací AE (C-ECHO)', f.test, 4), gsw('Aktívna', f.active, 4),
    gs('Zoznam účastníkov'), gf('Adresa zoznamu (getae.xml)', f.url, 9), gf('Obnoviť každých (min, 0 = len ručne)', f.iv, 3)], close => [
    i.id ? h('button', { class: 'btn dng', onclick: async () => { if (ask('Zmazať inštanciu, jej zoznam účastníkov a pridelené prístupy?')) { await act(api('DELETE', `/admin/instances/${i.id}`)); close(); render(); } } }, 'Zmazať') : null,
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', '/admin/instances', { id: i.id, kind: +f.kind.value, name: f.name.value, callingAe: f.calling.value, testAe: f.test.value, routerHost: f.host.value, routerPort: num(f.port.value), mode: +f.mode.value, listUrl: f.url.value, listIntervalMin: +f.iv.value || 0, active: f.active.checked, timeoutSec: i.timeoutSec || 60, confirm: i.confirm !== false }))) { close(); render(); } } }, 'Uložiť')], { grid: true, width: 760 });
}

// [ZMENA 0.8.0 AI] Kompaktný dialóg cieľa AI (názov, adresa, port, AE title, Calling AE, časový limit, zapnutý, potvrdenie, test).
function aiDialog(i) {
  const f = { name: inp(i.name), active: h('input', { type: 'checkbox', checked: i.active }), host: inp(i.routerHost || ''), port: inp(i.routerPort ?? 104, { type: 'number' }), ae: inp(i.testAe || '', { placeholder: 'napr. AI1' }),
    calling: inp(i.callingAe || '', { placeholder: 'prázdne = AE služby' }), to: inp(i.timeoutSec ?? 60, { type: 'number', min: 5, max: 600 }), cf: h('input', { type: 'checkbox', checked: i.confirm !== false }) };
  const out = h('span', { class: 'muted' });
  modal(i.id ? T('Upraviť {a}', { a: i.name }) : 'Nový cieľ AI', [gf('Názov (text na tlačidle)', f.name, 8), gsw('Zapnutý', f.active, 4),
    gs('DICOM adresa (pevná)'), gf('Adresa (IP / názov)', f.host, 6), gf('Port', f.port, 2), gf('AE title cieľa (Called AE)', f.ae, 4),
    gs('Spojenie a bezpečnosť'), gf('Calling AE', f.calling, 4), gf('Časový limit (s)', f.to, 3), gsw('Pred odoslaním opýtať potvrdenie', f.cf, 5)], close => [
    i.id ? h('button', { class: 'btn dng', onclick: async () => { if (ask('Zmazať cieľ AI a pridelené prístupy?')) { await act(api('DELETE', `/admin/instances/${i.id}`)); close(); render(); } } }, 'Zmazať') : null,
    h('button', { class: 'btn', onclick: async e => { e.target.disabled = true; out.className = 'muted'; out.textContent = tr('Testujem…');
      try { const r = await api('POST', '/admin/ai/echo', { host: f.host.value, port: num(f.port.value), calledAe: f.ae.value, callingAe: f.calling.value, timeoutSec: +f.to.value || 60 }); out.className = 'okt'; out.textContent = '✓ ' + r.sprava; } catch (x) { out.className = 'err'; out.textContent = '✗ ' + x.message; } e.target.disabled = false; } }, 'Otestovať (C-ECHO)'), out,
    h('span', { style: 'flex:1' }),
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', '/admin/instances', { id: i.id, kind: 3, name: f.name.value, callingAe: f.calling.value, testAe: f.ae.value, routerHost: f.host.value, routerPort: num(f.port.value), mode: 1, listUrl: '', listIntervalMin: 0, active: f.active.checked, timeoutSec: +f.to.value || 60, confirm: f.cf.checked }))) { close(); render(); } } }, 'Uložiť')], { grid: true, width: 700 });
}

// ---------- používatelia ----------
VIEWS.pouzivatelia = async main => {
  const [users, pacs, insts, ldap] = await Promise.all([api('GET', '/admin/users'), api('GET', '/admin/pacs'), api('GET', '/admin/instances'), api('GET', '/admin/ldap')]);
  const pn = Object.fromEntries(pacs.map(p => [p.id, p.name])), inn = Object.fromEntries(insts.map(i => [i.inst.id, (i.inst.kind === 3 ? 'AI · ' : '') + i.inst.name]));
  main.append(card('Používatelia', [h('table', {}, h('thead', {}, h('tr', {}, ['Meno', 'Zobrazené meno', 'Rola', 'Jazyk', 'Zdroj účtu', 'Prístupy (PACS → služba)', 'Stav', ''].map(t => h('th', {}, t)))),
    h('tbody', {}, users.map(({ user: u, access, lang }) => (u.lang = lang, h('tr', {}, h('td', {}, u.username), h('td', {}, u.display), h('td', {}, badge(u.role, 'info')), h('td', {}, (I18N.langs.find(x => x[0] === lang) || ['', '–'])[1]), h('td', {}, u.source === 'ldap' ? 'AD/LDAP' : 'lokálny'),
      h('td', {}, access.length ? access.map(a => badge(`${pn[a.pacsId] ?? '?'} → ${inn[a.instanceId] ?? '?'}`, 'off')).flatMap(b => [b, ' ']) : h('span', { class: 'muted' }, u.role === 'Marketing' ? 'nepoužíva odosielanie' : 'žiadne')),
      h('td', {}, badge(u.active ? 'aktívny' : 'vypnutý', u.active ? 'ok' : 'off')), h('td', {}, h('button', { class: 'btn sm', onclick: () => userDialog(u, access, pacs, insts) }, 'Upraviť'))))))),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => userDialog({ id: 0, username: '', display: '', role: 'Recepcia', active: true, source: 'local' }, [], pacs, insts) }, 'Pridať používateľa'))]));

  main.append(card('Roly a oprávnenia', h('table', { class: 'matrix' }, h('thead', {}, h('tr', {}, ['Oprávnenie', ...ROLES].map(t => h('th', {}, t)))),
    h('tbody', {}, [['Hľadať štúdie a odosielať', 1, 1, 1, 0, 1], ['Obľúbení a naposledy (vlastné)', 1, 1, 1, 0, 1], ['Fronta: vlastné prenosy', 1, 1, 1, 0, 1], ['Denník: vlastné záznamy', 1, 1, 1, 1, 1], ['Denník: celý a export', 0, 0, 0, 1, 1],
      ['Zoznam účastníkov, služby, používatelia, server, notifikácie', 0, 0, 0, 0, 1]].map(r => h('tr', {}, h('td', {}, r[0]), r.slice(1).map(v => h('td', {}, v ? '✓' : '–'))))))));

  // [ZMENA 0.8.0 AI] Konfigurovateľné oprávnenia rolí: odoslanie do AI a náhľad štúdií (správca má vždy; výnimku možno nastaviť pri používateľovi).
  const feat = await api('GET', '/admin/features');
  const rbox = (map, r) => h('input', { type: 'checkbox', checked: r === 'Admin' ? true : !!map[r], disabled: r === 'Admin', 'aria-label': r, onchange: e => { map[r] = e.target.checked; } });
  main.append(card('Oprávnenia rolí: AI a náhľad (nastaviteľné)', [h('table', { class: 'matrix' }, h('thead', {}, h('tr', {}, ['Oprávnenie', ...ROLES].map(t => h('th', {}, t)))),
      h('tbody', {}, [['Odoslať do AI', feat.roleAi], ['Náhľad štúdií', feat.rolePreview]].map(([t, m]) => h('tr', {}, h('td', {}, t), ROLES.map(r => h('td', {}, rbox(m, r))))))),
    h('div', { class: 'muted' }, 'Globálne vypínače sú v časti Služby a inštancie (AI) a Server (náhľad). Pri konkrétnom používateľovi možno oprávnenie prepísať.'),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => act(api('PUT', '/admin/features', feat)) }, 'Uložiť oprávnenia'))]));

  const L = ldap.s, l = { en: h('input', { type: 'checkbox', checked: L.enabled }), srv: inp(L.server), port: inp(L.port, { type: 'number' }), sec: sel([[0, 'LDAPS (SSL/TLS)'], [1, 'StartTLS'], [2, 'Bez šifrovania']], L.security),
    base: inp(L.baseDn), bind: inp(L.bindDn), pw: inp('', { type: 'password', placeholder: ldap.hasPassword ? '(uložené – ponechať)' : '' }), attr: inp(L.userAttribute), skip: h('input', { type: 'checkbox', checked: L.skipCertificateCheck }),
    groups: h('textarea', { class: 'in', placeholder: 'jedna skupina na riadok: Skupina=Rola\nPACS-Lekari=Lekár' }) };
  l.groups.value = L.groups.map(g => `${g.group}=${g.role}`).join('\n');
  const collect = () => ({ enabled: l.en.checked, server: l.srv.value, port: +l.port.value, security: +l.sec.value, skipCertificateCheck: l.skip.checked, baseDn: l.base.value, bindDn: l.bind.value, bindPassword: l.pw.value, userAttribute: l.attr.value || 'sAMAccountName',
    groups: l.groups.value.split('\n').map(x => x.trim()).filter(Boolean).map(x => { const [g, r] = x.split('='); return { group: (g || '').trim(), role: (r || '').trim() }; }) });
  main.append(card('Prihlasovanie cez AD/LDAP (voliteľné)', [h('div', { class: 'muted' }, 'Lokálne účty fungujú vždy. Prístupy (PACS → služba) pre účty z adresára nastavíte po ich prvom prihlásení.'),
    h('label', {}, l.en, ' Povoliť prihlásenie cez AD/LDAP'), h('div', { class: 'row' }, field('Server', l.srv), field('Port', l.port, 's'), field('Zabezpečenie', l.sec)),
    h('div', { class: 'row' }, field('Base DN', l.base), field('Atribút mena', l.attr, 's')), h('div', { class: 'row' }, field('Servisný účet (DN, voliteľný)', l.bind), field('Heslo servisného účtu', l.pw)),
    h('label', {}, l.skip, ' Neoverovať certifikát servera (nezabezpečené; radšej nahrajte CA v „Server a SSL“)'), field('Skupina AD → rola', l.groups),
    h('div', { class: 'row' }, h('button', { class: 'btn pri', onclick: () => act(api('PUT', '/admin/ldap', collect())) }, 'Uložiť'),
      h('button', { class: 'btn', onclick: () => { const u = inp(''), p = inp('', { type: 'password' }); modal('Test prihlásenia cez AD/LDAP', [h('div', { class: 'muted' }, 'Najprv uložte nastavenia.'), field('Meno', u), field('Heslo', p)], close => [h('button', { class: 'btn', onclick: close }, 'Zavrieť'), h('button', { class: 'btn pri', onclick: () => act(api('POST', '/admin/ldap/test', { username: u.value, password: p.value })) }, 'Skúsiť')]); } }, 'Test prihlásenia'))]));
};

function userDialog(u, access, pacs, insts) {
  const f = { name: inp(u.username, { disabled: !!u.id }), disp: inp(u.display), role: sel(ROLES.map(r => [r, r]), u.role), lang: sel([['', '(podľa výberu pri prihlásení)'], ...I18N.langs], u.lang || ''),
    ai: sel([['', 'Podľa roly'], ['1', 'Povolené'], ['0', 'Zakázané']], u.aiPerm == null ? '' : (u.aiPerm ? '1' : '0')), pv: sel([['', 'Podľa roly'], ['1', 'Povolený'], ['0', 'Zakázaný']], u.previewPerm == null ? '' : (u.previewPerm ? '1' : '0')), pw: inp('', { type: 'password', autocomplete: 'new-password', placeholder: u.id ? '(ponechať súčasné)' : 'aspoň 10 znakov' }), active: h('input', { type: 'checkbox', checked: u.active }) };
  const has = new Set(access.map(a => `${a.pacsId}:${a.instanceId}`));
  const boxes = {};
  const matrix = h('table', { class: 'matrix' }, h('thead', {}, h('tr', {}, [h('th', {}, 'PACS'), ...insts.map(i => h('th', {}, (i.inst.kind === 3 ? 'AI · ' : '') + i.inst.name))])),
    h('tbody', {}, pacs.map(p => h('tr', {}, h('td', {}, p.name), insts.map(i => { const k = `${p.id}:${i.inst.id}`; return h('td', {}, boxes[k] = h('input', { type: 'checkbox', checked: has.has(k), 'aria-label': `${p.name} → ${i.inst.name}` })); })))));
  modal(u.id ? T('Upraviť {a}', { a: u.username }) : 'Nový používateľ', [h('div', { class: 'row' }, field('Používateľské meno', f.name), field('Zobrazené meno', f.disp)), h('div', { class: 'row' }, field('Rola', f.role), field('Jazyk rozhrania', f.lang), field('Heslo', f.pw)), h('div', { class: 'row' }, field('Odoslanie do AI', f.ai), field('Náhľad štúdií', f.pv)),
    h('label', {}, f.active, ' Aktívny'), h('div', { class: 'lb' }, 'Prístup – ktorý PACS môže posielať do ktorej služby'), pacs.length && insts.length ? h('div', { class: 'tw' }, matrix) : h('div', { class: 'muted' }, 'Najprv vytvorte zdroje a služby.')], close => [
    u.id ? h('button', { class: 'btn dng', onclick: async () => { if (ask(T('Zmazať používateľa {u}?', { u: u.username }))) { await act(api('DELETE', `/admin/users/${u.id}`)); close(); render(); } } }, 'Zmazať') : null,
    h('button', { class: 'btn', onclick: close }, 'Zrušiť'),
    h('button', { class: 'btn pri', onclick: async () => {
      const acc = Object.entries(boxes).filter(([, b]) => b.checked).map(([k]) => { const [a, b] = k.split(':'); return { pacsId: +a, instanceId: +b }; });
      if (await act(api('POST', '/admin/users', { id: u.id, username: f.name.value, display: f.disp.value, role: f.role.value, active: f.active.checked, password: f.pw.value || null, access: acc, lang: f.lang.value, aiPerm: f.ai.value === '' ? null : f.ai.value === '1', previewPerm: f.pv.value === '' ? null : f.pv.value === '1' }))) { close(); render(); } } }, 'Uložiť')]);
}

// ---------- server a SSL ----------
VIEWS.server = async main => {
  const s = await api('GET', '/admin/server');
  const feat = await api('GET', '/admin/features');
  const port = inp(s.port, { type: 'number' });
  const fwBox = h('input', { type: 'checkbox', checked: s.firewall }), fw = h('label', {}, fwBox, ' Spravovať pravidlo firewallu (pri zmene portu sa prepíše samo)');
  main.append(card('Server', [h('div', { class: 'row' }, field('Port (HTTPS)', port, 's'), fw, h('button', { class: 'btn', onclick: async () => {
      const np = +port.value, r = await act(api('PUT', '/admin/server/port', { port: np, manageFirewall: fwBox.checked }));
      if (r && ask(T('Port bol uložený. Reštartovať službu teraz? Po reštarte bude web na novom porte {p}.', { p: np }))) {
        await act(api('POST', '/admin/server/restart'));
        setTimeout(() => { location.href = `${location.protocol}//${location.hostname}:${np}/`; }, 7000);
      } } }, 'Uložiť port'),
    h('button', { class: 'btn dng', onclick: async () => { if (ask('Reštartovať službu? Prebiehajúce prenosy sa obnovia po štarte.')) await act(api('POST', '/admin/server/restart')); } }, 'Reštartovať službu')),
    h('div', { class: 'muted' }, 'Zmena portu a prvé zapnutie HTTPS sa prejavia po reštarte. Výmena certifikátu platí ihneď.')]));

  const c = s.cert;
  // [ZMENA 0.8.0 NÁHĽAD] Vypínač a limity náhľadu štúdií (zaťaženie zdrojového PACS).
  const pv = { en: h('input', { type: 'checkbox', checked: feat.previewEnabled }), auto: h('input', { type: 'checkbox', checked: feat.previewAutoThumbs }), conc: inp(feat.previewConcurrency, { type: 'number', min: 1, max: 8 }),
    max: inp(feat.previewMaxImages, { type: 'number' }), min: inp(feat.previewCacheMin, { type: 'number' }), mb: inp(feat.previewCacheMb, { type: 'number' }) };
  main.append(card('Náhľad štúdií', [h('label', {}, pv.en, ' Povoliť náhľad štúdií (hlavný vypínač)'),
    h('div', { class: 'muted' }, 'Po vypnutí zmizne ikona oka a brána nesiahne na PACS kvôli náhľadu. Výber sérií v tabuľke ostáva. Zmena platí ihneď, bez reštartu služby.'),
    h('div', { class: 'row' }, field('Súbežné načítania', pv.conc, 's'), field('Max. obrazov na sériu', pv.max, 's'), field('Cache náhľadu (min.)', pv.min, 's'), field('Max. veľkosť cache (MB)', pv.mb, 's')),
    h('label', {}, pv.auto, ' Načítať miniatúry sérií automaticky (vypnuté = šetrí PACS pri veľkých štúdiách)'),
    h('div', {}, h('button', { class: 'btn pri', onclick: () => act(api('PUT', '/admin/features', { ...feat, previewEnabled: pv.en.checked, previewAutoThumbs: pv.auto.checked, previewConcurrency: +pv.conc.value, previewMaxImages: +pv.max.value, previewCacheMin: +pv.min.value, previewCacheMb: +pv.mb.value })) }, 'Uložiť'))]));

  main.append(card('SSL certifikát', [c ? h('div', { class: 'kv' }, [['Subjekt', c.subject], ['Vydavateľ', c.issuer], ['Platí do', fmtTime(c.notAfter) + ' ' + T('(zostáva {a} dní)', { a: c.daysLeft })], ['Názvy DNS', (c.dnsNames || []).join(', ') || '–'], ['Odtlačok', c.thumbprint], ['Typ', c.selfSigned ? 'self-signed' : 'podpísaný']].map(([k, v]) => [h('span', { class: 'muted' }, k), h('span', { class: k === 'Odtlačok' ? 'mono' : '' }, v)]))
    : h('div', { class: 'err' }, 'HTTPS nie je zapnuté. Nahrajte certifikát alebo vytvorte self-signed a reštartujte službu.')]));

  const pfx = h('input', { type: 'file', accept: '.pfx,.p12' }), pw = inp('', { type: 'password' });
  main.append(card('Nahrať certifikát (PFX)', h('div', { class: 'row' }, field('Súbor PFX / P12', pfx), field('Heslo', pw), h('button', { class: 'btn pri', onclick: async () => {
    if (!pfx.files[0]) return toast('Vyberte súbor.', true);
    if (await act(api('POST', '/admin/server/cert/pfx', { fileName: pfx.files[0].name, dataBase64: await toB64(pfx.files[0]), password: pw.value }))) render(); } }, 'Nahrať'))));

  const host = inp(location.hostname), dns = inp('', { placeholder: 'ďalšie názvy oddelené čiarkou' });
  const csrOut = h('textarea', { class: 'in', readonly: true, style: 'display:none' }), pem = h('textarea', { class: 'in', placeholder: '-----BEGIN CERTIFICATE-----' });
  main.append(card('Vytvoriť certifikát', [h('div', { class: 'row' }, field('Názov servera (DNS)', host), field('Ďalšie názvy', dns),
    h('button', { class: 'btn', onclick: async () => { const r = await act(api('POST', '/admin/server/cert/csr', { hostname: host.value, dns: dns.value.split(',').map(x => x.trim()).filter(Boolean) })); if (r) { csrOut.value = r.data.csr; csrOut.style.display = ''; } } }, 'Vytvoriť žiadosť (CSR)'),
    h('button', { class: 'btn', onclick: async () => { if (ask('Self-signed certifikát vyvolá v prehliadačoch upozornenie. Pokračovať?')) if (await act(api('POST', '/admin/server/cert/selfsigned', { hostname: host.value }))) render(); } }, 'Self-signed')),
    csrOut, s.pendingCsr && h('div', { class: 'muted' }, 'Čaká sa na podpísaný certifikát k vytvorenej žiadosti. Vložte ho nižšie (PEM).'), pem,
    h('div', {}, h('button', { class: 'btn pri', onclick: async () => { if (await act(api('POST', '/admin/server/cert/import', { pem: pem.value }))) render(); } }, 'Importovať podpísaný certifikát'))]));

  const ca = h('input', { type: 'file', accept: '.crt,.cer,.pem' });
  main.append(card('Dôveryhodné certifikačné autority (aj staršie interné)', [h('div', { class: 'muted' }, 'Používajú sa pri overovaní SMTP servera, AD/LDAP a adresy zoznamu, ak ich certifikát nepodpísala verejná autorita.'),
    s.trusted.length ? h('table', {}, h('thead', {}, h('tr', {}, ['Subjekt', 'Platí do', ''].map(t => h('th', {}, t)))), h('tbody', {}, s.trusted.map(t => h('tr', {}, h('td', {}, t.subject), h('td', {}, fmtTime(t.notAfter)),
      h('td', {}, h('button', { class: 'btn sm dng', onclick: async () => { await act(api('DELETE', `/admin/server/trust/${t.thumbprint}`)); render(); } }, 'Odstrániť')))))) : h('div', { class: 'muted' }, 'Žiadne nahrané autority.'),
    h('div', { class: 'row' }, field('Pridať certifikát CA', ca), h('button', { class: 'btn', onclick: async () => { if (!ca.files[0]) return toast('Vyberte súbor.', true); if (await act(api('POST', '/admin/server/trust', { fileName: ca.files[0].name, dataBase64: await toB64(ca.files[0]) }))) render(); } }, 'Pridať'))]));
  VIEWS_LOG(main);
};

function VIEWS_LOG(main) {
  const pre = h('pre', { class: 'mono', style: 'max-height:360px;overflow:auto;white-space:pre-wrap;font-size:12px' }, 'Načítavam…');
  const load = async () => { const r = await api('GET', '/admin/log?lines=300'); pre.textContent = r.text || tr('(log je zatiaľ prázdny)'); pre.scrollTop = pre.scrollHeight; };
  main.append(card('Log služby', [h('div', { class: 'muted' }, 'Posledné záznamy (štarty, prihlásenia, prenosy, chyby). Neobsahuje údaje o pacientoch.'), pre,
    h('div', { class: 'row' }, h('button', { class: 'btn', onclick: load }, 'Obnoviť'), h('a', { class: 'btn', href: '/api/admin/log/download' }, 'Stiahnuť celý log'))]));
  load().catch(() => { pre.textContent = tr('Log sa nepodarilo načítať.'); });
}

// ---------- notifikácie ----------
VIEWS.notifikacie = async main => {
  const r = await api('GET', '/admin/smtp'), S0 = r.s;
  const f = { en: h('input', { type: 'checkbox', checked: S0.enabled }), host: inp(S0.host), port: inp(S0.port, { type: 'number' }), sec: sel([[1, 'STARTTLS'], [2, 'SSL/TLS'], [0, 'Bez šifrovania']], S0.security),
    skip: h('input', { type: 'checkbox', checked: S0.skipCertificateCheck }), legacy: h('input', { type: 'checkbox', checked: S0.legacyTls }), nm: h('input', { type: 'checkbox', checked: S0.allowNameMismatch }), user: inp(S0.username, { autocomplete: 'off' }), pw: inp('', { type: 'password', autocomplete: 'new-password', placeholder: r.hasPassword ? '(uložené – ponechať)' : '' }),
    from: inp(S0.fromAddress, { placeholder: 'studie@nemocnica.example' }), fname: inp(S0.fromName), to: h('textarea', { class: 'in', placeholder: 'jedna adresa na riadok' }),
    e1: h('input', { type: 'checkbox', checked: S0.onTransferError }), e2: h('input', { type: 'checkbox', checked: S0.onSyncFailure }), e3: h('input', { type: 'checkbox', checked: S0.onCertExpiring }), e4: h('input', { type: 'checkbox', checked: S0.onTransferOk }) };
  f.to.value = S0.recipients.join('\n');
  const collect = () => ({ enabled: f.en.checked, host: f.host.value, port: +f.port.value, security: +f.sec.value, skipCertificateCheck: f.skip.checked, legacyTls: f.legacy.checked, allowNameMismatch: f.nm.checked, username: f.user.value, password: f.pw.value, fromAddress: f.from.value, fromName: f.fname.value,
    recipients: f.to.value.split('\n').map(x => x.trim()).filter(Boolean), onTransferError: f.e1.checked, onSyncFailure: f.e2.checked, onCertExpiring: f.e3.checked, onTransferOk: f.e4.checked });
  main.append(card('SMTP server', [h('label', {}, f.en, ' Posielať e-mailové notifikácie'), h('div', { class: 'row' }, field('Server', f.host), field('Port', f.port, 's'), field('Zabezpečenie', f.sec)),
    h('label', {}, f.skip, ' Neoverovať certifikát servera (nezabezpečené; radšej nahrajte CA v „Server a SSL“)'),
    h('label', {}, f.legacy, ' Režim pre staršie servery: povoliť TLS 1.0 a 1.1 (Windows ich musí tiež dovoliť)'),
    h('label', {}, f.nm, ' Prijať certifikát bez názvu servera (staré interné certifikáty), ak ho podpísala nahraná CA'),
    h('div', { class: 'row' }, field('Používateľ', f.user), field('Heslo', f.pw)), h('div', { class: 'row' }, field('Adresa odosielateľa', f.from), field('Meno odosielateľa', f.fname))]));
  main.append(card('Udalosti a príjemcovia', [h('div', { class: 'row' }, ...[[f.e1, 'Chyba prenosu'], [f.e2, 'Zlyhanie synchronizácie zoznamu'], [f.e3, 'Blížiaca sa expirácia certifikátu'], [f.e4, 'Úspešný prenos']].map(([c, t]) => h('label', {}, c, ' ' + t))),
    field('Príjemcovia notifikácií', f.to), h('div', { class: 'muted' }, 'Správy neobsahujú údaje o pacientoch.'),
    h('div', { class: 'row' }, h('button', { class: 'btn pri', onclick: () => act(api('PUT', '/admin/smtp', collect())) }, 'Uložiť'),
      h('button', { class: 'btn', onclick: () => { const to = inp('', { placeholder: 'prázdne = všetci príjemcovia' }); modal('Skúšobný e-mail', [h('div', { class: 'muted' }, 'Odošle sa podľa aktuálne vyplnených hodnôt (bez uloženia).'), field('Komu', to)], close => [h('button', { class: 'btn', onclick: close }, 'Zavrieť'), h('button', { class: 'btn pri', onclick: () => act(api('POST', '/admin/smtp/test', { settings: collect(), to: to.value })) }, 'Odoslať')]); } }, 'Skúšobný e-mail'))]));
};
