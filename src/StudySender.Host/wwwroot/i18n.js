'use strict';
/* [ZMENA 0.6.0 JAZYKY] Preklady rozhrania. Zdrojový text je slovenský (je zároveň kľúčom); chýbajúci preklad = slovenský text.
   Jazyk sa volí na prihlasovacej stránke (uloží sa v prehliadači) a prideľuje sa konkrétnemu používateľovi (profil).
   Názov aplikácie sa neprekladá. © 2026 VIAIMAGIA.COM & Claude */
const I18N = {
  langs: [['sk', 'Slovenčina'], ['cs', 'Čeština'], ['en', 'English'], ['pl', 'Polski'], ['hu', 'Magyar'], ['de', 'Deutsch']],
  locales: { sk: 'sk-SK', cs: 'cs-CZ', en: 'en-GB', pl: 'pl-PL', hu: 'hu-HU', de: 'de-DE' },
  cur: 'sk', dict: {},
  add(lang, d) { this.dict[lang] = Object.assign(this.dict[lang] || {}, d); },
  has(l) { return this.langs.some(x => x[0] === l); },
  // Jazyk z prehliadača, ak je podporovaný (prvé použitie).
  guess() { const n = (navigator.language || 'sk').slice(0, 2).toLowerCase(); return this.has(n) ? n : 'sk'; },
  set(l) { this.cur = this.has(l) ? l : 'sk'; try { localStorage.setItem('ss.lang', this.cur); } catch { } document.documentElement.lang = this.cur; },
  init() { let l = null; try { l = localStorage.getItem('ss.lang'); } catch { } this.set(l && this.has(l) ? l : this.guess()); },
};
// Šablóny s premennými v kľúčoch ({a}, {b}…) sa na neznámy text aplikujú ako regulárne výrazy (správy zo servera).
const _tpl = {};
function _tpls(l) {
  if (_tpl[l]) return _tpl[l];
  const d = I18N.dict[l] || {}; const out = [];
  for (const k of Object.keys(d)) if (/\{[a-z]\}/.test(k)) out.push([new RegExp('^' + k.replace(/[.*+?^$()|[\]\\]/g, '\\$&').replace(/\{[a-z]\}/g, '(.*?)') + '$', 's'), d[k]]);
  return _tpl[l] = out;
}
// Preklad jedného textu (zachová medzery na okrajoch).
function tr(s) {
  if (I18N.cur === 'sk' || typeof s !== 'string' || !s) return s;
  const d = I18N.dict[I18N.cur]; if (!d) return s;
  if (s in d) return d[s];
  const t = s.trim(); if (t !== s && t in d) return s.slice(0, s.indexOf(t)) + d[t] + s.slice(s.indexOf(t) + t.length);
  if (s.includes(' · ')) { const parts = s.split(' · '), tp = parts.map(x => tr(x)); if (tp.some((x, i) => x !== parts[i])) return tp.join(' · '); }
  for (const [rx, tpl] of _tpls(I18N.cur)) { const m = rx.exec(s); if (m) return tpl.replace(/\{([a-z])\}/g, (_, c) => { const v = m[c.charCodeAt(0) - 96]; return v === undefined ? '' : tr(v); }); }
  return s;
}
// Šablóna s premennými: T('Nájdených: {n}', { n: 3 }). Slovenčina používa šablónu priamo.
function T(tpl, vars) { return tr(tpl).replace(/\{(\w+)\}/g, (_, k) => vars && vars[k] !== undefined ? vars[k] : ''); }
// Slovenské tvary podľa počtu (1 / 2–4 / 5+) – každý tvar sa prekladá samostatne.
const plural = (n, one, few, many) => tr(n === 1 ? one : n >= 2 && n <= 4 ? few : many);
const fmtLocale = () => I18N.locales[I18N.cur] || 'sk-SK';
I18N.init();
const ask = s => confirm(tr(s));
