'use strict';
const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const img = p => p ? `/img?p=${encodeURIComponent(p)}` : '';
const splash = (id, skin = 0) => id ? img(`/lol-game-data/assets/v1/champion-splashes/${id}/${id * 1000 + skin}.jpg`) : '';
// Telefon uygulamasının içindeysek titreşim ve yeniden bağlanma yerel taraftan yapılır.
const iosBridge = window.webkit?.messageHandlers?.lot;
const inApp = !!(window.LoTNative || iosBridge);
const native = msg => window.LoTNative ? window.LoTNative.post(JSON.stringify(msg)) : iosBridge?.postMessage(msg);
const norm = s => s.toLocaleLowerCase('tr').normalize('NFD').replace(/[^a-z0-9ı]/g, '').replace(/ı/g, 'i');

let S = { connected: false, phase: 'None' };   // bilgisayardan gelen durum
let D = null;                                   // şampiyonlar, rünler, büyüler, sıralar
let presets = [];
let by = { champ: {}, perk: {}, style: {}, spell: {} };
let online = false, needPair = false;
let tab = 'play', receivedAt = 0;
let picked = 0, pickedMode = '';                // telefonda dokunulan ama henüz sunucudan dönmeyen şampiyon
let spellOpen = -1; // açık olan küçük büyü penceresi: 0 = D, 1 = F
let runeChamp = 0, draft = null, dirty = false, suggestions = [], suggestKey = '';
let sheetActions = [];

const POS = { TOP: 'Üst', JUNGLE: 'Orman', MIDDLE: 'Orta', BOTTOM: 'Alt', UTILITY: 'Destek', FILL: 'Hepsi' };
const cs = () => S.phase === 'ChampSelect' ? S.cs : null;
let slotAt = -1, slotKey = ''; // Tam Gaz'da açık olan seçim: 0 birinci, 1 ikinci
/** Tam Gaz seçimini şampiyon seçimi gibi gösterir; aynı şampiyon, rün ve kostüm sayfaları çalışır. */
function edit() {
  const q = S.phase === 'Lobby' && !S.search?.isCurrentlyInQueue ? S.lobby?.quick : null;
  if (!q || slotAt < 0 || !D) return null;
  const s = q.slots[slotAt] || { champion: 0, pos: '', skin: 0, spells: [0, 0], runes: null };
  return { quick: true, mode: 'quick', phase: '', selected: s.champion, champion: s.champion, skin: s.skin, spells: s.spells, runes: s.runes, position: LANES.includes(s.pos) ? s.pos : '',
    queueId: S.lobby.queueId, myTeam: [], theirTeam: [], bans: [], pickable: q.pool || D.champions.map(x => x.id).filter(i => i < 3000), skins: q.skins[s.champion] || null };
}
const stage = () => cs() || edit();
function openSlot(i) {
  slotAt = i; tab = i < 0 ? 'play' : 'champs'; draft = null; dirty = false; picked = 0; spellOpen = -1; finding = false; $('q').value = ''; slotKey = '';
  document.querySelector('main').scrollTop = 0; render();
}

// ---------- bağlantı ----------
let ws, retry, lastMsg = 0, lostAt = 0;
// Telefon-bilgisayar gidiş dönüş süresi: yanıtlar sırayla gelir, son üç ölçümün ortancası gösterilir.
let asked = [], pings = [], skew = 0; // skew: bilgisayar saatiyle telefon saati arasındaki fark
function ask() { asked.push(performance.now()); ws.send('.'); }
function answered() {
  if (!asked.length) return;
  pings = [...pings.slice(-2), performance.now() - asked.shift()];
  showPing();
}
function showPing() {
  const el = $('ping'); if (!el) return;
  const ms = online && pings.length ? Math.max(1, Math.round([...pings].sort((a, b) => a - b)[pings.length >> 1])) : 0;
  el.textContent = ms ? (ms > 999 ? '999+' : ms) + ' ms' : '';
  el.className = ms > 250 ? 'bad' : ms > 100 ? 'mid' : '';
}
// Yanıtsız kalan istek ekranı kilitlemesin: süresi dolunca bırakılır.
function send(url, body, ms = 10000) {
  const stop = new AbortController(); setTimeout(() => stop.abort(), ms);
  return fetch(url, body === undefined ? { signal: stop.signal } : { method: 'POST', body: JSON.stringify(body), signal: stop.signal });
}
async function pair() {
  const token = location.hash.slice(1);
  if (!token) return false;
  const r = await send('/api/pair', { token }, 5000);
  return r.ok;
}
async function loadStatic() {
  const r = await send('/api/static');
  if (r.status === 401) return 401;
  const j = await r.json();
  presets = j.presets || [];
  D = j.data;
  if (D) {
    const map = a => Object.fromEntries((a || []).map(x => [x.id, x]));
    by = { champ: map(D.champions), perk: map(D.perks), style: map(D.styles), spell: map(D.spells) };
    D.champions.sort((a, b) => a.name.localeCompare(b.name, 'tr'));
    D.champions.forEach(c => c.key = norm(c.name) + ' ' + norm(c.alias || ''));
  }
  return 200;
}
async function connect() {
  clearTimeout(retry);
  try {
    // Kod yenilendiyse adresteki anahtar çerezden günceldir, o yüzden önce onu dene.
    await pair();
    if (await loadStatic() === 401) { needPair = true; online = false; if (inApp) native({ cmd: 'reset' }); return render(); }
    needPair = false;
    const mine = ws = new WebSocket(`ws://${location.host}/ws`);
    mine.onopen = () => { if (mine !== ws) return mine.close(); online = true; lastMsg = Date.now(); asked = []; pings = []; render(); ask(); };
    mine.onmessage = e => { if (mine === ws) onMessage(JSON.parse(e.data)); };
    mine.onclose = () => { if (mine === ws) lost(); };
    setTimeout(() => { if (mine === ws && mine.readyState === 0) { ws = null; mine.close(); lost(); } }, 5000);
  } catch { lost(); }
}
function lost() {
  if (online || !lostAt) lostAt = Date.now();
  online = false; ws = null; render();
  clearTimeout(retry); retry = setTimeout(connect, 1500);
}
async function onMessage(m) {
  lastMsg = Date.now();
  if (m.type === 'pong') { if (m.now) skew = m.now - Date.now(); return answered(); }
  if (m.type === 'static') { await loadStatic(); return render(); }
  const now = performance.now();
  if (held) { held = [m, now]; return; }
  if (S.phase === 'ReadyCheck') {
    const r = m.ready;
    if (m.phase === 'ReadyCheck' && r?.playerResponse === 'None' && okAt && now - okAt < 1500) r.playerResponse = 'Accepted'; // tuşa basıldı, LoL'ün yanıtı yolda
    if (r?.playerResponse === 'Accepted') okAt ||= now;
    // Son kabul eden sensen LoL seçimi 0,3 saniyede açıyor; kabul animasyonu yarıda kalmasın diye seçim ekranı onu bekler.
    const wait = m.phase === 'ChampSelect' && $('mr') && !document.hidden && !calm.matches ? OK_MS - (now - (okAt ||= now)) : 0;
    if (wait > 0) {
      S.ready = { ...S.ready, playerResponse: 'Accepted', state: 'EveryoneReady' };
      held = [m, now];
      setTimeout(() => { const h = held; held = null; apply(...h); }, wait);
      return;
    }
  }
  apply(m, now);
}
const OK_MS = 1250; // kabul animasyonunun süresi
let okAt = 0, held = null;
function apply(m, at) {
  const old = S; S = m; receivedAt = at;
  if (S.phase !== 'ReadyCheck') okAt = 0;
  transition(old);
  if (tab === 'play' && !S.cs && !old.lobby !== !S.lobby) go(render); else render();
}
setInterval(() => {
  if (!ws || ws.readyState !== 1) return;
  if (Date.now() - lastMsg > 12000) { const w = ws; ws = null; w.close(); return lost(); }
  ask();
}, 2000);
// Telefon kilitten dönünce beklemeden yeniden bağlan.
let hiddenAt = 0;
document.addEventListener('visibilitychange', () => {
  if (document.hidden) { hiddenAt = Date.now(); return; }
  if (!ws || ws.readyState !== 1) connect();
  else if (Date.now() - hiddenAt > 8000) { const w = ws; ws = null; w.close(); connect(); } // bildirimden dönüldü: beklemeden güncel durum
  else { lastMsg = Date.now() - 9000; ask(); }
});
addEventListener('hashchange', connect);

function transition(old) {
  const was = old.phase === 'ChampSelect' ? old.cs : null, now = cs();
  if (S.phase === 'ReadyCheck' && old.phase !== 'ReadyCheck') { tab = 'play'; closeSheet(); buzz([300, 120, 300, 120, 300]); }
  // Rün sayfası sekmeye basılmadan arkada hazırlanır, açılırken takılmasın.
  if (now && !was) { setTimeout(() => { if (cs() && D && tab !== 'runes') renderRunes(cs()); }, 1500); board = finding = false; closeSheet(); tab = 'champs'; $('q').value = ''; picked = 0; spellOpen = -1; }
  if (!S.lobby) roleSlot = 'first';
  if (inChat() ? ['ReadyCheck', 'ChampSelect', 'Reconnect'].includes(S.phase) || view === 'lobby' && !S.lobby?.chat : S.lobby || !['None', 'GameStart', 'InProgress', 'WaitingForStats', 'PreEndOfGame', 'EndOfGame'].includes(S.phase)) view = '';
  const word = S.lobby?.chat?.at(-1); if (word && !word.mine && view !== 'lobby' && old.lobby?.chat && word.id !== old.lobby.chat.at(-1)?.id) buzz([120]);
  if (S.chat?.unread > (old.chat?.unread ?? 99)) buzz([120]);
  if ((view === 'chats' || chatId() || homeTab === 2 && pagerEl) && !document.hidden && !sending && (S.chat?.last !== old.chat?.last || Date.now() - chatAt > 5000)) loadChat();
  if (S.lobby || ['GameStart', 'InProgress', 'ChampSelect'].includes(S.phase)) homeTab = 0, pageTops = [0, 0, 0]; // dönünce ana sayfadan başla
  if (S.invites?.some(i => !old.invites?.some(o => o.id === i.id))) buzz([200, 100, 200]);
  if (!now && was) { tab = 'play'; closeSheet(); }
  if (picked && now?.selected === picked) picked = 0; // LoL aldı; bundan sonra bilgisayardaki değişiklik de görünsün
  const e = now ? null : edit();
  if (!e && slotAt >= 0) { slotAt = -1; draft = null; dirty = false; }
  if (e && e.selected !== picked && picked) return;
  if (!now) { dealKey = ''; picked = 0; pickedMode = ''; if (was) { draft = null; dirty = false; } return; }
  if (now.mode !== pickedMode) {
    picked = 0; pickedMode = now.mode; board = locking = false;
    if (now.mode === 'ban' || now.mode === 'pick') { buzz([200, 100, 200]); tab = 'champs'; $('q').value = ''; finding = false; document.querySelector('.reveal')?.remove(); }
  }
  if (was && !now.bench) reveals(was, now);
  if (incoming(now) && !incoming(was)) buzz([200, 100, 200]);
  if (now.locked && was && !was.locked) { lockFx(now.champion, false); if (!now.bench) tab = 'runes'; } // ARAM'da sıradaki iş sıradan değiştirmek
}
const buzz = p => { try { if (inApp) native({ cmd: 'buzz', strong: p.length > 3 }); else navigator.vibrate?.(p); } catch { /* desteklenmiyor */ } };

// ---------- komut ----------
let chain = Promise.resolve(), locking = false;
function act(name, body = {}, ok) {
  const run = async () => {
    try {
      const r = await send('/api/do/' + name, body, name === 'dodge' ? 45000 : 10000);
      const j = await r.json().catch(() => null);
      if (!r.ok) { if (r.status !== 507) toast(j?.error || 'Olmadı, tekrar dene.', true); return { error: r.status }; }
      if (ok) toast(ok);
      return { data: j };
    } catch { toast('Bilgisayara ulaşılamadı.', true); return { error: 0 }; }
  };
  if (name === 'accept' || name === 'decline') return run(); // süreli: önceki işin bitmesini beklemez
  return chain = chain.then(run);
}
async function lockIn(c) {
  if (locking) return;
  const id = choice(c), ban = c.mode === 'ban';
  locking = true; render();
  const r = await act('lock', { id, mode: c.mode });
  if (r.error !== undefined) locking = false; // olduysa tik, sıra değişip kaybolana dek yeşil kalır
  else setTimeout(() => { if (locking) { locking = false; render(); } }, 1500);
  render();
  if (ban && r.error === undefined) lockFx(id, true);
}
/** Listede zaten yüklü olan küçük görsel hemen görünür; büyük görsel yetişince üstüne açılır. */
const fxArt = id => `<img class="soft" src="${img(by.champ[id]?.squarePortraitPath)}" alt=""><img class="art" src="${splash(id)}" alt="">`;
const fxFace = id => `<img class="fxface" src="${img(by.champ[id]?.squarePortraitPath)}" alt="">`;
// Diğerlerinin kilitlediği şampiyonlar sırayla, kısa bir bantla görünür. Dokunmayı engellemez.
let revealQ = [], revealing = false;
function reveals(was, now) {
  for (const [k, side] of [['myTeam', 'us'], ['theirTeam', 'them']])
    now[k].forEach(p => {
      const o = was[k].find(x => x.cell === p.cell);
      if (!p.me && p.done && p.champion && !(o?.done && o.champion)) revealQ.push({ id: p.champion, side, role: POS[p.position.toUpperCase()] ? p.position.toUpperCase() : '' });
    });
  if (!revealing) nextReveal();
}
function nextReveal() {
  const c = cs(), r = c && c.mode !== 'ban' && c.mode !== 'pick' && revealQ.shift(); // sıra sendeyken listenin üstünü kapatma
  revealing = !!r;
  if (!r) { revealQ = []; return; }
  if (document.getElementById('lockfx')) { revealQ.unshift(r); return void setTimeout(nextReveal, 400); }
  const el = document.createElement('div');
  el.className = 'reveal ' + r.side;
  el.style.top = $('head').getBoundingClientRect().bottom + 'px';
  el.innerHTML = `${fxArt(r.id)}<b>${fxFace(r.id)}${r.role ? roleImg(r.role, true) : ''}${esc(by.champ[r.id]?.name)}</b>`;
  document.body.append(el);
  setTimeout(() => { el.remove(); nextReveal(); }, revealQ.length > 2 ? 900 : 1500);
}
// ---------- sıra ve rol değiştirme ----------
const swapsOf = c => (c?.myTeam || []).filter(p => !p.me).flatMap(p => [['order', p.swapOrder], ['role', p.swapRole], ['champ', p.swapChamp]].filter(x => x[1]).map(([kind, w]) => ({ p, kind, ...w })));
const incoming = c => swapsOf(c).find(w => w.state === 'RECEIVED');
const mate = p => esc(p.friend?.name || by.champ[p.champion || p.intent]?.name || POS[p.position.toUpperCase()] || 'Takım arkadaşın');
function renderAsk(c) {
  const w = incoming(c) || swapsOf(c).find(x => x.state === 'SENT');
  if (!w) return put($('ask'), '');
  const got = w.state === 'RECEIVED', what = w.kind === 'champ' ? 'şampiyon takası' : w.kind === 'order' ? `${w.p.order ? w.p.order + '. ' : ''}sıra` : `${POS[w.p.position.toUpperCase()] || ''} rolü`;
  const b = (act, text, cls) => `<button class="${cls}" data-swap="${w.id}" data-kind="${w.kind}" data-act="${act}">${text}</button>`;
  put($('ask'), `<div class="${got ? 'got' : ''}" data-k="${w.kind}${w.id}${w.state}"><span><b>${mate(w.p)}</b>${got ? w.kind === 'champ' ? 'şampiyonunla takas istiyor' : `${what} karşılığında değişmek istiyor` : `${what} istendi`}</span>${got ? b('decline', 'Hayır', '') + b('accept', 'Değiş', 'yes') : b('cancel', 'Vazgeç', '')}</div>`);
}
const arrows = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 9h15l-4.500-4.500M20 15H5l4.500 4.500"/></svg>';
function swapSheet(cell) {
  const p = cs()?.myTeam.find(x => x.cell === cell); if (!p) return;
  const me = cs().myTeam.find(x => x.me), pos = x => x?.position.toUpperCase();
  const face = (kind, x) => `<i>${kind === 'champ' ? champImg(x?.champion) : kind === 'order' ? x?.order || '?' : POS[pos(x)] ? roleImg(pos(x), true) : '?'}</i>`;
  const opt = (kind, w, label) => w?.state === 'AVAILABLE' ? [{ label, wide: kind === 'champ', html: `<span class="trade">${face(kind, me)}${arrows}${face(kind, p)}</span>`, run: () => act('swap', { kind, id: w.id, act: 'request' }) }] : [];
  sheet(by.champ[p.champion || p.intent]?.name || POS[p.position.toUpperCase()] || 'Takım arkadaşın', '', [
    ...opt('champ', p.swapChamp, 'Şampiyon takası iste'), ...opt('order', p.swapOrder, 'Sıra iste'), ...opt('role', p.swapRole, 'Rol iste')]);
}
function lockFx(id, ban) {
  document.getElementById('lockfx')?.remove();
  const el = document.createElement('div');
  el.id = 'lockfx'; if (ban) el.className = 'ban';
  el.innerHTML = `${fxArt(id)}<div>${fxFace(id)}<b>${esc(by.champ[id]?.name)}</b><span>${ban ? 'Yasaklandı' : 'Kilitlendi'}</span></div>`;
  document.body.append(el);
  setTimeout(() => el.remove(), 1250);
}
let toastTimer;
function toast(text, bad, icon) {
  const t = $('toast'); t.replaceChildren();
  if (icon) { const i = new Image(); i.src = icon; i.alt = ''; t.append(i); }
  const s = document.createElement('span'); s.textContent = text; t.append(s);
  t.className = 'show' + (bad ? ' bad' : icon ? ' small' : '');
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), bad ? 4000 : icon ? 1400 : 1800);
}
// ---------- çizim ----------
const cache = new WeakMap();
function put(el, html) {
  if (cache.get(el) === html) return;
  cache.set(el, html);
  const t = document.createElement('template'); t.innerHTML = html;
  morph(el, t.content);
}
function morph(from, to) {
  const a = [...from.childNodes], b = [...to.childNodes];
  b.forEach((n, i) => {
    const o = a[i];
    if (!o) return from.append(n);
    if (o.nodeName !== n.nodeName || o.dataset?.k !== n.dataset?.k) return o.replaceWith(n);
    if (n.nodeType !== 1) { if (o.data !== n.data) o.data = n.data; return; }
    if (n.nodeName === 'IMG' && o.getAttribute('src') !== n.getAttribute('src')) o.removeAttribute('data-bad');
    const seen = n.nodeName === 'IMG' && o.classList.contains('in') && o.getAttribute('src') === n.getAttribute('src'); // yüklenmiş görsel yeniden çizimde kaybolmasın
    for (const x of [...o.attributes]) if (!n.hasAttribute(x.name) && x.name !== 'data-bad') o.removeAttribute(x.name);
    for (const x of n.attributes) if (o.getAttribute(x.name) !== x.value + (seen && x.name === 'class' ? ' in' : '')) o.setAttribute(x.name, x.value + (seen && x.name === 'class' ? ' in' : ''));
    morph(o, n);
  });
  a.slice(b.length).forEach(x => x.remove());
}
document.addEventListener('error', e => { if (e.target.nodeName === 'IMG') e.target.setAttribute('data-bad', ''); }, true);
document.addEventListener('load', e => { if (e.target.classList?.contains('art')) e.target.classList.add('in'); }, true);

const ICON = {
  add: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="10" cy="8" r="4"/><path d="M3 20c.7-4 3.200-6 7-6 1.500 0 2.800.3 3.900.9M18.500 14v7M15 17.500h7"/></svg>',
  play: '<path d="M7 4.5v15l12-7.5z"/>', champs: '<circle cx="12" cy="8" r="4"/><path d="M4.5 20c.8-4 3.700-6 7.500-6s6.700 2 7.500 6"/>',
  runes: '<path d="M12 3l7 9-7 9-7-9z"/><path d="M12 8.500l2.700 3.500-2.700 3.500L9.300 12z"/>', skins: '<path d="M8 4l4 2.500L16 4l5 4-2.500 3.500L17 10.500V20H7v-9.500l-1.500 1L3 8z"/>'
};
const COLOR = { 8000: '#e0bd78', 8100: '#ee5a5a', 8200: '#9fa8ff', 8300: '#4fc3d6', 8400: '#8fd67c' };
let lastTab = '';
const champImg = id => `<img src="${img(by.champ[id]?.squarePortraitPath)}" alt="${esc(by.champ[id]?.name)}" loading="lazy" decoding="async">`;

// Ad yazısı: hazır font değil, kendi çizdiğimiz harfler.
const LOGO = `<svg viewBox="0 0 256 47" role="img" aria-label="League Away"><defs><linearGradient id="lg" gradientUnits="userSpaceOnUse" x1="0" y1="3" x2="0" y2="38"><stop stop-color="#fff0c4"/><stop offset=".55" stop-color="#ecc06a"/><stop offset="1" stop-color="#c98a35"/></linearGradient></defs>
  <g stroke="url(#lg)"><path d="M5 5V34H19M23.500 25H40.500A8.500 8.500 0 1 0 38 31M62 16.500V34M84 16.500V35a8 8 0 0 1-15 3.500M92 16.500V26a7.500 7.500 0 0 0 15 0M107 16.500V34M115 25H132A8.500 8.500 0 1 0 129.500 31"/><circle cx="53.500" cy="25" r="8.500"/><circle cx="75.500" cy="25" r="8.500"/></g><g transform="translate(72)"><g stroke="#f4efff"><path d="M74 34L86 5L98 34M105 16.500L111 34L118 18L125 34L131 16.500M155 16.500V34M163 16.500L171.500 34M180 16.500L168 43.500"/><circle cx="146.500" cy="25" r="8.500"/></g><path class="gem" d="M86 21.500l3.600 5-3.600 5-3.600-5z"/></g></svg>`;
function render() {
  const c = stage();
  const usable = online && !needPair;
  const gaming = !c && S.connected && ['GameStart', 'InProgress'].includes(S.phase); // oyunda süre ve profil
  const tabs = c ? [['champs', 'Şampiyon'], ['runes', 'Rünler'], ['skins', 'Kostüm']].filter(t => t[0] !== 'runes' || !c.noRunes) : [['play', 'Oyna']]; // seçim dışında tek sayfa var, alt çubuk gerekmez
  if (!tabs.some(t => t[0] === tab)) tab = tabs[0][0];
  const shown = usable ? tab : 'play', at = tabs.findIndex(t => t[0] === shown);
  $('head').hidden = usable && gaming && !view;
  if (usable && c) put($('tabs'), tabs.map(([k, n]) => `<button data-tab="${k}" data-k="${k}" class="${k === tab ? 'on' : ''}" aria-label="${n}"><svg viewBox="0 0 24 24" aria-hidden="true">${ICON[k]}</svg></button>`).join('') + `<i style="transform:translate3d(${at * 100}%,0,0)"></i>`);
  for (const k of ['play', 'champs', 'runes', 'skins']) $(k).hidden = k !== shown;
  const inPlay = usable && shown === 'play' && S.connected, game = inPlay && gaming && !view;
  $('bg').className = game ? 'game' : '';
  backdrop(game && S.game?.champion ? (S.game.art ? img(S.game.art) : splash(S.game.champion)) : inPlay && !view && S.lobby && ['Lobby', 'Matchmaking'].includes(S.phase) ? img(`${GM}${PARTY[mapOf(D?.queues.find(q => q.id === S.lobby.queueId)).id]}/img/parties-background.jpg`) : '');
  renderHead(c, usable);
  if (cs() || !usable) renderAsk(usable ? c : null); else renderInvite();
  if ($('flist')) { if (usable && S.friends) put($('flist'), friendList()); else closeSheet(); }
  if (shown === 'play') { playBar = ''; renderPlay(usable); put($('bar'), playBar); }
  else put($('bar'), '');
  if (!renderDock(usable && shown === 'play') && !c) put($('tabs'), '');
  if (shown === 'champs') renderChamps(c);
  if (shown === 'runes') renderRunes(c);
  if (shown === 'skins') renderSkins(c); else { skinAt = ''; peek = 0; }
  renderPill(usable ? c : null, shown);
  if (shown !== lastTab) {
    const el = $(shown), old = tabs.findIndex(t => t[0] === lastTab);
    el.style.setProperty('--dir', old > at ? -1 : 1);
    el.classList.remove('enter'); void el.offsetWidth; el.classList.add('enter');
    setTimeout(() => el.classList.remove('enter'), 1000);
    lastTab = shown;
  }
}

/** Bu maçta olup son 10 maçta da karşılaştığın yabancılar; adın rengi şu anki tarafı. */
const knownRows = list => list?.length ? `<div class="known" data-k="known">${list.map(p => `<button class="${p.side}" data-k="${esc(p.name)}" data-view="${p.game}">${p.champion ? champImg(p.champion) : ''}<b>${esc(p.name)}</b><span>${p.ago === 1 ? 'önceki maçta' : p.ago + ' maç önce'} ${p.mate ? 'takımındaydı' : 'rakibindi'}</span></button>`).join('')}</div>` : '';
function inGame() {
  const g = S.game || {}, q = D?.queues.find(x => x.id === g.queueId);
  const mode = g.queueId === 3140 ? 'Antrenman modu' : g.queueId >= 3100 && g.queueId < 3200 ? 'Özel oyun' : q?.description || q?.name || '';
  return `<div class="ingame" data-k="game">${chatBtn()}${profileBtn()}<div class="dial"><svg viewBox="0 0 200 200" aria-hidden="true"><circle cx="100" cy="100" r="96"/><circle id="hand" cx="100" cy="100" r="96"/></svg><div class="clock" id="gtime"></div></div>
    <h1>${g.loading ? 'Oyun yükleniyor' : 'Oyunda'}</h1>${mode ? `<p>${esc(mode)}</p>` : ''}${knownRows(g.known)}</div>`;
}

/** Bütün ekranın arkasındaki görsel; boşsa sade zemin. */
function backdrop(src) {
  const bg = $('bg');
  if (bg.dataset.src === src) return;
  bg.dataset.src = src;
  for (const old of bg.children) { old.classList.remove('on'); setTimeout(() => old.remove(), 600); }
  if (!src) return;
  const i = new Image(); i.alt = '';
  i.onload = () => { if (bg.dataset.src === src) { bg.append(i); void i.offsetWidth; i.classList.add('on'); } };
  i.src = src;
}

function headline(c) {
  if (c.phase === 'GAME_STARTING') return ['Oyun başlıyor', ''];
  if (c.mode === 'ban') return ['Yasaklama sende', 'ban'];
  if (c.mode === 'pick') return [c.cards ? 'Kartını seç' : 'Seçim sende', 'pick'];
  if (c.locked) return [`${by.champ[c.champion]?.name || 'Şampiyon'} hazır`, ''];
  const n = c.myTeam.find(p => p.me)?.order;
  if (c.next) return ['Sıradaki sensin', ''];
  if (n) return [n + '. sırada seçiyorsun', ''];
  if (c.phase === 'PLANNING') return ['Ne oynayacağını göster', ''];
  return ['Sıranı bekliyorsun', ''];
}
function renderHead(c, usable) {
  const h = $('head');
  if (!c || !usable) {
    h.className = '';
    put(h, `<div class="status"><b class="brand">${LOGO}</b><span id="ping"></span><span class="dotline ${usable && S.connected ? 'on' : ''}" role="img" aria-label="${usable && S.connected ? 'LoL bağlı' : 'LoL bağlı değil'}"></span></div>`);
    return showPing();
  }
  if (c.quick) {
    const art = choice(c), L = S.lobby;
    h.className = 'live quick';
    put(h, `${art ? `<img class="hero" data-k="h${art}" src="${splash(art)}" alt="">` : '<img class="hero" data-k="h0" data-bad alt="">'}<div class="shade" data-k="s"></div>
      <div class="status"><button class="back" data-slotopen="-1" aria-label="Lobiye dön"><svg viewBox="0 0 24 24"><path d="M15 5l-7 7 7 7"/></svg></button><b>${esc(by.champ[art]?.name) || 'Şampiyon seç'}</b><span id="ping"></span></div>
      <div class="rolebar">${LANES.map(k => `<button class="${c.position === k ? 'on' : ''}" data-qpos="${k}" aria-label="${POS[k]}${first(L, k) ? ', öncelikli' : ''}">${roleImg(k, c.position === k)}${first(L, k) ? STAR : ''}</button>`).join('')}</div>`);
    return showPing();
  }
  const [text, cls] = headline(c);
  h.className = 'live ' + cls;
  const art = choice(c) || c.champion;
  const banRow = b => `<div class="bans">${[...Array(Math.max(b.length, c.phase === 'PLANNING' || !c.hasBans ? 0 : 5))].map((_, i) => `<div class="x">${b[i] ? champImg(b[i]) : ''}</div>`).join('')}</div>`;
  const tint = tints(c);
  const team = (t, b, k) => `<div class="side ${k}">${banRow(b)}<div class="team">${t.map(p => `<div class="slot${p.me ? ' me' : ''}${p.turn ? ' turn' : ''}${!p.champion && p.intent ? ' hint' : ''}${p.friend ? ` buddy" style="--f:${tint[p.cell]}` : ''}">${p.champion || p.intent ? champImg(p.champion || p.intent) : ''}</div>`).join('')}</div></div>`;
  const alone = c.myTeam.length < 2 && !c.theirTeam.length; // antrenman

  put(h, `${art ? `<img class="hero" data-k="h${art}" src="${splash(art)}" alt="">` : '<img class="hero" data-k="h0" data-bad alt="">'}<div class="shade" data-k="s"></div>
    <div class="status"><b>${esc(text)}</b><span id="ping"></span><span class="clock" id="clock"></span>${c.phase === 'GAME_STARTING' ? '' : '<button class="out" data-dodge aria-label="Seçimden çık"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button>'}</div><div class="time"><i id="timebar"></i></div>
    ${alone ? '' : `<button class="teams" data-board aria-label="İki takımı göster">${team(c.myTeam, c.myBans, 'us')}${team(c.theirTeam, c.theirBans, 'them')}</button>`}`);
  tick(); showPing();
}
function tick() {
  const c = cs(), el = $('clock');
  if (el && c) {
    const s = c.msLeft < 0 ? '' : Math.max(0, Math.ceil((c.msLeft - (performance.now() - receivedAt)) / 1000));
    if (el.textContent !== String(s)) el.textContent = s;
    const f = c.msLeft < 0 || !c.msTotal ? 1 : Math.min(1, Math.max(0, (c.msLeft - (performance.now() - receivedAt)) / c.msTotal));
    $('timebar').style.transform = `scaleX(${f})`;
    $('head').classList.toggle('hurry', s !== '' && s <= 10 && (c.mode === 'ban' || c.mode === 'pick'));
  }
  const g = $('gtime');
  if (g) {
    const t = S.game?.startedAt ? Math.max(0, (Date.now() + skew - S.game.startedAt) / 1000) : -1;
    g.textContent = t < 0 ? '' : t < 3600 ? mmss(t) : `${Math.floor(t / 3600)}:${mmss(t % 3600).padStart(5, '0')}`;
    $('hand').style.strokeDashoffset = t < 0 ? 452 : 603 * (1 - t % 60 / 60);
    $('hand').parentNode.classList.toggle('spin', t < 0);
  }
  const q = $('qtime');
  if (q && S.search) { const t = Math.floor(S.search.timeInQueue + (performance.now() - receivedAt) / 1000); q.textContent = mmss(t); }
}
setInterval(tick, 250);
const mmss = t => `${Math.floor(t / 60)}:${String(Math.floor(t % 60)).padStart(2, '0')}`;

const empty = (t, p, extra = '', top = '') => `<div class="empty">${top}<h1>${t}</h1>${p ? `<p class="muted">${p}</p>` : ''}${extra}</div>`;
const waiting = (t, p, extra) => empty(t, p, extra, '<div class="pulse" aria-hidden="true"><i></i><i></i><img src="/icon.png" alt=""></div>');

// Maç bulundu ekranı: iki yarım kristal birleşir, dış çizgi kalan süredir; kabulde yeşil, rette kırmızı kilitlenir.
// İskelet bir kez çizilir; süreyi, yazıları ve hâli readyPlay LoL'den gelen duruma göre değiştirir.
const READY = `<section class="mr" data-k="mr" id="mr" aria-label="Maç kabul ekranı"><div class="mr-head" aria-live="polite"><h1></h1><p></p></div><div class="mr-gem" aria-hidden="true"><div class="mr-flash"></div><svg viewBox="0 0 270 270"><defs><linearGradient id="mrg" x1="0" y1="0" x2="0" y2="1"><stop stop-color="#fff0c4"/><stop offset="1" stop-color="#b98a3e"/></linearGradient></defs><g class="mr-outer"><path class="mr-track" d="M135 9L261 135L135 261L9 135Z"/><path class="mr-time" pathLength="1" d="M135 9L261 135L135 261L9 135Z"/></g><g class="mr-core"><path class="mr-half l" d="M130 42L42 130Q37 135 42 140L130 228V204L66 140Q61 135 66 130L130 66Z"/><path class="mr-half r" d="M140 42L228 130Q233 135 228 140L140 228V204L204 140Q209 135 204 130L140 66Z"/></g></svg><div class="mr-num"></div><svg class="mr-mark y" viewBox="0 0 24 24"><path pathLength="1" d="M5 12.5l4.5 4.5L19 7.5"/></svg><svg class="mr-mark n" viewBox="0 0 24 24"><path pathLength="1" d="M7 7l10 10M17 7L7 17"/></svg></div><div class="mr-actions"><button class="big alt" data-do="decline" aria-label="Reddet"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button><button class="big" data-do="accept">Kabul et</button></div></section>`;
const READY_SEC = 10; // LoL'ün kabul süresi
let readyOn = false;
async function readyPlay() {
  if (readyOn) return;
  readyOn = true;
  let gone = 0, el;
  const text = (q, t) => { const e = el.querySelector(q); if (e.textContent !== t) e.textContent = t; };
  while (S?.phase === 'ReadyCheck' && (el = $('mr'))) {
    const now = performance.now(), a = S.ready?.playerResponse, open = !S.ready || S.ready.state === 'InProgress';
    // Süre LoL'ün saatinden akar; ekran geç açılsa da kalan süreden başlar, geri sıçramaz.
    const real = (S.ready?.timer || 0) + (now - receivedAt) / 1000;
    gone = Math.max(real, Math.min(gone, real + 1)); // bir saniyeden çok geriye düştüyse bu yeni bir karşılaşmadır
    const left = Math.max(0, READY_SEC - gone), n = String(Math.ceil(left));
    const m = a === 'Declined' ? 'declined' : a === 'Accepted' ? (S.ready.state === 'EveryoneReady' ? 'ready' : 'accepted')
      : gone > READY_SEC + 1.5 ? 'expired' : left <= 3 ? 'urgent' : 'count'; // LoL biraz geç kapatabiliyor, tuşlar o ana dek açık kalsın
    const queue = D?.queues.find(q => q.id === S.lobby?.queueId)?.description || '';
    const [title, desc] = { accepted: ['Kabul edildi', 'Diğer oyuncular bekleniyor'], ready: ['Herkes hazır', 'Şampiyon seçimi açılıyor'], declined: ['Reddedildi', queue], expired: ['Süre doldu', queue] }[m] || ['Maç bulundu', queue];
    const look = `mr ${m === 'accepted' || m === 'ready' ? 'mr-ok' : m === 'declined' || m === 'expired' ? 'mr-red' : m === 'urgent' ? 'mr-urgent' : ''}`.trim();
    if (el.className !== look) el.className = look;
    const num = el.querySelector('.mr-num');
    if (num.textContent !== n) { if (num.textContent && !calm.matches) num.animate([{ transform: 'scale(1.16)' }, { transform: 'none' }], { duration: 450, easing: 'cubic-bezier(.2,.8,.2,1)' }); num.textContent = n; }
    text('h1', title); text('p', desc);
    el.querySelector('.mr-time').style.strokeDashoffset = look === 'mr' || m === 'urgent' ? 1 - left / READY_SEC : 0;
    const off = !open || !['count', 'urgent'].includes(m);
    el.querySelectorAll('button').forEach(b => { if (b.disabled !== off) b.disabled = off; });
    await new Promise(requestAnimationFrame);
  }
  readyOn = false;
}

function renderPlay(usable) {
  const el = $('play');
  if (needPair) return put(el, empty('Bağlantı kodunu gir', '', '<div class="codeform"><input id="code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" placeholder="000000" aria-label="Bağlantı kodu"></div>'));
  if (!usable) return put(el, waiting('Bilgisayar aranıyor', 'Aynı Wi-Fi’da olmalısınız.', inApp && Date.now() - lostAt > 6000 ? '<div class="codeform"><button class="big alt" data-native="start">Ağda yeniden ara</button></div>' : ''));
  if (S.reopening) return put(el, waiting('LoL yeniden açılıyor', ''));
  if (!S.connected) return put(el, waiting('LoL kapalı', 'Bilgisayarda LoL’ü aç.'));
  const p = S.phase;
  if (p === 'ReadyCheck') return put(el, READY), readyPlay();
  if (p === 'ChampSelect') return put(el, waiting('Şampiyon seçimi yükleniyor', ''));
  if (inChat()) return put(el, home());
  if (p === 'GameStart' || p === 'InProgress') return put(el, view ? home() : inGame()), tick();
  if (p === 'Reconnect') return put(el, waiting('Oyundan düştün', 'Bilgisayarın başına geç.'));
  if (p === 'WaitingForStats' || p === 'PreEndOfGame' || p === 'EndOfGame') return put(el, home(empty('Oyun bitti', '')));
  const L = S.lobby;
  if (!L) return put(el, home());
  if (p === 'Matchmaking' || S.search?.isCurrentlyInQueue) {
    return put(el, `<div class="ready">${chatBtn()}<div class="radar"><i></i><i></i><i></i><div class="clock" id="qtime"></div><h1>Maç aranıyor</h1></div>
      <button class="big alt" data-do="cancel">Aramayı durdur</button>${autoBtn()}${lobbyTalk()}</div>`), tick();
  }
  const queue = D?.queues.find(q => q.id === L.queueId), name = L.practice ? 'Antrenman modu' : L.custom ? 'Özel oyun' : queue?.description || 'Lobi';
  const pen = S.search?.penalty || 0;
  const roles = !L.positions || (L.first && L.first !== 'UNSELECTED'), full = L.members >= L.maxMembers && L.maxMembers >= 5;
  const one = L.first === 'FILL' || full || L.force && first(L, L.first); // LoL bu durumlarda ikinci koridoru sormuyor
  const me = L.party?.[0] || { name: '', icon: 0, level: 0, frame: 'border-1' }, rest = (L.party || []).slice(1);
  if (one || !roles) roleSlot = 'first';
  const other = roleSlot === 'first' ? '' : L.first, cur = roleSlot === 'first' ? L.first : L.second;
  const slot = (n, v) => `<button class="rslot ${n} ${roleSlot === n ? 'on' : ''}" data-rs="${n}" aria-label="${n === 'first' ? 'Birinci' : 'İkinci'} rol: ${POS[v] || 'seçilmedi'}">${POS[v] ? roleImg(v, roleSlot === n) : '<i>+</i>'}</button>`;
  put(el, `<div class="lobby">${chatBtn()}<h1><img src="${img(GM + mapOf(queue).icon)}" alt="">${esc(name)}</h1>
    ${!L.teams ? `<div class="self">${medal(me)}${nick(me)}</div>` : S.friends ? `<button class="go invite" data-k="inv" data-invites>${ICON.add}Arkadaş davet et</button>` : ''}
    ${L.positions ? `<div class="rslots">${slot('first', L.first)}${roles && !one ? slot('second', L.second) : ''}</div>
    <div class="rolebar">${Object.keys(POS).map(k => `<button class="${cur === k ? 'on' : ''}" data-role="${roleSlot}" data-v="${k}" aria-label="${POS[k]}" ${k !== 'FILL' && (k === other || roleSlot === 'second' && L.force && L.scarce?.length && !first(L, k)) ? 'disabled' : ''}>${roleImg(k, cur === k)}${L.force && first(L, k) ? STAR : ''}</button>`).join('')}</div>` : ''}
    ${L.quick ? duo(L, full) : ''}${L.scarce?.length && (L.quick || L.positions && L.force) ? `<div class="prio" data-k="prio">${STAR}<span>Öncelikli</span>${L.scarce.filter(k => POS[k]).map(k => roleImg(k, true)).join('')}</div>` : ''}
    ${L.teams ? squads(L) : ''}
    ${L.maxMembers > 1 && !L.custom ? `<div class="party">${Array.from({ length: Math.min(4, L.maxMembers - 1) }, (_, i) => rest[i]
      ? `<div class="mate" data-k="m">${medal(rest[i])}${nick(rest[i])}${L.positions ? `<span>${[rest[i].first, rest[i].second].filter(v => POS[v]).map(v => roleImg(v)).join('')}</span>` : L.quick && rest[i].ready ? `<span class="rdy" role="img" aria-label="Hazır">${TICK}</span>` : ''}</div>`
      : S.friends ? `<button class="mate" data-k="i" data-invites aria-label="Arkadaş davet et"><div class="medal none"><i>+</i></div>${i === rest.length ? '<b>Davet et</b>' : ''}</button>` : '<div class="mate" data-k="e"><div class="medal none"></div></div>').join('')}</div>` : ''}
    ${lobbyTalk()}</div>`);
  if (L.custom) playBar = `<button class="big alt side" data-do="leave">Çık</button><button class="big" data-do="start" ${L.leader ? '' : 'disabled'}>${L.leader ? 'Başlat' : 'Lider başlatacak'}</button>`;
  else playBar = `${L.block && !pen ? `<div class="warn" role="status" data-k="warn"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4L2.500 20.500h19zM12 10.500v4.500M12 17.800v.2"/></svg><span>${esc(L.block)}</span></div>` : ''}<button class="big alt side" data-k="leave" data-do="leave">Çık</button>${L.quick && !L.leader
    ? `<button class="big ${L.ready ? 'alt' : ''}" data-k="ready" data-partyready ${L.ready || L.quick.slots[0]?.champion ? '' : 'disabled'}>${L.ready ? 'Hazırsın' : 'Hazırım'}</button>`
    : `<button class="big" data-k="search" data-do="search" ${L.leader && L.canStart && !L.block && !pen ? '' : 'disabled'}>${pen ? 'Sıra cezası ' + mmss(pen) : !L.leader ? 'Lider başlatacak' : roles ? 'Maç ara' : 'Rol seç'}</button>`}`;
}
/** LoL'ün o sırada "öncelikli" saydığı, az seçilen koridor mu? */
const first = (L, k) => !!L.scarce?.includes(k);
const STAR = '<svg class="star" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 2.500l2.900 6.200 6.800.8-5 4.700 1.300 6.700-6-3.300-6 3.300 1.300-6.700-5-4.700 6.800-.8z"/></svg>';
/** Tam Gaz: sıraya girmeden hazırlanan iki seçim. Karta dokununca şampiyon, koridor, rün ve kostüm sayfası açılır. */
function duo(L, full) {
  const card = i => {
    const s = L.quick.slots[i] || {}, pos = LANES.includes(s.pos) ? s.pos : '', key = s.runes?.perks?.[0];
    const art = (L.quick.skins[s.champion] || []).find(k => k.id === s.skin || k.chromas.some(x => x.id === s.skin))?.splashPath;
    return `<button class="qcard" data-k="q${i}" data-slotopen="${i}" aria-label="${i ? 'İkinci' : 'Birinci'} seçim: ${esc(by.champ[s.champion]?.name) || 'boş'}, ${POS[pos] || 'koridor yok'}">${s.champion ? `<img class="soft" data-k="s${s.champion}" src="${img(by.champ[s.champion]?.squarePortraitPath)}" alt=""><img class="art" data-k="a${s.skin}" src="${art ? img(art) : splash(s.champion)}" alt="">` : '<i data-k="plus">+</i>'}
      <span class="qpos" data-k="pos">${pos ? roleImg(pos, true) : ''}${first(L, pos) ? STAR : ''}</span><span class="qinfo" data-k="info"><b>${esc(by.champ[s.champion]?.name) || 'Seç'}</b>${s.champion ? `<span>${key ? `<img class="key" src="${img(by.perk[key]?.iconPath)}" alt="">` : ''}${s.spells.filter(x => by.spell[x]).map(x => `<img src="${img(by.spell[x].iconPath)}" alt="">`).join('')}</span>` : ''}</span></button>`;
  };
  return `<div class="duo" data-k="duo">${card(0)}${full ? '' : `<button class="qswap" data-k="sw" data-slotswap aria-label="İki seçimin yerini değiştir">${arrows}</button>${card(1)}`}</div>`;
}
// antrenmanda rakip botlar: her koridora bir tane
const LEVELS = ['Çok kolay', 'Kolay', 'Orta'], LANES = ['TOP', 'JUNGLE', 'MIDDLE', 'BOTTOM', 'UTILITY'];
let botLevel = 1, botEdit = null;
const pips = n => `<span class="pips" role="img" aria-label="${LEVELS[n] || ''}">${LEVELS.map((_, i) => `<i class="${i <= n ? 'on' : ''}"></i>`).join('')}</span>`;
/** Özel oyunda iki taraf: oyuncular, botlar ve boş yerler. */
const squads = L => [['100', 'Mavi taraf', 'blue'], ['200', 'Kırmızı taraf', 'red']].map(([team, title, k]) => {
  const people = L.teams[team], n = L.teamSize;
  const bots = (L.bots || []).filter(b => b.team === team).sort((a, b) => LANES.indexOf(a.pos) - LANES.indexOf(b.pos));
  const full = people.length + bots.length >= n;
  const cells = [...people.map((p, i) => `<div class="bot mate ${p.me ? 'mine' : ''}" data-k="p${i}">${medal(p)}${nick(p)}</div>`),
    ...bots.map(b => `<button class="bot full" data-k="${b.id}" data-bot="${b.id}" ${L.leader ? '' : 'disabled'} aria-label="${esc(by.champ[b.champion]?.name)}, ${POS[b.pos] || ''}"><span class="face">${champImg(b.champion)}</span><span class="lane">${POS[b.pos] ? roleImg(b.pos, true) : ''}</span>${pips(b.level)}</button>`)];
  while (cells.length < n) cells.push(`<button class="bot" data-k="e${cells.length}" data-bot="new" data-team="${team}" ${L.leader ? '' : 'disabled'} aria-label="Bot ekle"><span class="face"><i>${L.leader ? '+' : ''}</i></span></button>`);
  return `<div class="bots ${k}" data-k="t${team}"><h2>${title}${people.some(p => p.me) || full ? '' : `<button class="go" data-side="${team}">${arrows}Buraya geç</button>`}</h2><div>${cells.join('')}</div></div>`;
}).join('');
// ---------- arkadaş daveti ----------
const friendState = f => f.game === 'inGame' ? 'Oyunda' : f.game === 'championSelect' ? 'Şampiyon seçiyor' : f.game === 'spectating' ? 'Oyun izliyor' : f.game === 'inQueue' ? 'Maç arıyor' : f.asked === 'Declined' ? 'Reddetti' : f.away ? 'Uzakta' : f.game?.startsWith('hosting_') ? 'Lobide' : 'Müsait';
const friendList = () => (S.friends || []).map(f => {
  const sent = ['Pending', 'Requested', 'Accepted', 'Joined'].includes(f.asked);
  return `<div class="friend ${f.busy ? 'busy' : f.away ? 'away' : ''}" data-k="${esc(f.id)}"><img src="${img(`/lol-game-data/assets/v1/profile-icons/${f.icon}.jpg`)}" alt=""><div><b>${esc(f.name)}</b><span>${friendState(f)}</span></div>
    <button data-invite="${esc(f.id)}" ${sent || f.busy ? 'disabled' : ''}>${sent ? 'Davet edildi' : 'Davet et'}</button></div>`;
}).join('') || '<p class="muted" data-k="none">Şu an çevrimiçi arkadaşın yok.</p>';
function inviteSheet() {
  sheet('Arkadaşını davet et', '', [], '<div id="flist"></div>', 'Kapat');
  put($('flist'), friendList());
}
const botSeg = () => `<div class="seg lanes" data-k="lanes">${LANES.map(p => `<button class="${p === botEdit.pos ? 'on' : ''}" data-lane="${p}" aria-label="${POS[p]}">${roleImg(p, p === botEdit.pos)}</button>`).join('')}</div>
  <div class="seg" data-k="levels">${LEVELS.map((t, i) => `<button class="${i === botLevel ? 'on' : ''}" data-level="${i}">${t}</button>`).join('')}</div>`;
const botGrid = v => D.champions.filter(x => (!S.lobby?.botIds || S.lobby.botIds.includes(x.id)) && x.id < 3000 && x.key.includes(norm(v))).map(x =>
  `<button class="champ ${botEdit?.champion === x.id ? 'on' : ''}" data-k="b${x.id}" data-botchamp="${x.id}"><span class="pic">${champImg(x.id)}</span><span class="n">${esc(x.name)}</span></button>`).join('');
function botSheet(id, team) {
  const b = (S.lobby?.bots || []).find(x => x.id === id), all = (S.lobby?.bots || []).filter(x => x.team === (b?.team || team));
  botEdit = b ? { ...b } : { id: '', team, champion: 0, pos: LANES.find(p => !all.some(x => x.pos === p)) || 'MIDDLE' };
  if (b?.level >= 0) botLevel = b.level;
  sheet(b ? by.champ[b.champion]?.name || 'Bot' : 'Bot ekle', '', b ? [{ label: 'Botu çıkar', red: true, run: () => act('unbot', { id: b.id }) }] : [],
    `<div id="bseg"></div>${b ? '<button class="big" data-botsave>Kaydet</button>' : ''}<input id="bq" type="search" placeholder="Şampiyon ara" aria-label="Şampiyon ara"><div class="grid pickgrid" id="bgrid">${botGrid('')}</div>`);
  put($('bseg'), botSeg());
}
const putBot = champion => act('bot', { id: botEdit.id, team: botEdit.team, pos: botEdit.pos, champion, level: botLevel });
let roleSlot = 'first', playBar = '';
const roleImg = (v, on) => `<img src="/lol/${on ? 'posh' : 'pos'}-${v.toLowerCase()}.png" alt="${POS[v]}">`;
const nick = p => `<b>${p.leader ? '<svg class="crown" viewBox="0 0 24 24" role="img" aria-label="Lider"><path d="M3 7l5 4 4-7 4 7 5-4-2 12H5z"/></svg>' : ''}${esc(p.name)}</b>`;
const medal = p => `<div class="medal ${p.frame.split('-')[0]}">${p.icon ? `<img class="face" src="${img(`/lol-game-data/assets/v1/profile-icons/${p.icon}.jpg`)}" alt="">` : '<i class="face"></i>'}<img class="frame" src="/lol/${esc(p.frame)}.png" alt="">${p.level ? `<em>${p.level}</em>` : ''}</div>`;
const GM = '/lol-game-data/assets/content/src/leagueclient/gamemodeassets/';
const MAPS = [
  { id: 'sr', name: 'Sihirdar Vadisi', group: 'kSummonersRift', art: 'classic_sru/img/champ-select-planning-intro.jpg', icon: 'classic_sru/img/game-select-icon-hover.png' },
  { id: 'aram', name: 'ARAM', group: 'kARAM', art: 'aram/img/parties-background.jpg', icon: 'aram/img/game-select-icon-hover.png' },
  { id: 'alt', name: 'Diğer modlar', group: '', art: 'cherry/img/parties-background.jpg', icon: 'gamemodex/img/game-select-icon-hover.png' }
];
const PARTY = { sr: 'classic_sru', aram: 'aram', alt: 'cherry' };
const mapOf = q => MAPS.find(m => m.group && m.group === q?.gameSelectModeGroup) || (q?.gameSelectModeGroup ? MAPS[2] : MAPS[q?.gameMode === 'ARAM' ? 1 : 0]);
const ORDER = [420, 440, 400, 480, 490, 450];
const chevron = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M9 5l7 7-7 7"/></svg>';
const mapArt = m => `<img class="art" src="${img(GM + m.art)}" alt=""><img class="crest" src="${img(GM + m.icon)}" alt="">`;
const mapHero = (m, title, back) => `<div class="map open ${m.id}" data-k="hero-${m.id}" style="view-transition-name:map-${m.id}">${mapArt(m)}<b>${esc(title)}</b>${back ? '<button class="back" data-map="" aria-label="Haritalara dön"><svg viewBox="0 0 24 24"><path d="M15 5l-7 7 7 7"/></svg></button>' : ''}</div>`;
let mapSel = '';
function queues() {
  const all = D?.queues || [];
  if (!all.length) return empty('Yükleniyor', '');
  const m = MAPS.find(x => x.id === mapSel);
  if (!m) return `<div class="maps">${MAPS.filter(x => all.some(q => mapOf(q) === x)).map((x, i) =>
    `<button class="map ${x.id}" data-k="map-${x.id}" data-map="${x.id}" style="--i:${i * 5};view-transition-name:map-${x.id}">${mapArt(x)}<b>${x.name}</b></button>`).join('')}
    <button class="mode" data-k="practice" data-do="practice" style="--i:12"><b>Antrenman modu</b>${chevron}</button></div>`;
  const rank = q => ORDER.includes(q.id) ? ORDER.indexOf(q.id) : 99;
  return mapHero(m, m.name, true) + `<div class="modes" data-k="modes">${all.filter(q => mapOf(q) === m).sort((a, b) => rank(a) - rank(b)).map((q, i) =>
    `<button class="mode" data-k="q${q.id}" data-queue="${q.id}" style="--i:${i}"><b>${esc(q.description || q.name)}</b>${chevron}</button>`).join('')}</div>`;
}
// ---------- profil ve maç geçmişi ----------
let view = '', hist = null, games = {}, shownPl = -1, listAt = 0; // view: '' ana ekran, 'history' liste, sayı ise o maç
async function read(name, body = {}) {
  try {
    const r = await send('/api/do/' + name, body, 15000), j = await r.json().catch(() => null);
    return r.ok ? j : { error: j?.error || 'Olmadı, tekrar dene.' };
  } catch { return { error: 'Bilgisayara ulaşılamadı.' }; }
}
async function openView(v) {
  const box = document.querySelector('main'); if (view === 'history') listAt = box.scrollTop; else if (pagerEl) pageTops = [...pagerEl.children].map(x => x.scrollTop);
  const top = v === 'history' && view ? listAt : 0; // maçtan dönünce listede kaldığın yer
  view = v; shownPl = -1; endOf = '';
  go(() => { render(); box.scrollTop = top; if (inChat()) { endOf = ''; toEnd(); } });
  if (v === 'chats' || chatId()) await loadChat();
  else if (v === 'history') { const j = await read('history'); if (Array.isArray(j) || !Array.isArray(hist)) hist = j; }
  else if (v && !games[v]?.players) games[v] = await read('game', { id: v });
  if (view === v) render();
}
const autoBtn = () => `<button class="auto ${S.auto ? 'on' : ''}" data-auto role="switch" aria-checked="${!!S.auto}"><i></i>Otomatik kabul</button>`;
const profileBtn = () => S.me ? `<button class="profile" data-k="me" data-view="history" aria-label="${esc(S.me.name)}, son maçlar">${medal(S.me)}<b>${esc(S.me.name)}</b></button>` : '';
const strip = () => `<div class="strip" data-k="strip">${autoBtn()}</div>`;
const RESULT = { win: 'Zafer', loss: 'Bozgun', remake: 'İptal' };
const verdict = r => RESULT[r] || r + '. sıra';
const tone = r => r === 'win' || r > 0 && r < 5 ? 'win' : r === 'remake' ? 'none' : 'loss';
const ago = t => {
  const h = (Date.now() - t) / 36e5, f = new Intl.RelativeTimeFormat('tr', { numeric: 'auto' });
  return h < 1 ? f.format(-Math.max(1, Math.round(h * 60)), 'minute') : h < 24 ? f.format(-Math.round(h), 'hour') : h < 720 ? f.format(-Math.round(h / 24), 'day') : new Date(t).toLocaleDateString('tr', { day: 'numeric', month: 'long' });
};
const kda = p => `${p.k} / ${p.d} / ${p.a}`;
const backBtn = v => `<button class="back" data-view="${v}" aria-label="Geri"><svg viewBox="0 0 24 24"><path d="M15 5l-7 7 7 7"/></svg></button>`;
function historyView() { return `<div class="vtop" data-k="top">${backBtn('')}<h1>Son maçlar</h1></div>` + matchList(); }
function matchList() {
  if (!hist) return empty('Yükleniyor', '');
  if (hist.error) return empty('Maçlar gelmedi', esc(hist.error));
  if (!hist.length) return empty('Henüz maç yok', '');
  return `<div class="matches" data-k="list">${hist.map(m => `<button class="match ${tone(m.result)}" data-k="m${m.id}" data-view="${m.id}"><span class="mface">${champImg(m.champion)}</span><span class="mid"><b>${kda(m)}</b><span>${esc(m.queue)}</span></span><span class="end"><b>${verdict(m.result)}</b><span>${mmss(m.length)}</span></span></button>`).join('')}</div>`;
}
const gameOn = () => ['GameStart', 'InProgress'].includes(S.phase); // oyunda liste ayrı sayfa, ana ekranda profil sekmesi
function matchView() {
  const g = games[view];
  if (!g?.players) return `<div class="vtop" data-k="top">${backBtn(gameOn() ? 'history' : '')}<h1>Maç</h1></div>` + (g ? empty('Maç açılamadı', esc(g.error)) : empty('Yükleniyor', ''));
  const me = g.players.find(p => p.me) || g.players[0], arena = me.result > 0;
  const teams = [...new Set(g.players.map(p => p.team))].map(t => g.players.filter(p => p.team === t))
    .sort((a, b) => arena ? a[0].result - b[0].result : b.includes(me) - a.includes(me));
  const open = shownPl < 0 ? g.players.indexOf(me) : shownPl;
  const stat = (n, t) => `<span><b>${n.toLocaleString('tr')}</b>${t}</span>`, pic = (p, x) => p ? `<img src="${img(p)}" alt="${esc(x)}">` : '';
  const row = p => {
    const i = g.players.indexOf(p), on = i === open;
    return `<button class="mp ${p.me ? 'me' : ''}" data-k="p${i}" data-pl="${i}" aria-expanded="${on}"><span class="mface">${champImg(p.champion)}<em>${p.level}</em></span><span class="mbody"><span class="mname"><b>${esc(p.name || by.champ[p.champion]?.name)}</b><b>${kda(p)}</b></span>
      <span class="items">${p.items.map(x => `<i>${x ? pic(x.icon, x.name) : ''}</i>`).join('')}</span></span>
      ${on ? `<span class="more" data-k="more"><span class="kit">${p.spells.map(s => pic(by.spell[s]?.iconPath, by.spell[s]?.name)).join('')}${pic(by.perk[p.rune]?.iconPath, by.perk[p.rune]?.name)}${pic(by.style[p.sub]?.iconPath, by.style[p.sub]?.name)}</span>${stat(p.cs, 'minyon')}${stat(p.gold, 'altın')}${stat(p.damage, 'hasar')}</span>` : ''}</button>`;
  };
  return `<div class="mhero ${tone(me.result)}" data-k="hero"><img class="art" src="${splash(me.champion, g.skin || 0)}" alt="">${backBtn(gameOn() ? 'history' : '')}<div><h1>${verdict(me.result)}</h1><p>${esc(g.queue)} · ${mmss(g.length)} · ${ago(g.at)}</p></div></div>
    ${teams.map((t, i) => `<div class="mteam ${tone(t[0].result)}" data-k="t${i}"><h2>${arena ? verdict(t[0].result) : t.includes(me) ? 'Takımın' : 'Rakip'}${arena ? '' : `<span>${t.reduce((n, p) => n + p.k, 0)} skor</span>`}</h2>${t.map(row).join('')}</div>`).join('')}`;
}
const home = (over = '') => view === 'history' ? historyView() : view === 'chats' ? chatsView() : view === 'lobby' ? lobbyChatView() : chatId() ? chatView() : view ? matchView() : pager(over + (mapSel ? '' : strip()) + queues());
// ---------- sohbet ----------
let chats = null, talks = {}, chatSeq = 0, chatAt = 0, sending = null; // sending: LoL'den yanıtı beklenen mesaj
const chatId = () => String(view).startsWith('chat:') ? view.slice(5) : '';
const BUBBLE = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4c5 0 9 3.200 9 7.300s-4 7.300-9 7.300c-1 0-2-.1-2.900-.4L4.500 20.500l1.100-3.700C4 15.400 3 13.500 3 11.300 3 7.200 7 4 12 4z"/></svg>';
const chatBtn = () => S.chat ? `<button class="talk" data-k="talk" data-view="chats" aria-label="Arkadaşlarla sohbet${S.chat.unread ? `, ${S.chat.unread} yeni` : ''}">${BUBBLE}${S.chat.unread ? `<em>${S.chat.unread}</em>` : ''}</button>` : '';
const inChat = () => view === 'chats' || view === 'lobby' || !!chatId();
const chatState = p => p.state === 'offline' ? 'Çevrimdışı' : p.other ? esc(p.other) : p.state === 'mobile' ? 'Telefonda' : p.state === 'dnd' && !p.game ? 'Meşgul' : friendState({ game: p.game, away: p.state === 'away' });
const chatTone = p => p.state === 'offline' ? 'off' : p.state === 'chat' ? '' : p.state === 'dnd' ? 'busy' : 'away';
const chatFace = p => `<img src="${img(`/lol-game-data/assets/v1/profile-icons/${p.icon}.jpg`)}" alt="">`;
/** Açık olan sohbet sayfasını tazeler. Geç gelen eski yanıt yenisinin üstüne yazmaz. */
async function loadChat() {
  const v = view, id = chatId(), n = ++chatSeq; chatAt = Date.now();
  const j = await read(id ? 'chat' : 'chats', { id });
  if (n !== chatSeq || v !== view) return;
  if (id) { if (j?.list || !talks[id]?.list) talks[id] = j; } else if (Array.isArray(j) || !Array.isArray(chats)) chats = j;
  render(); if (id) toEnd();
}
/** Mesaj listesi ve yazma kutusu; arkadaş ve lobi sohbeti aynı görünür. */
function talkBox(list, id) {
  playBar = `<div class="say" data-k="say-${esc(id)}"><input id="msg" maxlength="500" placeholder="Mesaj yaz" autocomplete="off" enterkeyhint="send" aria-label="Mesaj yaz"><button data-say aria-label="Gönder"><svg viewBox="0 0 24 24"><path d="M12 19V5M5.500 11.500L12 5l6.500 6.500"/></svg></button></div>`;
  let last = 0, by = '';
  const rows = list.map(m => { // saat, yalnızca arada yarım saatten uzun boşluk varsa
    const gap = m.at - last > 18e5, name = !m.mine && m.name && (gap || m.name !== by); last = m.at; by = m.mine ? '' : m.name;
    return (gap ? `<time data-k="t${esc(m.id)}">${when(m.at)}</time>` : '') + (name ? `<b data-k="n${esc(m.id)}">${esc(m.name)}</b>` : '') + `<p class="${m.mine ? 'mine' : ''}" data-k="${esc(m.id)}">${esc(m.text)}</p>`;
  });
  if (sending?.id === id) rows.push(`<p class="mine wait" data-k="wait">${esc(sending.text)}</p>`);
  return `<div class="talkbox" data-k="talk">${rows.join('')}</div>`;
}
let lobbySeen = '';
function lobbyChatView() {
  const list = S.lobby?.chat || []; lobbySeen = list.at(-1)?.id || lobbySeen;
  queueMicrotask(toEnd);
  return `<div class="vtop who" data-k="top">${backBtn('')}<h1>Lobi sohbeti</h1></div>` + talkBox(list, 'lobby');
}
/** Lobide davet yerlerinin altındaki kart: son iki mesaj, dokununca lobi sohbeti. */
function lobbyTalk() {
  const list = S.lobby?.chat; if (!list) return '';
  const last = list.at(-1), fresh = last && !last.mine && last.id !== lobbySeen;
  return `<button class="ltalk" data-k="ltalk" data-view="lobby" aria-label="Lobi sohbeti${fresh ? ', yeni mesaj' : ''}">${BUBBLE}<span>${list.slice(-2).map(m => `<span>${m.mine ? '' : `<b>${esc(m.name)}</b> `}${esc(m.text)}</span>`).join('') || 'Lobi sohbeti'}</span>${fresh ? '<i class="new"></i>' : ''}</button>`;
}
let endOf = '';
function toEnd() { // yeni mesaj gelince ya da sohbet açılınca en alta
  const id = view === 'lobby' ? 'lobby' : chatId(), list = id === 'lobby' ? S.lobby?.chat : talks[id]?.list, key = id + (list?.at(-1)?.id || '') + (sending?.text || '');
  if (key === endOf) return;
  endOf = key; const m = document.querySelector('main'); m.scrollTop = m.scrollHeight;
}
function chatsView() { return `<div class="vtop" data-k="top">${backBtn('')}<h1>Sohbet</h1></div>` + palList(); }
function palList() {
  if (!chats) return empty('Yükleniyor', '');
  if (chats.error) return empty('Sohbet açılamadı', esc(chats.error));
  if (!chats.length) return empty('Arkadaş listen boş', '');
  return `<div class="matches" data-k="chats">${chats.map(p => `<button class="match pal ${chatTone(p)}" data-k="${esc(p.id)}" data-view="chat:${esc(p.id)}"><span class="mface">${chatFace(p)}</span><span class="mid"><b>${esc(p.name)}</b><span>${chatState(p)}</span></span>${p.unread ? '<i class="new" role="img" aria-label="Yeni mesaj"></i>' : ''}</button>`).join('')}</div>`;
}
const clock = t => new Date(t).toLocaleTimeString('tr', { hour: '2-digit', minute: '2-digit' });
const when = t => {
  const day = x => new Date(x).setHours(0, 0, 0, 0), d = Math.round((day(Date.now()) - day(t)) / 864e5);
  return (d === 0 ? '' : d === 1 ? 'Dün ' : new Date(t).toLocaleDateString('tr', { day: 'numeric', month: 'long' }) + ' ') + clock(t);
};
function chatView() {
  const id = chatId(), t = talks[id], p = t?.who || (Array.isArray(chats) && chats.find(x => x.id === id));
  const top = `<div class="vtop who ${p ? chatTone(p) : ''}" data-k="top">${backBtn(atHome() ? '' : 'chats')}${p ? `<span class="mface">${chatFace(p)}</span><div><h1>${esc(p.name)}</h1><span>${chatState(p)}</span></div>` : ''}</div>`;
  if (!t) return top + empty('Yükleniyor', '');
  if (!t.list) return top + empty('Sohbet açılamadı', esc(t.error));
  return top + talkBox(t.list, id);
}
async function say() {
  const lobby = view === 'lobby', id = lobby ? 'lobby' : chatId(), box = $('msg'), text = box?.value.trim();
  if (!id || !text || sending) return;
  sending = { id, text }; box.value = ''; ++chatSeq; render(); toEnd(); // yoldaki tazelemeler eskidi
  const j = await read(lobby ? 'say-lobby' : 'say', { id, text }); ++chatSeq; sending = null;
  if (lobby && j?.id) { const l = S.lobby?.chat; if (l && !l.some(m => m.id === j.id)) l.push(j); }
  else if (j?.list) talks[id] = j;
  else { toast(j?.error || 'Mesaj gönderilemedi.', true); if ((lobby ? view === 'lobby' : chatId() === id) && $('msg') && !$('msg').value) $('msg').value = text; }
  render(); toEnd();
}
document.addEventListener('keydown', e => { if (e.target.id === 'msg' && e.key === 'Enter' && !e.isComposing) { e.preventDefault(); say(); } });
document.addEventListener('pointerdown', e => { if (e.target.closest('[data-say]')) e.preventDefault(); }); // klavye kapanmasın
// iPhone klavyeyi sayfanın üstüne bindiriyor; sohbet klavyenin üstünde kalan yere sığsın.
window.visualViewport?.addEventListener('resize', () => {
  const v = window.visualViewport, chat = !!$('msg'), on = chat || document.activeElement === $('q'), open = on && v.scale < 1.05 && document.documentElement.clientHeight - v.height > 100; // innerHeight iPhone uygulamasında klavyeyle küçülüyor
  document.body.style.height = open ? v.height + 'px' : ''; document.body.classList.toggle('kb', open || on && ['msg', 'q'].includes(document.activeElement?.id));
  if (open) scrollTo(0, 0);
  if (chat) { const m = document.querySelector('main'); m.scrollTop = m.scrollHeight; }
});
window.visualViewport?.addEventListener('scroll', () => { if (document.body.style.height && scrollY > 0) scrollTo(0, 0); }); // iPhone sayfayı yukarı itmesin, başlık görünür kalsın
document.addEventListener('focusout', e => { if (['msg', 'q'].includes(e.target.id)) document.body.classList.remove('kb'); });
// ---------- ana sayfa, profil ve sohbet sekmeleri ----------
let homeTab = 0, pagerEl = null, histAt = 0, dockSmall = false; // homeTab: 0 ana sayfa, 1 profil, 2 sohbet
let pageTops = [0, 0, 0]; // bir maça ya da sohbete girip dönünce kaldığın yer
const atHome = () => ['WaitingForStats', 'PreEndOfGame', 'EndOfGame'].includes(S.phase) || !S.lobby && !gameOn(); // alt çubuklu ana ekran; sohbet orada sekme, diğer ekranlarda sağ üstte tuş
const freshen = n => { if (n === 1) loadHist(); else if (n === 2 && pagerEl && !view) loadChat(); };
const lastTop = new WeakMap();
const pager = first => `<div class="pager" data-k="pager"><div class="page" data-k="home">${first}</div><div class="page" data-k="me">${S.me ? `<div class="self" data-k="self">${medal(S.me)}<b>${esc(S.me.name)}</b></div>` : ''}<h2 data-k="h">Son maçlar</h2>${matchList()}</div><div class="page" data-k="pals"><h2 data-k="h">Sohbet</h2>${palList()}</div></div>`;
const dockBtn = (n, name, pic) => `<button data-home="${n}" data-k="h${n}" class="${homeTab === n ? 'on' : ''}" aria-label="${name}" aria-current="${homeTab === n}">${pic}</button>`;
const dock = () => dockBtn(0, 'Ana sayfa', '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 11l8-7 8 7v8.500a1 1 0 0 1-1 1h-4.500v-6h-5v6H5a1 1 0 0 1-1-1z"/></svg>')
  + dockBtn(1, 'Profil', S.me?.icon ? `<img src="${img(`/lol-game-data/assets/v1/profile-icons/${S.me.icon}.jpg`)}" alt="">` : `<svg viewBox="0 0 24 24" aria-hidden="true">${ICON.champs}</svg>`)
  + dockBtn(2, 'Sohbet' + (S.chat?.unread ? `, ${S.chat.unread} yeni` : ''), BUBBLE + (S.chat?.unread ? `<em>${S.chat.unread}</em>` : '')) + '<i></i>';
async function loadHist() {
  if (Date.now() - histAt < 8000) return;
  histAt = Date.now();
  const j = await read('history'); if (Array.isArray(j) || !Array.isArray(hist)) hist = j;
  render();
}
/** Çizimden sonra: çubuğu göster; sayfalar yeniden kurulduysa kalınan sekmeye ve yere dön. */
function renderDock(on) {
  const nav = $('tabs'), p = on ? $('play').querySelector('.pager') : null;
  nav.className = p ? 'dock' + (dockSmall ? ' small' : '') : stage() ? 'dock' : '';
  if (!p) { pagerEl = null; dockSmall = false; return false; }
  put(nav, dock()); slide(homeTab);
  if (p !== pagerEl) {
    pagerEl = p; p.scrollLeft = homeTab * p.clientWidth;
    [...p.children].forEach((x, i) => { x.scrollTop = pageTops[i]; });
    setTimeout(() => { loadHist(); freshen(2); }, 700); // listeler sekmeye geçmeden hazır olsun
  }
  return true;
}
const shrink = v => { if (v !== dockSmall) { dockSmall = v; $('tabs').classList.toggle('small', v); } };
function goHome(n) {
  const p = pagerEl; if (!p) return;
  shrink(false);
  const how = calm.matches ? 'auto' : 'smooth';
  if (n === homeTab) return p.children[n].scrollTo({ top: 0, behavior: how }); // açık sekmeye basınca başa dön
  p.scrollTo({ left: n * p.clientWidth, behavior: how });
}
const slide = x => { const i = $('tabs').querySelector('i'); if (i) i.style.transform = `translate3d(${x * 100}%,0,0)`; }; // yalnızca seçili işaret kayar, çubuk yeniden hesaplanmaz
$('play').addEventListener('scroll', e => {
  const t = e.target;
  if (t === pagerEl && t.clientWidth) { // yana: seçili işaret parmakla birlikte kayar
    const x = Math.min(2, Math.max(0, t.scrollLeft / t.clientWidth)), n = Math.round(x);
    if (n !== homeTab) {
      homeTab = n; shrink(false);
      for (const b of $('tabs').querySelectorAll('button')) { const on = +b.dataset.home === n; b.classList.toggle('on', on); b.setAttribute('aria-current', on); }
      setTimeout(() => { if (homeTab === n) freshen(n); }, 500); // liste, kaydırma bittikten sonra tazelenir
    }
    slide(x);
  } else if (t.classList?.contains('page')) { // aşağı inince küçül, yukarı çıkınca büyü; uçlardaki esneme sayılmaz
    const y = t.scrollTop, was = lastTop.get(t) ?? 0, end = t.scrollHeight - t.clientHeight;
    if (y <= 4) { lastTop.set(t, 0); return shrink(false); }
    if (y >= end - 2 || Math.abs(y - was) < 12) return;
    lastTop.set(t, y); shrink(y > was);
  }
}, { capture: true, passive: true });
addEventListener('resize', () => { if (pagerEl) pagerEl.scrollLeft = homeTab * pagerEl.clientWidth; });
// ---------- gelen davet ----------
const faceIcon = id => id ? `<img src="${img(`/lol-game-data/assets/v1/profile-icons/${id}.jpg`)}" alt="">` : '';
function renderInvite() {
  const i = S.invites?.[0];
  put($('ask'), i ? `<div class="got inv" data-k="${esc(i.id)}">${faceIcon(i.icon)}<span><b>${esc(i.name || 'Arkadaşın')}</b>${esc(i.queue)} daveti</span><button data-inv="${esc(i.id)}" aria-label="Reddet"><svg viewBox="0 0 24 24"><path d="M6 6l12 12M18 6L6 18"/></svg></button><button class="yes" data-inv="${esc(i.id)}" data-yes>Katıl</button></div>` : '');
}
// Haritanın karttan başlığa büyümesi: destekleyen telefonlarda tarayıcının kendi geçişi.
const calm = matchMedia('(prefers-reduced-motion: reduce)');
const go = fn => document.startViewTransition && !calm.matches && !document.hidden ? void document.startViewTransition(fn) : fn();
// ---------- şampiyon ----------
let board = false; // iki takımın tablosu açık mı
function teamBoard(c) {
  const tint = tints(c);
  const mine = c.myTeam.map(p => {
    const id = p.champion || p.intent, role = p.position.toUpperCase(), champ = esc(by.champ[id]?.name), who = p.me ? 'Sen' : esc(p.friend?.name);
    const free = !p.me && [p.swapOrder, p.swapRole, p.swapChamp].some(w => w?.state === 'AVAILABLE');
    const note = p.turn ? (p.me ? 'Sıra sende' : 'Sıra onda') : who && champ ? champ : p.done ? 'Kilitledi' : p.order ? p.order + '. sırada' : 'Bekliyor';
    return `<div class="pl${p.me ? ' me' : ''}${p.turn ? ' turn' : ''}${p.champion ? '' : ' hint'}${p.friend ? ` buddy" style="--f:${tint[p.cell]}` : ''}" data-k="p${p.cell}"><div class="face">${id ? champImg(id) : ''}${POS[role] ? `<i>${roleImg(role)}</i>` : ''}</div><div class="info"><b>${who || champ || POS[role] || 'Takım arkadaşı'}</b><span>${note}</span></div>${free ? `<button class="sw" data-mate="${p.cell}" aria-label="Değiş">${arrows}</button>` : ''}</div>`;
  }).join('');
  const hide = !c.theirTeam.length || c.bench && !c.theirTeam.some(p => p.champion); // ARAM'da rakip gizli
  return `<div class="board ${hide ? 'solo' : ''}" data-k="board"><div class="mates">${mine}</div>${hide ? '' : `<div class="foes" aria-label="Rakip takım">${c.theirTeam.map(p => `<div class="${p.turn ? 'turn' : ''}"><span>${p.champion ? champImg(p.champion) : ''}</span></div>`).join('')}</div>`}</div>`;
}
// Lobideki arkadaşların rengi; altın sen, yeşil sıra, kırmızı rakip olduğu için onlar kullanılmaz.
const TINT = ['#b79bff', '#6fb6ff', '#ff9fd0', '#9be27a'];
const tints = c => Object.fromEntries(c.myTeam.filter(p => p.friend).map((p, i) => [p.cell, TINT[i % 4]]));
/** Seçilemeyecekler: yasaklılar ve başkalarının aldıkları. */
const blocked = c => new Set([...c.bans, ...(c.mode === 'ban' ? c.noBan || [] : c.myTeam.concat(c.theirTeam).filter(p => !p.me).map(p => p.champion).filter(Boolean))]);
// ---------- seçim ekranının alt çubuğu: solda arama ya da kaydet, ortada sekmeler, sağda tik ----------
let finding = false, pillSmall = false, pillTop = 0, pillMove = 0;
const TICK = '<svg viewBox="0 0 24 24" aria-hidden="true"><path pathLength="1" d="M5 12.500l4.500 4.500L19 7.500"/></svg>';
const pillShrink = v => { if (v !== pillSmall) { pillSmall = v; $('pill').classList.toggle('small', v); } };
function renderPill(c, shown) {
  const g = $('pill');
  if (!c) { finding = pillSmall = false; g.className = ''; return; }
  const rune = shown === 'runes', full = rune && draft && complete(draft) && !(c.quick && !c.champion), sel = choice(c);
  const find = !rune && c.mode !== 'done' && !c.bench; // kilitledikten sonra aranacak bir şey yok
  if (!find) finding = false;
  const ready = rune ? full : (c.mode === 'pick' || c.mode === 'ban') && !c.cards && by.champ[sel] && !blocked(c).has(sel);
  // gizlenen tuş eski hâliyle solsun diye içeriği yalnızca görünürken yenilenir
  if (rune) put($('pleft'), `<button data-save ${full && runeChamp ? '' : 'disabled'} aria-label="Rünü kaydet"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6.500 4h11v16L12 15.500 6.500 20z"/></svg></button>`);
  else if (find) put($('pleft'), `<button data-find class="${$('q').value ? 'on' : ''}" aria-label="Şampiyon ara"><svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="11" cy="11" r="6.500"/><path d="M16 16l4.500 4.500"/></svg></button>`);
  if (ready && rune) { const on = runeOn(); put($('pright'), `<button data-apply class="${on ? 'ok' : ''}" ${on || !S.connected ? 'disabled' : ''} aria-label="${on ? 'Bu rün takılı' : 'Rünü tak'}">${TICK}</button>`); }
  else if (ready) put($('pright'), `<button data-lock class="${locking ? 'ok' : c.mode === 'ban' ? 'no' : ''}" ${locking ? 'disabled' : ''} aria-label="${esc(by.champ[sel].name)} ${c.mode === 'ban' ? 'yasakla' : 'kilitle'}">${TICK}</button>`);
  g.className = `on${pillSmall ? ' small' : ''}${finding ? ' finding' : ''}${find || rune ? ' left' : ''}${ready ? ' right' : ''}`;
}
document.querySelector('main').addEventListener('scroll', e => { // seçim ekranında aşağı inince küçül, yukarı çıkınca büyü
  const m = e.currentTarget; if (e.target !== m || !$('pill').className) return;
  const y = m.scrollTop, d = y - pillTop, end = m.scrollHeight - m.clientHeight; pillTop = y;
  if (y < 24) { pillMove = 0; return pillShrink(false); }
  if (y >= end - 2 && d > 0 && pillSmall) return;
  pillMove = Math.sign(d) === Math.sign(pillMove) ? pillMove + d : d;
  if (pillMove > 14) pillShrink(true); else if (pillMove < -14 && y < end - 2) pillShrink(false);
}, { passive: true });
function choice(c) { return picked || c.selected; }
/** ARAM: sana gelen kartlar. Kapalı gelip sırayla açılır; dokununca seçilir. Üç kart gelirse sonuncusu LoL'ün "Lütuf" kartıdır. */
let dealKey = '', dealAt = 0;
const CARD_BACK = '<span class="dface drear" aria-hidden="true"><svg viewBox="0 0 120 214"><rect x="9" y="9" width="102" height="196" rx="5"/><path d="M9 34L34 9M86 9l25 25M111 180l-25 25M34 205L9 180"/><path d="M60 34v28M60 152v28M52 48l8-8 8 8M52 166l8 8 8-8"/><path class="g" d="M60 66l34 41-34 41-34-41z"/><path class="c" d="M60 82l21 25-21 25-21-25z"/><path d="M60 82v50M39 107h42"/></svg></span>';
// LoL'ün kendi sembolü: rcp-fe-lol-champ-select, images/card-select/card-blessing-icon.svg
const LUCK = '<span class="dluck" role="img" aria-label="Lütuf"><svg viewBox="0 0 28 28"><defs><linearGradient id="luck" gradientUnits="userSpaceOnUse" x1="15.787" y1="5.200" x2="15.787" y2="22.800"><stop offset=".14" stop-color="#0BC8E1"/><stop offset=".877" stop-color="#3AF6FF"/></linearGradient></defs><path fill="url(#luck)" d="M15.5 9.5L18.5 12L16.5 14.5L14 22L11.5 14.5L9.5 12L12.5 9.5L14 6L15.5 9.5ZM9.5 15.5L11 19.5L7.5 17L6 13L9.5 15.5ZM20.5 17L17 19.5L18.5 15.5L22 13L20.5 17Z"/></svg></span>';
function dealt(c) {
  if (!c.cards.length) return empty('Kartların geliyor', '');
  const key = c.cards.join(), all = 1750 + c.cards.length * 140;
  if (key !== dealKey) { dealKey = key; dealAt = calm.matches ? -1e6 : performance.now(); if (dealAt > 0) setTimeout(render, all + 30); }
  const fresh = performance.now() - dealAt < all; // açılana dek dokunulmaz: kapalı karta basıp yanlış şampiyon kilitlenmesin
  return `<div class="deal${locking ? ' wait' : ''}" data-k="deal">${c.cards.map((id, i) => `<button class="dcard${i === 2 ? ' lucky' : ''}${id === picked ? ' on' : ''}${fresh ? ' dfresh' : ''}" data-k="d${id}" style="--i:${i}" data-deal="${id}" ${locking ? 'disabled' : ''}><span class="dturn">${CARD_BACK}<span class="dface dfront"><img class="soft" src="${img(by.champ[id]?.squarePortraitPath)}" alt=""><img class="art" src="${splash(id)}" alt=""><b>${esc(by.champ[id]?.name || 'Rastgele')}</b>${i === 2 ? LUCK : ''}</span></span></button>`).join('')}</div>`;
}
/** ARAM: bilgisayarda yukarıda duran boştaki şampiyonlar, ortada eşit sıralar hâlinde. */
function spare(c) {
  const n = c.bench?.length, can = new Set(c.pickable || []), early = id => c.cards && !c.cards.includes(id); // herkes seçene kadar yalnızca kendi kartların alınır
  const roll = c.rerolls > 0 ? `<button class="big alt roll" data-k="roll" data-do="reroll">Zar at (${c.rerolls})</button>` : '';
  if (!n) return empty('Boşta şampiyon yok', '', roll);
  return `<div class="spare" data-k="spare" style="--n:${n < 4 ? n : Math.ceil(n / 2)}">${c.bench.map(id => `<button class="champ" data-k="b${id}" data-bench="${id}" ${early(id) || can.size && !can.has(id) ? 'disabled' : ''}><span class="pic">${champImg(id)}</span><span class="n">${esc(by.champ[id]?.name)}</span></button>`).join('')}</div>${c.cards ? '<p class="muted hint" data-k="hint">Herkes seçince açılır</p>' : ''}${roll}`;
}
function renderChamps(c) {
  if (!c) return;
  if (!D) { put($('grid'), ''); return; }
  const ban = c.mode === 'ban';
  $('champs').className = ban ? 'ban-mode' : '';
  const aram = (c.bench || c.cards) && !board; if (aram) $('champs').className = 'mid';
  put($('bench'), aram ? (c.cards && c.mode === 'pick' ? dealt(c) : spare(c)) + `<div class="under" data-k="under">${spells(c)}${spellPick(c)}</div>` : ''); // yer bol: büyüler burada, rün sayfasında değil
  if (aram) return put($('grid'), '');
  const done = c.mode === 'done'; if (done && !c.bench) board = false;
  if (done || board) return put($('grid'), teamBoard(c));
  const pool = new Set((ban ? c.bannable : c.pickable) || []);
  const gone = blocked(c), q = norm($('q').value), sel = choice(c);
  const list = D.champions.filter(x => pool.has(x.id) || (!ban && gone.has(x.id) && q)).filter(x => !q || x.key.split(' ').some(k => k.includes(q)));
  put($('grid'), list.map((x, i) => `<button class="champ ${x.id === sel ? 'on' : ''}" data-k="c${x.id}" style="--i:${Math.min(i, 30)}" data-champ="${x.id}" ${gone.has(x.id) ? 'disabled' : ''}><span class="pic">${champImg(x.id)}</span><span class="n">${esc(x.name)}</span></button>`).join('')
    || '<p class="muted" style="grid-column:1/-1">Bu isimde seçilebilir şampiyon yok.</p>');
}

// ---------- rün ----------
const slotsOf = id => by.style[id]?.slots || [];
const runeRows = id => slotsOf(id).filter(s => s.type !== 'kStatMod');
const shardRows = id => slotsOf(id).filter(s => s.type === 'kStatMod');

function toDraft(src) {
  const st = by.style[src.primary]; if (!st) return null;
  const ids = src.perks || [];
  const d = { primary: src.primary, sub: src.sub, main: runeRows(src.primary).map(r => r.perks.find(p => ids.slice(0, 4).includes(p)) || 0), second: [], shards: [] };
  runeRows(src.sub).forEach((r, i) => { const p = i && r.perks.find(x => ids.slice(4).includes(x)); if (p) d.second.push({ row: i, id: p }); });
  d.shards = shardRows(src.primary).map((r, i) => { const v = ids[ids.length - 3 + i]; return ids.length >= 9 && r.perks.includes(v) ? v : r.perks[0]; });
  return d;
}
const flat = d => [...d.main, ...d.second.slice().sort((a, b) => a.row - b.row).map(x => x.id), ...d.shards];
const complete = d => d.main.every(Boolean) && d.second.length === 2 && d.shards.length === 3 && d.shards.every(Boolean);
const same = (a, b) => a.primary === b.primary && a.sub === b.sub && [...a.perks].sort().join() === [...b.perks].sort().join();
const pageSrc = p => ({ primary: p.primaryStyleId, sub: p.subStyleId, perks: p.selectedPerkIds });

function ensureDraft(c) {
  if (c?.quick) { // LoL'deki seçimin kendi rünü; bilgisayardan değişirse burada da yenilenir
    const key = [slotAt, c.champion, JSON.stringify(c.runes)].join();
    if (key !== slotKey && (!dirty || c.champion !== runeChamp)) draft = null;
    slotKey = key; runeChamp = c.champion;
    if (!draft && c.runes) { dirty = false; draft = toDraft(c.runes); }
  }
  const champ = c ? c.champion || (c.mode === 'ban' ? c.myTeam.find(p => p.me)?.intent : c.selected) || 0 : runeChamp; // yasaklanacak şampiyonun rünü değil
  if (c && champ !== runeChamp) { runeChamp = champ; if (!dirty || presets.some(p => p.champion === champ)) draft = null; }
  if (draft && by.style[draft.primary]) return;
  dirty = false;
  const saved = presets.find(p => p.champion === runeChamp);
  const cur = (S.pages || []).find(p => p.current);
  draft = (saved && toDraft(saved)) || (cur && toDraft(pageSrc(cur))) || toDraft({ primary: D.styles[0].id, sub: D.styles[0].allowedSubStyles[0], perks: [] });
}
async function loadSuggestions(c) {
  const key = runeChamp + ':' + (c?.position || '');
  if (key === suggestKey) return;
  suggestKey = key; suggestions = [];
  if (!c?.position || !runeChamp) return;
  try {
    const r = await send('/api/do/suggest', { champion: runeChamp, position: c.position });
    if (r.ok && key === suggestKey) { suggestions = (await r.json() || []).filter(s => by.style[s.primary] && by.style[s.sub]); render(); }
  } catch { /* öneri şart değil */ }
}

function renderRunes(c) {
  const el = $('runes');
  if (!D) return put(el, empty('Rünler henüz yok', 'Bilgisayarda LoL’ü aç.'));
  if (c?.quick && !c.champion) return put(el, empty('Önce şampiyonunu seç', ''));
  ensureDraft(c); loadSuggestions(c);
  const d = draft, now = { primary: d.primary, sub: d.sub, perks: flat(d) };
  const rune = (id, attr, on, cls = '') => `<button class="rune ${cls} ${on ? 'on' : ''}" ${attr} aria-pressed="${on}" aria-label="${esc(by.perk[id]?.name)}"><img src="${img(by.perk[id]?.iconPath)}" alt=""></button>`;
  const styles = (ids, cur, attr) => `<div class="chips">${ids.map(id => `<button class="chip ${id === cur ? 'on' : ''}" style="--c:${COLOR[id]}" ${attr}="${id}"><img src="${img(by.style[id].iconPath)}" alt="">${esc(by.style[id].name)}</button>`).join('')}</div>`;
  const mine = presets.filter(p => p.champion === runeChamp);
  const src = (s, i, kind, name) => `<button class="chip ${complete(d) && same(now, s) ? 'on' : ''}" data-src="${kind}" data-i="${i}"><img src="${img(by.style[s.primary]?.iconPath)}" alt="">${esc(name)}</button>`;
  const chips = [
    ...mine.map((p, i) => src(p, i, 'preset', '★ ' + p.name)),
    ...suggestions.map((p, i) => src(p, i, 'suggest', `Riot önerisi ${i + 1}`)),
    ...(S.pages || []).map((p, i) => by.style[p.primaryStyleId] ? src(pageSrc(p), i, 'page', p.name) : '')
  ].join('');
  const champ = by.champ[runeChamp];
  const loaded = mine.find(p => complete(d) && same(now, p));
  const allowed = by.style[d.primary].allowedSubStyles.filter(i => by.style[i]);
  put(el, `
    <div class="who">${champ ? champImg(runeChamp) : ''}<div><b>${champ ? esc(champ.name) : 'Rünler'}</b></div>
      ${c ? '' : `<button class="link" data-champpick>${champ ? 'Değiştir' : 'Şampiyon seç'}</button>`}
      ${loaded ? `<button class="bin" data-k="bin" data-del="${esc(loaded.id)}" aria-label="Kaydı sil"><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 7h14M10 7V4.500h4V7M7 7l.8 12.500h8.400L17 7M10.500 11v5M13.500 11v5"/></svg></button>` : ''}${c && !c.bench ? spells(c) : ''}</div>${c && !c.bench ? spellPick(c) : ''}
    ${chips ? `<div class="chips">${chips}</div>` : ''}
    <div class="gap"></div>${styles(D.styles.map(s => s.id), d.primary, 'data-primary')}
    <div class="tree" style="--c:${COLOR[d.primary]}">${runeRows(d.primary).map((r, i) => `<div class="row">${r.perks.map(p => rune(p, `data-main="${i}" data-p="${p}"`, d.main[i] === p, i ? '' : 'key')).join('')}</div>`).join('')}</div>
    <div class="gap"></div>${styles(allowed, d.sub, 'data-sub')}
    <div class="tree" style="--c:${COLOR[d.sub]}">${runeRows(d.sub).slice(1).map((r, i) => `<div class="row">${r.perks.map(p => rune(p, `data-second="${i + 1}" data-p="${p}"`, d.second.some(x => x.id === p))).join('')}</div>`).join('')}</div>
    <div class="tree" style="--c:#e2be74">${shardRows(d.primary).map((r, i) => `<div class="row">${r.perks.map(p => rune(p, `data-shard="${i}" data-p="${p}"`, d.shards[i] === p, 'shard')).join('')}</div>`).join('')}</div>`);
}
/** Ekrandaki rün şu an LoL'de takılı mı? */
const runeOn = () => { const e = edit(), p = e ? e.runes && { primaryStyleId: e.runes.primary, subStyleId: e.runes.sub, selectedPerkIds: e.runes.perks } : (S.pages || []).find(x => x.current); return !!p && same({ primary: draft.primary, sub: draft.sub, perks: flat(draft) }, pageSrc(p)); };
function runeTap(b) {
  const p = +b.dataset.p, d = draft;
  if (b.dataset.main) d.main[+b.dataset.main] = p;
  else if (b.dataset.shard) d.shards[+b.dataset.shard] = p;
  else {
    const row = +b.dataset.second, at = d.second.findIndex(x => x.row === row);
    if (at >= 0) d.second[at] = { row, id: p };
    else { if (d.second.length === 2) d.second.shift(); d.second.push({ row, id: p }); }
  }
  dirty = true;
  const k = by.perk[p]; if (k) toast(k.name, false, img(k.iconPath));
  render();
}

async function applyRunes(overwrite) {
  const d = draft, now = { primary: d.primary, sub: d.sub, perks: flat(d) };
  if (edit()) { const r = await act('slot', { at: slotAt, ...now }, 'Rün takıldı'); if (r.error === undefined) dirty = false; return; }
  const page = (S.pages || []).find(p => same(now, pageSrc(p)) && p.isValid !== false);
  if (page && !overwrite) return act('page', { id: page.id }, 'Rün takıldı');
  const r = await act('runes', { ...now, name: by.champ[runeChamp]?.name || 'Rün', overwrite: overwrite || 0 }, 'Rün takıldı');
  if (r?.error === 507) {
    const own = (S.pages || []).filter(p => p.isEditable);
    if (!own.length) return toast('Boş rün sayfan yok.', true);
    sheet('Boş rün sayfan yok', 'Hangi sayfanın üzerine yazayım? Sonraki rünler de aynı sayfaya gider, diğerlerine dokunulmaz.',
      own.map(p => ({ label: p.name, run: () => applyRunes(p.id) })));
  } else if (!r?.error) { dirty = false; }
}

// ---------- kostüm ----------
function renderSkins(c) {
  const el = $('skins');
  if (!c?.champion) return put(el, empty(c?.quick ? 'Önce şampiyonunu seç' : 'Önce şampiyonunu kilitle', ''));
  if (!c.skins) return put(el, empty('Kostümler yükleniyor', ''));
  const owned = c.skins.filter(s => s.unlocked || s.chromas.some(x => x.unlocked));
  put(el, `<div class="skins">${owned.map(s => {
    const ch = s.chromas.filter(x => x.unlocked), on = s.id === c.skin || ch.some(x => x.id === c.skin);
    return `<div class="card" data-k="s${s.id}"><button class="skin ${on ? 'on' : ''}" data-skin="${s.id}" ${s.unlocked ? '' : 'disabled'}><img src="${img(s.splashPath || s.tilePath)}" alt="" loading="lazy"><span class="cap">${esc(s.name)}</span></button>
      ${ch.length ? `<div class="dots">${s.unlocked ? dot(s.id, [], c.skin, 'Normal renk', s.chromaPreviewPath, c.champion) : ''}${ch.map(x => dot(x.id, x.colors, c.skin, x.shortName || x.name, x.chromaPreviewPath, c.champion)).join('')}</div>` : ''}</div>`;
  }).join('')}</div>${owned.length > 1 ? `<div class="thumbs" data-k="thumbs">${owned.map(s => {
    const ch = s.chromas.filter(x => x.unlocked), on = s.id === c.skin || ch.some(x => x.id === c.skin);
    return `<button class="thumb ${on ? 'on' : ''}" data-k="t${s.id}" data-card="${s.id}" data-skin="${on ? c.skin : s.unlocked ? s.id : ch[0].id}" aria-label="${esc(s.name)}"><img src="${img(s.tilePath || s.splashPath)}" alt="" loading="lazy"></button>`;
  }).join('')}</div>` : ''}`);
  fitLook();
  // Sayfa seçili kostümde açılır; kostüm bilgisayardan değişirse ona kayar. Kendi dokunuşundan sonra yerinden oynamaz.
  const sel = owned.find(s => s.id === c.skin || s.chromas.some(x => x.id === c.skin)), key = `${c.champion}:${sel?.id}`;
  if (!sel || key === skinAt) return;
  const first = !skinAt.startsWith(c.champion + ':'), card = el.querySelector(`.card[data-k="s${sel.id}"]`), row = card.parentNode;
  skinAt = key;
  if (first || performance.now() - skinTap > 2500) row.scrollTo({ left: card.offsetLeft - row.offsetLeft - (row.clientWidth - card.offsetWidth) / 2, behavior: first || calm.matches ? 'instant' : 'smooth' });
}
let skinAt = '', skinTap = -1e6, unpeeked = false;
let peek = 0; // oyun içi görünümü açık olan renk
function dot(id, colors, cur, label, path, champ) {
  const ok = (colors || []).filter(x => /^#[0-9a-f]{3,8}$/i.test(x));
  const [a, b] = [ok[0] || '#9fb0b5', ok[1] || ok[0] || '#33424a'];
  const old = `/lol-game-data/assets/v1/champion-chroma-images/${champ}/${id}.png`;
  const look = peek === id ? `<span class="look" data-k="l${id}"><img src="${img(path || old)}&alt=${encodeURIComponent(old)}" alt="${esc(label)}"></span>` : '';
  return `<span class="dw" data-k="d${id}">${look}<button class="dot ${id === cur ? 'on' : ''}" data-k="b" data-skin="${id}" aria-label="${esc(label)}" style="background:linear-gradient(135deg,${a} 50%,${b} 50%)"></button></span>`;
}

/** Önizleme balonu kendi kartının içinde kalır: yandaki karta, ekran kenarına ve üst sıradaki renklere taşmaz. */
function fitLook() {
  const el = document.querySelector('.look'); if (!el) return;
  const dot = el.parentNode, r = dot.getBoundingClientRect(), card = dot.closest('.card').getBoundingClientRect(), mid = r.left + r.width / 2 - card.left, half = 84 + 10;
  const up = r.top - dot.parentNode.firstElementChild.getBoundingClientRect().top;
  el.style.setProperty('--shift', Math.max(half - mid, Math.min(0, card.width - half - mid)) + 'px');
  el.style.setProperty('--up', up + 'px'); el.style.setProperty('--arrow', up > 2 ? 0 : 1);
}
// Başka bir yere dokununca ya da kaydırınca balon kapanır.
document.addEventListener('pointerdown', e => { unpeeked = !!peek && !e.target.closest('.dot'); if (unpeeked) { peek = 0; render(); } });

// ---------- büyü ----------
/** Rün sayfasında şampiyon adının yanında iki büyü; dokununca seçim hemen altında açılır. */
const spellPic = id => `<img data-k="${id}" src="${img(by.spell[id]?.iconPath)}" alt="${esc(by.spell[id]?.name)}">`;
const spells = c => `<div class="spells" data-k="spells">${c.spells.map((id, i) => `<button data-slot="${i}" class="${i === spellOpen ? 'on' : ''}">${spellPic(id)}</button>`).join('')}</div>`;
function spellPick(c) {
  if (spellOpen < 0) return '';
  const mode = D.queues.find(q => q.id === c.queueId)?.gameMode || 'CLASSIC';
  const list = D.spells.filter(s => (s.gameModes || []).includes(mode));
  return `<div class="pop" data-k="pop" style="--k:${Math.ceil(list.length / 2)}">${list.map(s => `<button data-spell="${s.id}" class="${c.spells[spellOpen] === s.id ? 'on' : ''}">${spellPic(s.id)}</button>`).join('')}</div>`;
}

// ---------- alt pencere ----------
function sheet(title, text, options, html = '', close = 'Vazgeç') {
  sheetActions = options;
  $('sheet').innerHTML = `<div class="sheet"><h1>${esc(title)}</h1>${text ? `<p class="muted">${esc(text)}</p>` : ''}${html}
    ${options[0]?.html ? '<div class="trades">' : ''}${options.map((o, i) => `<button class="${o.html ? 'tile' + (o.wide ? ' wide' : '') : o.red ? 'big red' : o.main ? 'big' : 'queue mini'}" data-opt="${i}">${o.html || ''}${esc(o.label)}</button>`).join('')}${options[0]?.html ? '</div>' : ''}<button class="big alt" data-close>${close}</button></div>`;
  $('sheet').hidden = false;
}
const closeSheet = () => { $('sheet').hidden = true; $('sheet').innerHTML = ''; };
$('sheet').addEventListener('click', e => {
  const b = e.target.closest('button');
  if (e.target === $('sheet') || b?.dataset.close !== undefined) return closeSheet();
  if (b?.dataset.opt) { const run = sheetActions[+b.dataset.opt].run; const v = $('name')?.value; closeSheet(); run(v); }
  if (b?.dataset.invite) return void act('invite', { id: b.dataset.invite });
  if (b?.dataset.level) { botLevel = +b.dataset.level; put($('bseg'), botSeg()); }
  if (b?.dataset.lane) { botEdit.pos = b.dataset.lane; put($('bseg'), botSeg()); }
  if (b?.dataset.botchamp) { closeSheet(); putBot(+b.dataset.botchamp); }
  if (b?.dataset.botsave !== undefined) { closeSheet(); putBot(botEdit.champion); }
  if (b?.dataset.runechamp) { runeChamp = +b.dataset.runechamp; draft = null; dirty = false; closeSheet(); render(); }
});
$('sheet').addEventListener('input', e => { if (e.target.id === 'rq') put($('rgrid'), champGrid(e.target.value)); if (e.target.id === 'bq') put($('bgrid'), botGrid(e.target.value)); });
const champGrid = v => D.champions.filter(x => x.id < 3000 && x.key.includes(norm(v))).map(x => `<button class="champ" data-k="r${x.id}" data-runechamp="${x.id}"><span class="pic">${champImg(x.id)}</span><span class="n">${esc(x.name)}</span></button>`).join('');

// ---------- bağlantı kodu ----------
document.body.addEventListener('input', async e => {
  if (e.target.id !== 'code') return;
  const v = e.target.value = e.target.value.replace(/\D/g, '');
  if (v.length !== 6) return;
  try {
    const r = await send('/api/code', { code: v });
    if (!r.ok) { e.target.value = ''; return toast('Kod yanlış. Bilgisayardaki güncel koda bak.', true); }
    location.hash = (await r.json()).token; // değişince connect() çalışır
  } catch { toast('Bilgisayara ulaşılamadı.', true); }
});

// ---------- dokunuşlar ----------
$('q').addEventListener('input', () => { document.querySelector('main').scrollTop = 0; render(); });
$('q').addEventListener('keydown', e => { if (e.key === 'Enter' && !e.isComposing) { e.preventDefault(); finding = false; $('q').blur(); render(); } });
document.body.addEventListener('click', async e => {
  if (spellOpen >= 0 && !e.target.closest('.spells,.pop')) { spellOpen = -1; render(); }
  const b = e.target.closest('button'); if (!b || b.disabled || b.closest('#sheet')) return;
  const d = b.dataset, c = stage();
  if (d.tab) { tab = d.tab; board = false; document.querySelector('main').scrollTop = 0; pillShrink(false); return render(); }
  if (d.find !== undefined) { finding = true; tab = 'champs'; board = false; pillShrink(false); render(); return $('q').focus(); }
  if (d.unfind !== undefined) { $('q').value = ''; finding = false; $('q').blur(); return render(); }
  if (d.do === 'accept' && S.ready) { // animasyon LoL'ün yanıtını beklemeden, dokununca başlar
    okAt = performance.now(); S.ready.playerResponse = 'Accepted';
    const r = await act('accept'); if (r.error !== undefined) { okAt = 0; if (S.ready) S.ready.playerResponse = 'None'; }
    return;
  }
  if (d.do) return act(d.do);
  if (d.view !== undefined) return void openView(+d.view || d.view);
  if (d.pl) { const g = games[view], cur = shownPl < 0 ? g.players.findIndex(p => p.me) : shownPl; shownPl = cur === +d.pl ? 99 : +d.pl; return render(); }
  if (d.say !== undefined) return say();
  if (d.home) return goHome(+d.home);
  if (d.auto !== undefined) { const was = !!S.auto; S.auto = !was; render(); const r = await act('auto', { on: !was }); if (r.error !== undefined) { S.auto = was; render(); } return; }
  if (d.inv) return act(d.yes !== undefined ? 'invite-accept' : 'invite-decline', { id: d.inv });
  if (d.dodge !== undefined && c) return sheet('Seçimden çıkılsın mı?', c.custom ? '' : 'LoL kapanıp yeniden açılır. Sıra cezası alırsın, derecelide LP de düşer.',
    [{ label: 'Seçimden çık', red: true, run: () => { if (cs()) { toast('Çıkılıyor'); act('dodge'); } } }]);
  if (d.map !== undefined) { mapSel = d.map; return go(render); }
  if (d.queue) return act('lobby', { queueId: +d.queue });
  if (d.bot) return botSheet(d.bot, d.team);
  if (d.side) return act('side', { team: d.side });
  if (d.invites !== undefined) return inviteSheet();
  if (d.slotopen !== undefined) return go(() => openSlot(+d.slotopen));
  if (d.slotswap !== undefined) return act('slot', { at: 0, swap: true });
  if (d.partyready !== undefined) return act('party-ready', { on: !S.lobby.ready });
  if (d.qpos && c?.quick) { if (d.qpos !== c.position) act('slot', { at: slotAt, pos: d.qpos }); return; }
  if (d.rs) { roleSlot = d.rs; return render(); }
  if (d.role) {
    const L = S.lobby, v = { first: L.first, second: L.second, [d.role]: d.v }, none = x => !x || x === 'UNSELECTED';
    if (d.role === 'first' && d.v === L.second && d.v !== 'FILL') v.second = L.first; // yerlerini değiştir
    if (d.role === 'first' && d.v !== 'FILL' && none(L.second)) roleSlot = 'second';
    if (v.first === 'FILL') v.second = 'UNSELECTED'; else if (!v.second || v.second === 'UNSELECTED') v.second = 'FILL';
    return act('positions', v);
  }
  if (d.champ && c) {
    picked = +d.champ; render();
    const r = c.quick ? await act('slot', { at: slotAt, champion: picked }) : await act('hover', { id: picked, mode: c.mode });
    if (r?.error !== undefined) { picked = 0; render(); }
    return;
  }
  if (d.mate) return swapSheet(+d.mate);
  if (d.swap) return act('swap', { kind: d.kind, id: +d.swap, act: d.act });
  if (d.board !== undefined && c) { if (tab !== 'champs') { tab = 'champs'; board = c.mode !== 'done' || !!c.bench; } else board = !board; finding = false; document.querySelector('main').scrollTop = 0; return render(); }
  if (b.closest('#pright') && !$('pill').classList.contains('right')) return; // kaybolurken dokunulan tik sayılmaz
  if (d.lock !== undefined && c) return lockIn(c);
  if (d.native) return native({ cmd: d.native });
  if (d.bench) return act('bench', { id: +d.bench });
  if (d.deal && c) { if (locking || b.classList.contains('dfresh')) return; picked = +d.deal; await lockIn(c); if (!locking) { picked = 0; render(); } return; }
  if (d.skin) {
    if (unpeeked && b.classList.contains('skin')) return; // balonu kapatan dokunuş kostümü değiştirmesin
    const close = peek === +d.skin;
    peek = b.classList.contains('dot') && !close ? +d.skin : 0; skinTap = performance.now(); render();
    if (close) return;
    if (d.card) {
      document.querySelector(`.skins [data-k="s${d.card}"]`)?.scrollIntoView({ inline: 'center', block: 'nearest', behavior: calm.matches ? 'auto' : 'smooth' });
      if (+d.skin === c.skin) return;
    }
    return c.quick ? act('slot', { at: slotAt, skin: +d.skin }) : act('skin', { id: +d.skin });
  }
  if (d.slot) { spellOpen = spellOpen === +d.slot ? -1 : +d.slot; return render(); }
  if (d.spell && c) {
    const s = c.spells.slice(), id = +d.spell, at = spellOpen, other = 1 - at;
    if (s[other] === id) s[other] = s[at]; // aynı büyüyse yer değiştir
    s[at] = id; spellOpen = -1; render();
    return c.quick ? act('slot', { at: slotAt, spell1: s[0], spell2: s[1] }) : act('spells', { spell1: s[0], spell2: s[1] });
  }
  if (d.p) return runeTap(b);
  if (d.primary) {
    const id = +d.primary; if (id === draft.primary) return;
    const sub = by.style[id].allowedSubStyles.includes(draft.sub) ? draft.sub : by.style[id].allowedSubStyles[0];
    draft = { ...draft, primary: id, main: runeRows(id).map(() => 0), sub, second: sub === draft.sub ? draft.second : [] }; dirty = true; return render();
  }
  if (d.sub) { if (+d.sub !== draft.sub) { draft.sub = +d.sub; draft.second = []; dirty = true; render(); } return; }
  if (d.src) {
    const s = d.src === 'preset' ? presets.filter(p => p.champion === runeChamp)[+d.i] : d.src === 'suggest' ? suggestions[+d.i] : pageSrc(S.pages[+d.i]);
    const n = s && toDraft(s); if (n) { draft = n; dirty = false; render(); } return;
  }
  if (d.apply !== undefined) return applyRunes();
  if (d.save !== undefined) {
    const now = { champion: runeChamp, primary: draft.primary, sub: draft.sub, perks: flat(draft) };
    const mine = presets.filter(p => p.champion === runeChamp);
    const store = async p => { const r = await act('preset-save', p, 'Kaydedildi'); if (r?.data) { presets = r.data; dirty = false; render(); } };
    return sheet('Rünü kaydet', `${by.champ[runeChamp].name} seçtiğinde bu rün hazır gelir.`,
      [{ label: 'Yeni kayıt oluştur', main: true, run: name => store({ ...now, name: (name || '').trim() || 'Rünüm' }) },
       ...mine.map(p => ({ label: `“${p.name}” kaydını güncelle`, run: () => store({ ...now, id: p.id, name: p.name }) }))],
      `<input id="name" maxlength="24" placeholder="Kayıt adı" value="${esc(by.perk[draft.main[0]]?.name?.slice(0, 24))}" aria-label="Kayıt adı">`);
  }
  if (d.del) {
    const p = presets.find(x => x.id === d.del);
    return sheet('Kayıt silinsin mi?', `“${p.name}” silinecek. LoL’deki rün sayfalarına dokunulmaz.`,
      [{ label: 'Sil', run: async () => { const r = await act('preset-delete', { id: p.id }, 'Silindi'); if (r?.data) { presets = r.data; render(); } } }]);
  }
  if (d.champpick !== undefined) return sheet('Hangi şampiyon?', '', [], `<input id="rq" type="search" placeholder="Şampiyon ara" aria-label="Şampiyon ara"><div class="grid" id="rgrid" style="min-height:40dvh;align-content:start">${champGrid('')}</div>`);
});

render();
connect();
