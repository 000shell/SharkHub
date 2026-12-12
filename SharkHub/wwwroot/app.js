'use strict';
// SharkHub UI. Talks to the C# host through WebView2 messages; falls back to demo data in a plain browser.

const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const clone = o => JSON.parse(JSON.stringify(o));

// ------------------------------------------------------------------ bridge
const host = window.chrome && window.chrome.webview;
const pending = new Map();
let rid = 1;
const listeners = {};
const api = {
  call(cmd, data = {}) {
    if (!host) return Promise.resolve(DEMO.handle(cmd, data));
    return new Promise((res, rej) => {
      const id = rid++;
      pending.set(id, { res, rej });
      host.postMessage({ rid: id, cmd, ...data });
    });
  },
  on(type, fn) { (listeners[type] ||= []).push(fn); },
};
if (host) host.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'reply') {
    const p = pending.get(m.rid); if (!p) return; pending.delete(m.rid);
    m.error ? p.rej(new Error(m.error)) : p.res(m.data);
  } else (listeners[m.type] || []).forEach(f => f(m));
});

// ------------------------------------------------------------------ data
let cfg, state = {}, keyList = [], dpiMax = 22000, startup = false;
let tab = 'buttons', selBtn = 'left', selMacro = 0, recording = null, logLines = [], scriptLines = [];

// Physical buttons, numbered like the pins on the photo. x/y are fractions of the product photo.
const BUTTONS = [
  { id: 'left', n: 1, name: 'Botão esquerdo', x: .27, y: .17 },
  { id: 'right', n: 2, name: 'Botão direito', x: .73, y: .17 },
  { id: 'middle', n: 3, name: 'Clique da roda', x: .5, y: .21 },
  { id: 'wheelup', n: 4, name: 'Roda para cima', x: .5, y: .09 },
  { id: 'wheeldown', n: 5, name: 'Roda para baixo', x: .5, y: .33 },
  { id: 'forward', n: 6, name: 'Lateral da frente', x: .02, y: .39 },
  { id: 'back', n: 7, name: 'Lateral de trás', x: .02, y: .55 },
  { id: 'dpi', n: 8, name: 'Botão DPI (embaixo do mouse)', x: null, y: null },
];
const LUA_ARG = { left: 1, right: 2, middle: 3, back: 4, forward: 5, dpi: 6 };
const DEFAULTS = { left: 'Clique esquerdo', right: 'Clique direito', middle: 'Clique do meio', back: 'Voltar', forward: 'Avançar', dpi: 'Trocar DPI', wheelup: 'Rolar para cima', wheeldown: 'Rolar para baixo' };

const ACTIONS = {
  mouse: [[0x02, 'Clique esquerdo'], [0x03, 'Clique direito'], [0x04, 'Clique do meio'], [0x05, 'Voltar'], [0x06, 'Avançar'],
    [0x07, 'Clique duplo'], [0x08, 'Clique contínuo (segurar)'], [0x09, 'Rolar para cima'], [0x0A, 'Rolar para baixo']],
  dpi: [[0x0D, 'Trocar DPI (próximo nível)'], [0x0E, 'Aumentar DPI'], [0x0F, 'Diminuir DPI'], [0x10, 'Sniper (DPI baixo enquanto segura)']],
  media: [[0x18, 'Play / Pause'], [0x17, 'Próxima música'], [0x16, 'Música anterior'], [0x19, 'Parar'], [0x1A, 'Mudo'], [0x1B, 'Volume +'], [0x1C, 'Volume −']],
  system: [[0x34, 'Trocar perfil do mouse'], [0x28, 'Trocar polling rate'], [0x29, 'Trocar efeito de luz'], [0x30, 'Ligar/desligar luz'],
    [0x14, 'Menu Iniciar'], [0x1D, 'Calculadora'], [0x23, 'Meu computador'], [0x25, 'Navegador']],
};
const KINDS = [
  ['default', 'Função original'], ['key', 'Tecla do teclado'], ['mouse', 'Ação do mouse'], ['dpi', 'DPI'], ['media', 'Mídia'], ['system', 'Sistema'],
  ['macro', 'Macro'], ['script', 'Enviar para o script Lua'], ['disabled', 'Desativado (não faz nada)'],
];
const TRIGGERS = [['press', 'Ao apertar'], ['release', 'Ao soltar'], ['hold', 'Enquanto segurar (repete)'], ['toggle', 'Liga / desliga (aperta uma vez liga, outra desliga)']];
const LIGHT_MODES = [['Off', 'Desligada'], ['Static', 'Cor fixa'], ['Breathing', 'Respiração (pulsando)'], ['Neon', 'Arco-íris'], ['ColorBreathing', 'Respiração colorida'], ['StaticDpi', 'Cor do nível de DPI'], ['BreathingDpi', 'Respiração na cor do DPI']];
const SWATCHES = ['#00E5FF', '#0077FF', '#7B2DFF', '#FF2DCE', '#FF2D2D', '#FF8A00', '#FFD12D', '#2DFF6E', '#00FFB3', '#FFFFFF', '#FF5E7E', '#A0FF2D', '#2DCBFF', '#B48CFF', '#FFB86B', '#8A8A99'];
const MOUSE_COLORS = [['black', '#1a1a1d'], ['white', '#f2f2f2'], ['red', '#e0262b']];

const profile = () => cfg.Profiles.find(p => p.Id === state.activeId) || cfg.Profiles[0];

// ------------------------------------------------------------------ helpers
let saveTimer;
function save(now = false) {
  clearTimeout(saveTimer);
  const go = () => api.call('saveConfig', { config: cfg }).catch(e => toast(e.message, 'err'));
  now ? go() : (saveTimer = setTimeout(go, 350));
}
function toast(msg, kind = '') {
  const t = document.createElement('div');
  t.className = 'toast ' + kind; t.textContent = msg;
  $('#toasts').appendChild(t);
  setTimeout(() => t.remove(), 4000);
}
function modal(title, body, buttons) {
  const bg = document.createElement('div');
  bg.className = 'modal-bg';
  bg.innerHTML = `<div class="modal"><header>${esc(title)}</header><div class="body"></div><footer></footer></div>`;
  const b = $('.body', bg); typeof body === 'string' ? (b.innerHTML = body) : b.appendChild(body);
  const close = () => bg.remove();
  (buttons || [['Fechar', 'btn']]).forEach(([label, cls, fn]) => {
    const btn = document.createElement('button'); btn.className = cls || 'btn'; btn.textContent = label;
    btn.onclick = async () => { if (!fn || (await fn()) !== false) close(); };
    $('footer', bg).appendChild(btn);
  });
  bg.addEventListener('mousedown', e => { if (e.target === bg) close(); });
  document.body.appendChild(bg);
  return { el: bg, close };
}
function confirmBox(title, text, okLabel, fn) {
  modal(title, `<p style="margin:0">${text}</p>`, [['Cancelar', 'btn'], [okLabel, 'btn primary', fn]]);
}
function snapDpi(v) {
  v = Math.max(50, Math.min(dpiMax, Math.round(v)));
  if (v <= 10000) return Math.round(v / 50) * 50;
  if (v <= 20000) return Math.round(v / 100) * 100;
  return Math.round(v / 200) * 200;
}
const keyLabel = name => (keyList.find(k => k.Name === name) || {}).Label || (name || '?').toUpperCase();
const actionName = v => ([...ACTIONS.mouse, ...ACTIONS.dpi, ...ACTIONS.media, ...ACTIONS.system].find(x => x[0] === v) || [0, 'Ação'])[1];
const opts = (list, cur) => list.map(([v, n]) => `<option value="${v}" ${String(v) === String(cur) ? 'selected' : ''}>${esc(n)}</option>`).join('');
const MOD_NAMES = { lctrl: 'Ctrl', lshift: 'Shift', lalt: 'Alt', lgui: 'Win' };

function describe(a, id) {
  if (!a || a.Kind === 'default') return DEFAULTS[id];
  switch (a.Kind) {
    case 'disabled': return 'Desativado';
    case 'key': return [...(a.Mods || []).map(m => MOD_NAMES[m] || m), keyLabel(a.Key)].join(' + ');
    case 'macro': return `Macro "${a.Macro}" · ${(TRIGGERS.find(t => t[0] === a.Trigger) || TRIGGERS[0])[1].split(' (')[0].toLowerCase()}`;
    case 'fwmacro': return `Macro "${a.Macro}" · ao apertar`;
    case 'script': return 'Script Lua';
    default: return actionName(a.Action);
  }
}
const needsApp = a => a && (a.Kind === 'macro' || a.Kind === 'fwmacro' || a.Kind === 'script');

// ------------------------------------------------------------------ top bar
function renderTop() {
  const p = profile();
  $('#profName').textContent = p.Name;
  $$('#tabs button').forEach(b => b.classList.toggle('on', b.dataset.tab === tab));
  $('#btnSettings').classList.toggle('on', tab === 'settings');
  const s = [];
  if (!state.connected) s.push('<span><span class="dot bad"></span>Mouse não encontrado</span>');
  else {
    s.push(`<span><span class="dot ok"></span>X11 conectado (${esc(state.mode)})</span>`);
    if (state.battery >= 0) s.push(`<span>Bateria ${state.battery}%${state.charging ? ' (carregando)' : ''}</span>`);
  }
  if (state.busy) s.push('<span><span class="dot warn"></span>Salvando no mouse…</span>');
  else if (state.error) s.push(`<span title="${esc(state.error)}"><span class="dot warn"></span>Mexa o mouse para salvar</span>`);
  $('#status').innerHTML = s.join('');
  const b = $('#banner');
  b.classList.toggle('hidden', !state.guard);
  if (state.guard) b.textContent = `Anti-cheat aberto (${state.guardReason}): macros de software e Lua estão pausados. DPI, botões e luz continuam funcionando.`;
}

function openProfMenu() {
  const m = $('#profMenu');
  $('#profBtn').classList.toggle('open', m.classList.contains('hidden'));
  if (!m.classList.contains('hidden')) return m.classList.add('hidden');
  m.innerHTML = cfg.Profiles.map(p => `<div class="mi ${p.Id === state.activeId ? 'sel' : ''}" data-id="${p.Id}"><span>${esc(p.Name)}</span><small>${p.Exe ? esc(p.Exe) : 'padrão'}</small></div>`).join('') +
    `<hr><div class="mi" data-act="add">+ Adicionar jogo</div>
     <div class="mi" data-act="manage">Renomear / excluir perfis</div>
     <div class="mi" data-act="auto"><span>Trocar sozinho ao abrir o jogo</span><small>${state.persistent ? 'desligado' : 'ligado'}</small></div>`;
  m.classList.remove('hidden');
  m.onclick = e => {
    const it = e.target.closest('.mi'); if (!it) return;
    m.classList.add('hidden');
    if (it.dataset.id) { state.activeId = it.dataset.id; api.call('activate', { id: it.dataset.id, persistent: !!state.persistent }); render(); }
    else if (it.dataset.act === 'add') addGame();
    else if (it.dataset.act === 'manage') manageProfiles();
    else if (it.dataset.act === 'auto') api.call('activate', { id: state.activeId, persistent: !state.persistent });
  };
}
document.addEventListener('mousedown', e => { if (!e.target.closest('.prof')) $('#profMenu').classList.add('hidden'); });

// ------------------------------------------------------------------ mouse photo
function mouseHtml(withPins) {
  const color = cfg.MouseColor || 'black';
  const pins = withPins ? BUTTONS.filter(b => b.x != null).map(b =>
    `<div class="pin ${b.id === selBtn ? 'sel' : ''}" data-btn="${b.id}" style="left:${b.x * 100}%;top:${b.y * 100}%" title="${b.name}">${b.n}</div>`).join('') : '';
  return `<div class="mouse"><img src="img/x11-${color}.png" alt="Attack Shark X11"><div class="led" id="led"></div>${pins}</div>`;
}
function paintLed() {
  const el = $('#led'); if (!el) return;
  const p = profile(), L = p.Light, dpiColor = p.Dpi.Colors[p.Dpi.Current - 1] || '#fff';
  const c = L.Mode.includes('Dpi') ? dpiColor : L.Mode === 'Neon' || L.Mode === 'ColorBreathing' ? '#ff2d2d' : L.Color;
  const dur = (6 - L.Speed) * 0.8 + 's';
  el.style.background = L.Mode === 'Off' ? '#222' : c;
  el.style.boxShadow = L.Mode === 'Off' ? 'none' : `0 0 10px 2px ${c}`;
  el.style.opacity = L.Mode === 'Off' ? 1 : 0.4 + L.Brightness / 8 * 0.6;
  el.style.animation = L.Mode.includes('Breathing') ? `breathe ${dur} ease-in-out infinite` : L.Mode === 'Neon' ? `neon ${dur} linear infinite` : 'none';
  if (L.Mode === 'ColorBreathing') el.style.animation = `breathe ${dur} ease-in-out infinite, neon ${dur} linear infinite`;
}
function bindPins() {
  $$('.pin').forEach(p => p.onclick = () => { selBtn = p.dataset.btn; render(); });
}

// ------------------------------------------------------------------ views
const ICONS = {
  x: '<path d="M18 6 6 18M6 6l12 12"/>', up: '<path d="M12 19V5M5 12l7-7 7 7"/>', down: '<path d="M12 5v14M19 12l-7 7-7-7"/>',
  clock: '<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>', hourglass: '<path d="M6 3h12M6 21h12M7 3c0 5 5 6 5 9s-5 4-5 9M17 3c0 5-5 6-5 9s5 4 5 9"/>',
};
function ic(n) { return `<svg class="i" viewBox="0 0 24 24">${ICONS[n]}</svg>`; }

let lastKey = null;
function moveInk() {
  const ink = $('#ink'), on = $('#tabs button.on');
  if (!ink) return;
  if (!on) { ink.style.width = '0'; return; }
  ink.style.left = on.offsetLeft + 'px'; ink.style.width = on.offsetWidth + 'px';
}
window.addEventListener('resize', moveInk);

function render() {
  renderTop();
  moveInk();
  const v = $('#view');
  v.classList.toggle('enter', lastKey !== tab);
  lastKey = tab;
  setTimeout(() => $$('.brow,.mrow').forEach((e, i) => e.style.setProperty('--n', i)), 0);
  ({ buttons: buttonsView, dpi: dpiView, light: lightView, macros: macroView, lua: luaView, settings: settingsView }[tab])(v);
  paintLed();
}

// ---------- buttons
function buttonsView(v) {
  const p = profile();
  const a = p.Buttons[selBtn] || { Kind: 'default' };
  const b = BUTTONS.find(x => x.id === selBtn);
  v.innerHTML = `<div class="split">
    <div class="stage">${mouseHtml(true)}</div>
    <div class="side">
      <h2>Botões</h2>
      <p class="lead">Clique num número na foto ou na lista e escolha o que o botão faz. Perfil: <b>${esc(p.Name)}</b></p>
      <div class="blist">${BUTTONS.map(x => {
        const ax = p.Buttons[x.id];
        return `<div class="brow ${x.id === selBtn ? 'sel' : ''}" data-btn="${x.id}"><div class="num">${x.n}</div>
          <div><div class="nm">${x.name}</div><div class="act">${esc(describe(ax, x.id))}${needsApp(ax) ? '<span class="need">precisa do SharkHub aberto</span>' : ''}</div></div></div>`;
      }).join('')}</div>
      <div class="card" id="editor"></div>
    </div></div>`;
  bindPins();
  $$('.brow').forEach(r => r.onclick = () => { selBtn = r.dataset.btn; render(); });
  buttonEditor($('#editor'), p, b, a);
}

function buttonEditor(el, p, b, a) {
  const kind = a.Kind === 'fwmacro' ? 'macro' : a.Kind;
  let extra = '';
  if (kind === 'key') {
    extra = `<div class="field"><label>Tecla</label><select id="eKey">${keyList.map(k => `<option value="${k.Name}" ${k.Name === a.Key ? 'selected' : ''}>${esc(k.Label)}</option>`).join('')}</select></div>
      <div class="field"><label>Junto com (opcional)</label><div class="checks">${Object.entries(MOD_NAMES).map(([k, n]) =>
        `<label><input type="checkbox" data-mod="${k}" ${(a.Mods || []).includes(k) ? 'checked' : ''}> ${n}</label>`).join('')}</div></div>`;
  } else if (ACTIONS[kind]) {
    extra = `<div class="field"><label>Ação</label><select id="eAct">${opts(ACTIONS[kind], a.Action)}</select></div>`;
  } else if (kind === 'macro') {
    const m = cfg.Macros.find(x => x.Name === a.Macro);
    extra = cfg.Macros.length === 0
      ? `<div class="info">Você ainda não tem macros. <a href="#" id="goMacros" style="color:var(--accent)">Criar uma macro</a></div>`
      : `<div class="field"><label>Qual macro</label><select id="eMacro">${opts(cfg.Macros.map(x => [x.Name, x.Name + (x.Firmware ? ' (no mouse)' : '')]), a.Macro)}</select></div>
         ${false
           ? `<div class="info">Macro salva no mouse: dispara <b>ao apertar</b>. Para "ao soltar" ou "enquanto segurar", mude a macro para "Roda no SharkHub" na aba Macros.</div>`
           : `<div class="field"><label>Quando rodar</label><select id="eTrig">${opts(TRIGGERS, a.Trigger || 'press')}</select></div>`}`;
  } else if (kind === 'script') {
    extra = LUA_ARG[b.id]
      ? `<div class="info">No script este botão chega em <code>OnEvent("MOUSE_BUTTON_PRESSED", ${LUA_ARG[b.id]})</code> e <code>MOUSE_BUTTON_RELEASED</code>. Escreva o script na aba <b>Script Lua</b>.</div>`
      : `<div class="info">No script este botão chega como evento de botão. Escreva o script na aba <b>Script Lua</b>.</div>`;
  }
  const canKeep = ['left', 'right', 'middle', 'back', 'forward'].includes(b.id);
  if ((kind === 'macro' || kind === 'script') && canKeep)
    extra += `<div class="field"><div class="checks"><label><input type="checkbox" id="eKeep" ${a.KeepOriginal !== false ? 'checked' : ''}> Manter a função original do botão (recomendado)</label></div></div>`;
  else if (kind === 'macro' || kind === 'script')
    extra += '<div class="info sw">Este botão perde a função normal enquanto tiver macro ou script (não dá para manter).</div>';
  const where = needsApp(a)
    ? (canKeep && a.KeepOriginal !== false ? '<div class="info sw">O botão continua clicando normal. O SharkHub só observa quando você aperta e solta. Precisa dele aberto e pausa com anti-cheat.</div>' : '<div class="info sw">Funciona só com o SharkHub aberto. Pausa sozinho quando um anti-cheat estiver aberto (o botão volta à função original).</div>')
    : '<div class="info fw">Salvo no próprio mouse: funciona em qualquer jogo, mesmo com o SharkHub fechado.</div>';
  el.innerHTML = `<div class="title">${b.n}. ${b.name}</div>
    <div class="field"><label>O que esse botão faz</label><select id="eKind">${opts(KINDS, kind)}</select></div>
    ${extra}${where}
    ${a.Kind !== 'default' ? '<div style="margin-top:12px"><button class="btn small" id="eReset">Voltar ao original</button></div>' : ''}`;

  const set = na => {
    if (!na || na.Kind === 'default') delete p.Buttons[b.id]; else p.Buttons[b.id] = na;
    if (b.id === 'left' && na && !(na.Kind === 'default' || (na.Kind === 'mouse' && na.Action === 0x02)))
      toast('Atenção: o botão esquerdo deixou de clicar. Para desfazer use "Voltar ao original".', 'err');
    save(); render();
  };
  $('#eKind').onchange = e => {
    const k = e.target.value;
    if (k === 'key') set({ Kind: 'key', Key: keyList[0] && keyList.find(x => x.Name === 'f') ? 'f' : keyList[0].Name, Mods: [] });
    else if (ACTIONS[k]) set({ Kind: k, Action: ACTIONS[k][0][0] });
    else if (k === 'macro') {
      const m = cfg.Macros[0];
      if (!m) { buttonEditor(el, p, b, { Kind: 'macro' }); return; } // nothing to assign yet: just show the 'create a macro' hint
      set({ Kind: 'macro', Macro: m.Name, Trigger: 'press' });
    } else set({ Kind: k });
  };
  const key = $('#eKey'); if (key) key.onchange = () => set({ ...a, Key: key.value });
  $$('[data-mod]', el).forEach(c => c.onchange = () => set({ ...a, Mods: $$('[data-mod]', el).filter(x => x.checked).map(x => x.dataset.mod) }));
  const act = $('#eAct'); if (act) act.onchange = () => set({ ...a, Action: +act.value });
  const mac = $('#eMacro'); if (mac) mac.onchange = () => { const m = cfg.Macros.find(x => x.Name === mac.value); set({ Kind: 'macro', Macro: m.Name, Trigger: a.Trigger || 'press' }); };
  const keep = $('#eKeep'); if (keep) keep.onchange = () => set({ ...a, KeepOriginal: keep.checked });
  const trig = $('#eTrig'); if (trig) trig.onchange = () => set({ ...a, Trigger: trig.value });
  const gm = $('#goMacros'); if (gm) gm.onclick = e => { e.preventDefault(); tab = 'macros'; render(); };
  const rs = $('#eReset'); if (rs) rs.onclick = () => set({ Kind: 'default' });
}

// ---------- dpi
function dpiView(v) {
  const p = profile(), D = p.Dpi;
  const cur = D.Stages[D.Current - 1] || D.Stages[0];
  v.innerHTML = `<div class="split">
    <div class="stage"><div class="dpi-now"><div class="v">${cur}</div><div class="l">DPI ao ativar o perfil "${esc(p.Name)}"</div></div>${mouseHtml(false)}</div>
    <div class="side">
      <h2>DPI</h2>
      <p class="lead">O botão DPI alterna entre estes níveis. Marque qual nível começa ativo.</p>
      ${D.Stages.map((s, i) => `<div class="stg ${D.Current === i + 1 ? 'cur' : ''}">
        <div class="n">${i + 1}</div>
        <input type="color" data-ci="${i}" value="${(D.Colors[i] || '#ffffff').toLowerCase()}" title="Cor da luz neste nível">
        <input type="number" data-si="${i}" value="${s}" min="50" max="${dpiMax}" step="50">
        <label><input type="radio" name="cur" data-cur="${i + 1}" ${D.Current === i + 1 ? 'checked' : ''}> inicial</label>
        <button class="x" data-del="${i}" title="Remover" ${D.Stages.length <= 1 ? 'disabled' : ''}>${ic('x')}</button></div>`).join('')}
      ${D.Stages.length < 8 ? '<button class="btn small" id="addStage" style="margin-top:6px">+ Adicionar nível</button>' : ''}
      <h3>Polling rate</h3>
      <div class="seg" id="poll">${[125, 250, 500, 1000].map(r => `<button class="${p.Polling === r ? 'on' : ''}" data-r="${r}">${r} Hz</button>`).join('')}</div>
      <h3>Extras</h3>
      <div class="toggle ${D.AngleSnap ? 'on' : ''}" id="snap"><div>Angle snapping<div class="d">Deixa linhas retas mais retas (ruim para mira)</div></div><div class="sw-ui"></div></div>
      <div class="toggle ${D.Ripple ? 'on' : ''}" id="ripple"><div>Ripple control<div class="d">Reduz tremidas em DPI alto</div></div><div class="sw-ui"></div></div>
    </div></div>`;
  $$('[data-si]').forEach(inp => inp.onchange = () => { D.Stages[+inp.dataset.si] = snapDpi(+inp.value || 800); save(); render(); });
  $$('[data-ci]').forEach(inp => inp.onchange = () => { D.Colors[+inp.dataset.ci] = inp.value.toUpperCase(); save(); render(); });
  $$('[data-cur]').forEach(r => r.onchange = () => { D.Current = +r.dataset.cur; save(); render(); });
  $$('[data-del]').forEach(b => b.onclick = () => { const i = +b.dataset.del; D.Stages.splice(i, 1); D.Colors.splice(i, 1); D.Current = Math.min(D.Current, D.Stages.length); save(); render(); });
  const add = $('#addStage'); if (add) add.onclick = () => { D.Stages.push(snapDpi((D.Stages[D.Stages.length - 1] || 400) * 2)); D.Colors.push(SWATCHES[D.Stages.length % SWATCHES.length]); save(); render(); };
  $$('#poll button').forEach(b => b.onclick = () => { p.Polling = +b.dataset.r; save(); render(); });
  $('#snap').onclick = () => { D.AngleSnap = !D.AngleSnap; save(); render(); };
  $('#ripple').onclick = () => { D.Ripple = !D.Ripple; save(); render(); };
}

// ---------- light
function lightView(v) {
  const p = profile(), L = p.Light;
  const usesColor = ['Static', 'Breathing'].includes(L.Mode);
  v.innerHTML = `<div class="split">
    <div class="stage">${mouseHtml(false)}</div>
    <div class="side">
      <h2>Luz</h2>
      <p class="lead">Efeito salvo no mouse para o perfil <b>${esc(p.Name)}</b>. A prévia aparece no LED da foto.</p>
      <h3>Efeito</h3>
      <div class="radios">${LIGHT_MODES.map(([k, n]) => `<label><input type="radio" name="lm" value="${k}" ${L.Mode === k ? 'checked' : ''}> ${n}</label>`).join('')}</div>
      ${usesColor ? `<h3>Cor</h3>
        <div class="swatches">${SWATCHES.map(c => `<div class="${L.Color.toUpperCase() === c ? 'on' : ''}" data-c="${c}" style="background:${c}"></div>`).join('')}</div>
        <div class="row"><input type="color" id="pick" value="${L.Color.toLowerCase()}" style="width:40px;height:32px;border:0;background:none;padding:0"><span class="muted">Outra cor: ${L.Color}</span></div>` : ''}
      ${L.Mode.includes('Dpi') ? '<div class="info">A cor muda conforme o nível de DPI. As cores ficam na aba DPI.</div>' : ''}
      ${L.Mode !== 'Off' ? `<h3>Brilho</h3><input type="range" min="1" max="8" value="${L.Brightness}" id="bright">` : ''}
      ${!['Off', 'Static', 'StaticDpi'].includes(L.Mode) ? `<h3>Velocidade</h3><input type="range" min="1" max="5" value="${L.Speed}" id="speed">` : ''}
    </div></div>`;
  $$('[name=lm]').forEach(r => r.onchange = () => { L.Mode = r.value; save(); render(); });
  $$('[data-c]').forEach(s => s.onclick = () => { L.Color = s.dataset.c; save(); render(); });
  const pick = $('#pick'); if (pick) pick.onchange = () => { L.Color = pick.value.toUpperCase(); save(); render(); };
  const br = $('#bright'); if (br) br.oninput = () => { L.Brightness = +br.value; paintLed(); save(); };
  const sp = $('#speed'); if (sp) sp.oninput = () => { L.Speed = +sp.value; paintLed(); save(); };
}

// ---------- macros
const CODE2KEY = (() => {
  const m = { Space: 'spacebar', Enter: 'enter', Escape: 'escape', Backspace: 'backspace', Tab: 'tab', ShiftLeft: 'lshift', ShiftRight: 'rshift', ControlLeft: 'lctrl', ControlRight: 'rctrl',
    AltLeft: 'lalt', AltRight: 'ralt', MetaLeft: 'lgui', MetaRight: 'rgui', ArrowUp: 'up', ArrowDown: 'down', ArrowLeft: 'left', ArrowRight: 'right', Minus: 'minus', Equal: 'equal',
    BracketLeft: 'lbracket', BracketRight: 'rbracket', Backslash: 'backslash', Semicolon: 'semicolon', Quote: 'apostrophe', Backquote: 'tilde', Comma: 'comma', Period: 'period',
    Slash: 'slash', CapsLock: 'capslock', Insert: 'insert', Delete: 'delete', Home: 'home', End: 'end', PageUp: 'pageup', PageDown: 'pagedown', PrintScreen: 'printscreen',
    ScrollLock: 'scrolllock', Pause: 'pause', NumLock: 'numlock', NumpadAdd: 'numplus', NumpadSubtract: 'numminus', NumpadMultiply: 'numasterisk', NumpadDivide: 'numslash',
    NumpadDecimal: 'numperiod', NumpadEnter: 'numenter', ContextMenu: 'appkey', IntlBackslash: 'backslash', IntlRo: 'slash' };
  return code => m[code] || (code.startsWith('Key') ? code.slice(3).toLowerCase() : code.startsWith('Digit') ? code.slice(5) : code.startsWith('Numpad') ? 'num' + code.slice(6) : /^F\d+$/.test(code) ? code.toLowerCase() : null);
})();
const MOUSE_NAMES = [[1, 'clique esquerdo'], [3, 'clique direito'], [2, 'clique do meio'], [4, 'lateral voltar'], [5, 'lateral avançar']];

function fwBytes(m) {
  let bytes = 0;
  m.Steps.forEach((s, i) => {
    if (s.Type === 'delay') return;
    let wait = 0; for (let j = i + 1; j < m.Steps.length && m.Steps[j].Type === 'delay'; j++) wait += m.Steps[j].Ms;
    bytes += Math.max(10, wait) / 10 <= 127 ? 2 : 4;
  });
  return bytes;
}

function macroView(v) {
  const ms = cfg.Macros;
  if (selMacro >= ms.length) selMacro = Math.max(0, ms.length - 1);
  const m = ms[selMacro];
  v.innerHTML = `<div class="mac-layout">
    <div class="mac-list">
      <button class="btn primary" id="newMacro" style="width:100%;margin-bottom:12px">+ Nova macro</button>
      ${ms.map((x, i) => `<div class="mac-item ${i === selMacro ? 'sel' : ''}" data-mi="${i}">${esc(x.Name)}<small>${x.Firmware ? 'Salva no mouse' : 'Roda no SharkHub'} · ${x.Steps.filter(s => s.Type !== 'delay').length} ações</small></div>`).join('')
        || '<div class="muted" style="font-size:13px">Nenhuma macro. Crie uma e depois escolha ela num botão (aba Botões).</div>'}
    </div>
    <div class="mac-edit" id="macEdit"></div></div>`;
  $('#newMacro').onclick = () => {
    let n = 1; while (ms.some(x => x.Name === 'Macro ' + n)) n++;
    ms.push({ Name: 'Macro ' + n, Steps: [], Firmware: false, FwMode: 'once', Repeat: 1 });
    selMacro = ms.length - 1; save(); render();
  };
  $$('[data-mi]').forEach(r => r.onclick = () => { stopRecording(); selMacro = +r.dataset.mi; render(); });
  if (m) macroEditor($('#macEdit'), m);
}

function macroEditor(el, m) {
  el.innerHTML = `
    <div class="field"><label>Nome</label><input type="text" id="mName" value="${esc(m.Name)}" style="max-width:320px"></div>
    <div class="info sw" style="max-width:560px">A macro roda pelo SharkHub (precisa dele aberto e pausa com anti-cheat). Salvar macro no mouse está desativado: travou o X11.</div>
    <div class="field" style="margin-top:12px"><label>Repetir quantas vezes</label><input type="number" id="rep" value="${m.Repeat}" min="1" max="255" style="width:90px"></div>
    <h3>Ações</h3>
    <div class="row">
      <button class="btn small" id="recBtn">${recording ? '<i class="rec-sq"></i>Parar gravação' : '<i class="rec-dot on"></i>Gravar teclas'}</button>
      <button class="btn small" id="addKey">+ Tecla</button>
      <button class="btn small" id="addClick">+ Clique</button>
      <button class="btn small" id="addDelay">+ Espera</button>
      <div class="grow"></div>
      <button class="btn small danger" id="delMacro">Excluir macro</button>
    </div>
    <div class="recbox ${recording ? 'on' : ''}" id="recBox" tabindex="0">${recording ? 'Gravando: aperte as teclas (ou clique aqui dentro). As esperas entre elas são gravadas sozinhas.' : 'Dica: "Gravar teclas" captura o que você digitar, com os tempos reais.'}</div>
    <div id="tl"></div>
    <div id="steps"></div>`;

  $('#mName').onchange = e => {
    const old = m.Name, nn = e.target.value.trim() || old;
    cfg.Profiles.forEach(p => Object.values(p.Buttons).forEach(a => { if (a.Macro === old) a.Macro = nn; }));
    m.Name = nn; save(); render();
  };
  const rep = $('#rep'); if (rep) rep.onchange = () => { m.Repeat = Math.max(1, Math.min(255, +rep.value || 1)); save(); };
  $('#recBtn').onclick = () => recording ? stopRecording() : startRecording(m);
  $('#addKey').onclick = () => { const k = 'f'; m.Steps.push({ Type: 'key', Key: k, Down: true }, { Type: 'delay', Ms: 30 }, { Type: 'key', Key: k, Down: false }, { Type: 'delay', Ms: 50 }); save(); drawSteps(m); };
  $('#addClick').onclick = () => { m.Steps.push({ Type: 'mouse', Button: 1, Down: true }, { Type: 'delay', Ms: 30 }, { Type: 'mouse', Button: 1, Down: false }, { Type: 'delay', Ms: 50 }); save(); drawSteps(m); };
  $('#addDelay').onclick = () => {
    const rows = groupRows(m);
    if (rows.length) setWait(m, rows[rows.length - 1], rows[rows.length - 1].wait + 50); else m.Steps.push({ Type: 'delay', Ms: 50 });
    save(); drawSteps(m);
  };
  $('#delMacro').onclick = () => confirmBox('Excluir macro', `Excluir "${esc(m.Name)}"? Botões que usam ela voltam ao original.`, 'Excluir', () => {
    cfg.Profiles.forEach(p => Object.keys(p.Buttons).forEach(k => { if (p.Buttons[k].Macro === m.Name) delete p.Buttons[k]; }));
    cfg.Macros.splice(selMacro, 1); save(); render();
  });
  drawSteps(m);
}

// ---- macro steps view -------------------------------------------------------------
// Data stays a flat list (event / delay steps). The view groups every event with the wait that follows it,
// so each row reads: when it happens, ENTRADA (press) or SAÍDA (release), which key, how long until the next one.
const evLabel = s => s.Type === 'mouse' ? (MOUSE_NAMES.find(x => x[0] === s.Button) || [0, 'botão'])[1] : keyLabel(s.Key);
const evLane = s => s.Type === 'mouse' ? 'm' + s.Button : 'k' + s.Key;
const LANE_COLORS = ['#19b5e8', '#3ccf74', '#f0b43c', '#c678dd', '#ef5350', '#2dd4bf', '#f472b6', '#a3e635'];
const fmtMs = ms => ms >= 10000 ? (ms / 1000).toFixed(1).replace('.', ',') + ' s' : ms + ' ms';

function groupRows(m) {
  const rows = []; let i = 0, t = 0;
  const lead = [];
  while (i < m.Steps.length && m.Steps[i].Type === 'delay') lead.push(i++);
  if (lead.length) { const w = lead.reduce((a, j) => a + m.Steps[j].Ms, 0); rows.push({ ev: -1, delays: lead, wait: w, t: 0 }); t += w; }
  while (i < m.Steps.length) {
    const ev = i++, delays = [];
    while (i < m.Steps.length && m.Steps[i].Type === 'delay') delays.push(i++);
    const wait = delays.reduce((a, j) => a + m.Steps[j].Ms, 0);
    rows.push({ ev, delays, wait, t }); t += wait;
  }
  // pair each ENTRADA with the next SAÍDA of the same key, to show how long it was held
  const open = {};
  rows.forEach((r, n) => {
    if (r.ev < 0) return;
    const s = m.Steps[r.ev], lane = evLane(s);
    if (s.Down) { open[lane] = n; }
    else if (open[lane] != null) { const p = rows[open[lane]]; r.pair = open[lane]; p.pair = n; r.held = r.t - p.t; delete open[lane]; }
  });
  rows.total = t;
  return rows;
}

function setWait(m, row, ms) {
  ms = Math.max(0, Math.min(50000, Math.round(+ms || 0)));
  for (let k = row.delays.length - 1; k >= 0; k--) m.Steps.splice(row.delays[k], 1);
  if (ms > 0) m.Steps.splice(row.ev < 0 ? 0 : row.ev + 1, 0, { Type: 'delay', Ms: ms });
}

function timelineHtml(m, rows) {
  const total = rows.total, evs = rows.filter(r => r.ev >= 0);
  if (!evs.length) return '';
  const span = Math.max(total, 1), lanes = [], bars = [], open = {};
  evs.forEach(r => {
    const s = m.Steps[r.ev], lane = evLane(s);
    if (!lanes.includes(lane)) lanes.push(lane);
    if (s.Down) open[lane] = { lane, label: evLabel(s), start: r.t };
    else if (open[lane]) { bars.push({ ...open[lane], end: r.t }); delete open[lane]; }
  });
  Object.values(open).forEach(b => bars.push({ ...b, end: span, open: true }));
  const pct = v => v / span * 100;
  const ticks = [0, .25, .5, .75, 1].map(f => `<span style="left:${f * 100}%">${fmtMs(Math.round(span * f))}</span>`).join('');
  return `<div class="tl"><div class="tl-head"><b>Linha do tempo</b><span class="muted">duração total ${fmtMs(total)} · cada barra é uma tecla segurada</span></div>
    ${lanes.map((ln, i) => {
      const color = LANE_COLORS[i % LANE_COLORS.length], mine = bars.filter(b => b.lane === ln);
      return `<div class="lane"><div class="lane-name">${esc(mine[0] ? mine[0].label : '')}</div><div class="lane-track">${mine.map(b =>
        `<div class="bar ${b.open ? 'open' : ''}" style="left:${pct(b.start)}%;width:max(${pct(b.end - b.start)}%, 5px);background:${color}" title="${esc(b.label)}: aperta em ${fmtMs(b.start)}, solta em ${fmtMs(b.end)} (segura ${fmtMs(b.end - b.start)})"></div>`).join('')}</div></div>`;
    }).join('')}
    <div class="lane"><div class="lane-name"></div><div class="axis">${ticks}</div></div></div>`;
}

function drawSteps(m) {
  const rows = groupRows(m), box = $('#steps'), tl = $('#tl');
  if (!box) return;
  if (tl) tl.innerHTML = timelineHtml(m, rows);
  if (!rows.length) { box.innerHTML = '<div class="muted" style="margin-top:14px">Nenhuma ação ainda. Use "Gravar teclas" ou os botões acima.</div>'; return; }
  let n = 0;
  const delayRow = (r, ri, hold) => `<div class="mrow ${hold ? 'hold' : 'gap'}" data-ri="${ri}" data-delay="1"><span class="i"></span><span class="t">${fmtMs(r.t)}</span>
      <span class="badge ${hold ? 'hold' : 'gap'}">${hold ? ic('clock') + 'Segura' : ic('hourglass') + 'Espera'}</span>
      <span class="who wait"><input type="number" min="0" max="50000" value="${r.wait}"> ms<em class="held">${hold ? 'tempo com a tecla apertada' : r.ev < 0 ? 'antes de começar' : ri === rows.length - 1 ? 'até o fim da macro' : 'até a próxima ação'}</em></span><span></span></div>`;
  box.innerHTML = `<div class="mtable"><div class="mhead"><span>#</span><span>Quando</span><span>Tipo</span><span>Tecla / botão / tempo</span><span></span></div>` +
    rows.map((r, ri) => {
      if (r.ev < 0) return delayRow(r, ri, false);
      const s = m.Steps[r.ev], down = s.Down;
      const sel = s.Type === 'mouse'
        ? `<select class="mb">${opts(MOUSE_NAMES, s.Button)}</select>`
        : `<select class="key">${keyList.map(k => `<option value="${k.Name}" ${k.Name === s.Key ? 'selected' : ''}>${esc(k.Label)}</option>`).join('')}</select>`;
      const evRow = `<div class="mrow ${down ? 'in' : 'out'}" data-ri="${ri}"><span class="i">${++n}</span><span class="t">${fmtMs(r.t)}</span>
        <button class="dir ${down ? 'in' : 'out'}" title="Clique para trocar entre apertar e soltar">${down ? ic('down') + 'Entrada' : ic('up') + 'Saída'}</button>
        <span class="who">${sel}</span>
        <span class="acts"><button class="mv up" title="Subir">${ic('up')}</button><button class="mv dn" title="Descer">${ic('down')}</button><button class="mv del" title="Remover">${ic('x')}</button></span></div>`;
      const hold = down && r.pair === ri + 1;           // the next event is this key's release: this wait is the press length
      const showDelay = ri < rows.length - 1 || r.wait > 0;
      return evRow + (showDelay ? delayRow({ ...r, t: r.t }, ri, hold) : '');
    }).join('') + `</div>`;

  $$('.mrow', box).forEach(row => {
    const r = rows[+row.dataset.ri], s = r.ev >= 0 ? m.Steps[r.ev] : null;
    const commit = () => { save(); drawSteps(m); };
    if (row.dataset.delay) { const w = $('input', row); w.onchange = () => { setWait(m, r, w.value); commit(); }; return; }
    $('.dir', row).onclick = () => { s.Down = !s.Down; commit(); };
    const key = $('.key', row), mb = $('.mb', row);
    if (key) key.onchange = () => { const partner = r.pair != null ? m.Steps[rows[r.pair].ev] : null; s.Key = key.value; if (partner) partner.Key = key.value; commit(); };
    if (mb) mb.onchange = () => { const partner = r.pair != null ? m.Steps[rows[r.pair].ev] : null; s.Button = +mb.value; if (partner) partner.Button = +mb.value; commit(); };
    $('.del', row).onclick = () => { m.Steps.splice(r.ev, 1 + r.delays.length); commit(); };
    const move = d => {
      const blocks = rows.map(x => (x.ev >= 0 ? [m.Steps[x.ev]] : []).concat(x.delays.map(j => m.Steps[j])));
      const i = +row.dataset.ri, j = i + d;
      if (j < 0 || j >= blocks.length || rows[j].ev < 0) return;
      [blocks[i], blocks[j]] = [blocks[j], blocks[i]];
      m.Steps = blocks.flat(); commit();
    };
    $('.up', row).onclick = () => move(-1);
    $('.dn', row).onclick = () => move(1);
  });
}

function startRecording(m) {
  recording = { m, last: performance.now(), down: new Set() };
  const push = step => {
    const now = performance.now(), dt = Math.round((now - recording.last) / 10) * 10;
    if (m.Steps.length && dt > 0) m.Steps.push({ Type: 'delay', Ms: Math.min(50000, dt) });
    recording.last = now; m.Steps.push(step);
    drawSteps(m);
  };
  recording.kd = e => {
    e.preventDefault(); e.stopPropagation(); if (e.repeat) return;
    const k = CODE2KEY(e.code); if (!k || recording.down.has(k)) return;
    recording.down.add(k); push({ Type: 'key', Key: k, Down: true });
  };
  recording.ku = e => {
    e.preventDefault(); e.stopPropagation();
    const k = CODE2KEY(e.code); if (!k || !recording.down.has(k)) return;
    recording.down.delete(k); push({ Type: 'key', Key: k, Down: false });
  };
  const btnMap = { 0: 1, 1: 2, 2: 3, 3: 4, 4: 5 };
  recording.md = e => { if (!e.target.closest('#recBox')) return; e.preventDefault(); push({ Type: 'mouse', Button: btnMap[e.button], Down: true }); };
  recording.mu = e => { if (!e.target.closest('#recBox')) return; e.preventDefault(); push({ Type: 'mouse', Button: btnMap[e.button], Down: false }); };
  recording.cm = e => { if (e.target.closest('#recBox')) e.preventDefault(); };
  window.addEventListener('keydown', recording.kd, true);
  window.addEventListener('keyup', recording.ku, true);
  window.addEventListener('mousedown', recording.md, true);
  window.addEventListener('mouseup', recording.mu, true);
  window.addEventListener('contextmenu', recording.cm, true);
  render();
  $('#recBox').focus();
}
function stopRecording() {
  if (!recording) return;
  ['keydown', 'keyup', 'mousedown', 'mouseup', 'contextmenu'].forEach((t, i) => window.removeEventListener(t, [recording.kd, recording.ku, recording.md, recording.mu, recording.cm][i], true));
  const m = recording.m; recording = null;
  while (m.Steps.length && m.Steps[m.Steps.length - 1].Type === 'delay') m.Steps.pop();
  save(); if (tab === 'macros') render();
}

// ---------- Lua
const TEMPLATES = {
  'Exemplo básico': `-- SharkHub: mesma API dos scripts do G Hub
-- Botões: 1 esquerdo, 2 direito, 3 meio, 4 lateral de trás, 5 lateral da frente, 6 DPI

function OnEvent(event, arg)
    if event == "PROFILE_ACTIVATED" then
        OutputLogMessage("Perfil ativado\\n")
    end
    if event == "MOUSE_BUTTON_PRESSED" then
        OutputLogMessage("Botão %d apertado\\n", arg)
    end
end
`,
  'Tecla ao soltar o botão lateral': `-- Aperta F quando o botão lateral de trás (4) é SOLTO
function OnEvent(event, arg)
    if event == "MOUSE_BUTTON_RELEASED" and arg == 4 then
        PressAndReleaseKey("f")
    end
end
`,
  'Cursor desenha um círculo': `-- Aperte o lateral da frente (botão 5): o cursor desenha um círculo e volta ao ponto de partida.
-- Mude "raio" e "passos" para o tamanho e a suavidade.

function OnEvent(event, arg)
    if event == "MOUSE_BUTTON_PRESSED" and arg == 5 then
        local raio, passos = 80, 60
        local ix, iy = raio, 0
        for i = 1, passos do
            local a = i / passos * 2 * math.pi
            local x = math.floor(math.cos(a) * raio + 0.5)
            local y = math.floor(math.sin(a) * raio + 0.5)
            MoveMouseRelative(x - ix, y - iy)
            ix, iy = x, y
            Sleep(10)
        end
    end
end
`,
  'Clique rápido enquanto segura': `-- Clica sem parar enquanto segura o lateral da frente (5)
function OnEvent(event, arg)
    if event == "MOUSE_BUTTON_PRESSED" and arg == 5 then
        repeat
            PressMouseButton(1)
            Sleep(25)
            ReleaseMouseButton(1)
            Sleep(35)
        until not IsMouseButtonPressed(5)
    end
end
`,
};
const LUA_KW = new Set('and break do else elseif end false for function goto if in local nil not or repeat return then true until while'.split(' '));
const LUA_API = new Set('OnEvent OutputLogMessage Sleep PressKey ReleaseKey PressAndReleaseKey PressMouseButton ReleaseMouseButton PressAndReleaseMouseButton IsMouseButtonPressed MoveMouseTo MoveMouseRelative MoveMouseWheel GetMousePosition GetRunningTime GetDate IsModifierPressed IsKeyLockOn EnablePrimaryMouseButtonEvents PlayMacro PressMacro ReleaseMacro AbortMacro SetMouseDPITable SetMouseDPITableIndex SetBacklightColor ClearLog OutputDebugMessage'.split(' '));
function highlight(code) {
  const re = /(--[^\n]*)|("(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*')|(\b\d+(?:\.\d+)?\b)|(\b[A-Za-z_]\w*\b)/g;
  let out = '', last = 0, m;
  while ((m = re.exec(code))) {
    out += esc(code.slice(last, m.index));
    if (m[1]) out += `<span class="tok-c">${esc(m[1])}</span>`;
    else if (m[2]) out += `<span class="tok-s">${esc(m[2])}</span>`;
    else if (m[3]) out += `<span class="tok-n">${m[3]}</span>`;
    else if (LUA_KW.has(m[4])) out += `<span class="tok-k">${m[4]}</span>`;
    else if (LUA_API.has(m[4])) out += `<span class="tok-f">${m[4]}</span>`;
    else out += m[4];
    last = re.lastIndex;
  }
  return out + esc(code.slice(last)) + '\n';
}

function luaView(v) {
  const p = profile();
  const running = state.scriptRunning && state.activeId === p.Id;
  v.innerHTML = `<div class="lua-layout">
    <div class="lua-main">
      <div class="lua-bar"><b>Script do perfil "${esc(p.Name)}"</b><span class="muted"><i class="dot ${running ? 'ok' : ''}"></i>${running ? 'rodando' : 'parado'}</span><div class="grow"></div>
        <select id="tpl" style="width:240px"><option value="">Carregar exemplo…</option>${Object.keys(TEMPLATES).map(k => `<option>${k}</option>`).join('')}</select>
        <button class="btn small" id="stopScr">Parar</button><button class="btn small primary" id="runScr">Salvar e rodar (Ctrl+S)</button></div>
      <div class="code-wrap"><div class="gutter" id="gut"></div><div class="code" id="codeBox"><pre id="hl"></pre><textarea id="src" spellcheck="false"></textarea></div></div>
      <div class="console" id="cons"></div>
    </div>
    <div class="side">
      <h2>Como funciona</h2>
      <p class="lead">Igual aos scripts do G Hub. Para um botão chegar no script, escolha "Enviar para o script Lua" na aba Botões (os laterais 4 e 5 chegam sempre).</p>
      ${state.guard ? '<div class="info sw">Anti-cheat aberto: o script está pausado.</div>' : ''}
      <h3>Eventos</h3>
      <div class="help">PROFILE_ACTIVATED<br>PROFILE_DEACTIVATED<br>MOUSE_BUTTON_PRESSED, arg<br>MOUSE_BUTTON_RELEASED, arg<br><span class="muted">arg: 1 esq · 2 dir · 3 meio<br>4 trás · 5 frente · 6 DPI</span></div>
      <h3>Funções</h3>
      <div class="help">PressKey("a") / ReleaseKey("a")<br>PressAndReleaseKey("a")<br>PressMouseButton(1)  <span class="muted">1 esq 2 meio 3 dir</span><br>ReleaseMouseButton(1)<br>IsMouseButtonPressed(5)<br>IsModifierPressed("ctrl")<br>MoveMouseRelative(x, y)<br>MoveMouseWheel(n)<br>Sleep(ms)<br>GetRunningTime()<br>PlayMacro("nome")<br>SetMouseDPITable({400,800}, 1)<br>SetBacklightColor(r, g, b)<br>OutputLogMessage("texto\\n")</div>
    </div></div>`;
  const src = $('#src'), hl = $('#hl'), gut = $('#gut'), box = $('#codeBox');
  src.value = p.Script || '';
  const sync = () => {
    hl.innerHTML = highlight(src.value);
    gut.innerHTML = Array.from({ length: src.value.split('\n').length }, (_, i) => i + 1).join('<br>');
    src.style.height = Math.max(box.clientHeight, hl.scrollHeight) + 'px';
    src.style.width = Math.max(box.clientWidth, hl.scrollWidth) + 'px';
  };
  sync();
  src.oninput = () => { p.Script = src.value; sync(); };
  box.onscroll = () => { gut.scrollTop = box.scrollTop; };
  src.onkeydown = e => {
    if (e.key === 'Tab') { e.preventDefault(); src.setRangeText('    ', src.selectionStart, src.selectionEnd, 'end'); src.oninput(); }
    if (e.key === 's' && e.ctrlKey) { e.preventDefault(); $('#runScr').click(); }
  };
  renderConsole();
  $('#tpl').onchange = e => { if (!e.target.value) return; src.value = TEMPLATES[e.target.value]; p.Script = src.value; sync(); };
  $('#runScr').onclick = () => { p.Script = src.value; p.ScriptEnabled = true; scriptLines = []; renderConsole(); save(true); toast('Script salvo e rodando', 'ok'); setTimeout(render, 600); };
  $('#stopScr').onclick = () => { p.ScriptEnabled = false; save(true); api.call('stopScript').then(() => { toast('Script parado'); render(); }); };
}
function renderConsole() {
  const c = $('#cons'); if (!c) return;
  c.innerHTML = scriptLines.map(l => `<div class="${l.startsWith('[erro]') ? 'err' : ''}">${esc(l)}</div>`).join('') || '<span class="muted">Mensagens do OutputLogMessage aparecem aqui.</span>';
  c.scrollTop = 1e9;
}

// ---------- profiles
async function addGame() {
  const box = document.createElement('div');
  box.innerHTML = `<p class="muted" style="margin:0 0 10px">Abra o jogo e escolha ele na lista, ou procure o .exe.</p><div id="apps" class="muted">Carregando…</div>`;
  const md = modal('Adicionar jogo', box, [['Cancelar', 'btn'], ['Procurar .exe…', 'btn primary', async () => { const a = await api.call('pickExe'); if (a) createProfile(a); }]]);
  const apps = await api.call('runningApps').catch(() => []);
  $('#apps', box).innerHTML = apps.map((a, i) => `<div class="app-row" data-i="${i}">${a.icon ? `<img src="${a.icon}">` : ''}<div><div style="font-weight:600;color:var(--text)">${esc(a.name)}</div><div class="p">${esc(a.path)}</div></div></div>`).join('') || 'Nenhum programa aberto encontrado.';
  $$('.app-row', box).forEach(r => r.onclick = () => { createProfile(apps[+r.dataset.i]); md.close(); });
}
function createProfile(a) {
  if (cfg.Profiles.some(p => p.Exe === a.exe)) return toast('Esse jogo já tem perfil', 'err');
  const base = clone(cfg.Profiles.find(p => !p.Exe));
  const p = { ...base, Id: Math.random().toString(16).slice(2, 10), Name: a.name, Exe: a.exe, Icon: a.icon, Script: '', ScriptEnabled: false };
  cfg.Profiles.push(p);
  if (cfg.Profiles.filter(x => x.Exe).length > 4) toast('Mais de 4 jogos: os extras dividem a última memória do mouse.');
  save(true);
  state.activeId = p.Id; api.call('activate', { id: p.Id, persistent: !!state.persistent });
  toast(`Perfil "${a.name}" criado (cópia do Desktop). Ele ativa sozinho quando o jogo abrir.`, 'ok');
  render();
}
function manageProfiles() {
  const box = document.createElement('div');
  const draw = () => {
    box.innerHTML = cfg.Profiles.map(p => `<div class="srow"><div style="flex:1">${p.Exe ? `<input type="text" data-ren="${p.Id}" value="${esc(p.Name)}">` : `<b>${esc(p.Name)}</b>`}
      <div class="d">${p.Exe ? esc(p.Exe) : 'Perfil padrão (quando nenhum jogo está aberto)'}</div></div>
      ${p.Exe ? `<button class="btn small danger" data-del="${p.Id}">Excluir</button>` : ''}</div>`).join('');
    $$('[data-ren]', box).forEach(i => i.onchange = () => { cfg.Profiles.find(p => p.Id === i.dataset.ren).Name = i.value.trim() || 'Jogo'; save(); render(); });
    $$('[data-del]', box).forEach(b => b.onclick = () => {
      cfg.Profiles = cfg.Profiles.filter(p => p.Id !== b.dataset.del);
      if (state.activeId === b.dataset.del) state.activeId = cfg.Profiles[0].Id;
      save(true); render(); draw();
    });
  };
  draw();
  modal('Perfis', box);
}

// ---------- settings
function settingsView(v) {
  v.innerHTML = `<div class="page"><div class="page-in">
    <h2>Configurações</h2>
    <h3>Aparência</h3>
    <div class="srow"><div>Cor do seu mouse<div class="d">Só muda a foto</div></div>
      <div class="colors">${MOUSE_COLORS.map(([k, c]) => `<button data-mc="${k}" class="${(cfg.MouseColor || 'black') === k ? 'on' : ''}" style="background:${c}" title="${k}"></button>`).join('')}</div></div>

    <h3>Proteção anti-cheat</h3>
    <div class="srow"><div>Situação<div class="d">${state.guard ? `Anti-cheat aberto (${esc(state.guardReason)}): só o que está salvo no mouse funciona` : 'Nenhum anti-cheat aberto'}</div></div></div>
    <div class="toggle ${cfg.ForceSafeMode ? 'on' : ''}" id="forceSafe"><div>Modo seguro sempre<div class="d">Nunca simula teclas nem cliques. Usa só o que fica salvo no mouse.</div></div><div class="sw-ui"></div></div>
    <div class="srow" style="display:block"><div>Programas que ativam a proteção</div>
      <div class="tags">${cfg.AntiCheatProcesses.map((p, i) => `<span class="tag">${esc(p)}<button data-rm="${i}">${ic('x')}</button></span>`).join('')}</div>
      <div class="row"><input type="text" id="acNew" placeholder="nome do processo, ex: vgc" style="max-width:260px"><button class="btn small" id="acAdd">Adicionar</button></div></div>

    <h3>Energia</h3>
    <div class="srow"><div>Dormir depois de (min)<div class="d">0,5 a 30</div></div><input type="number" id="sleep" step="0.5" value="${cfg.SleepMinutes}"></div>
    <div class="srow"><div>Sono profundo depois de (min)<div class="d">1 a 60</div></div><input type="number" id="deep" value="${cfg.DeepSleepMinutes}"></div>
    <div class="srow"><div>Debounce dos botões (ms)<div class="d">4 a 50 · menor = resposta mais rápida</div></div><input type="number" id="deb" step="2" value="${cfg.DebounceMs}"></div>
    <div class="toggle ${cfg.ShowBatteryTray !== false ? 'on' : ''}" id="battTray"><div>Bateria na barra de tarefas<div class="d">Mostra a % do mouse ao lado do relógio (verde = carregando, vermelho = 20% ou menos)</div></div><div class="sw-ui"></div></div>
    <div class="toggle ${startup ? 'on' : ''}" id="startup"><div>Abrir com o Windows<div class="d">Fica escondido na bandeja</div></div><div class="sw-ui"></div></div>

    <h3>Recuperação</h3>
    <div class="srow"><div>Voltar ao que era antes do SharkHub<div class="d">${state.hasBackup ? 'Regrava o backup feito no primeiro contato com o mouse' : 'O backup ainda não foi feito (mexa o mouse)'}</div></div><button class="btn small" id="restore" ${state.hasBackup ? '' : 'disabled'}>Restaurar</button></div>
    <div class="srow"><div>Padrão de fábrica<div class="d">Apaga DPI, botões e luz do mouse</div></div><button class="btn small danger" id="factory">Resetar</button></div>
    <div class="srow"><div>Regravar o perfil atual<div class="d">Força salvar tudo de novo no mouse</div></div><button class="btn small" id="reapply">Regravar</button></div>
    <div class="srow"><div>Backups<div class="d">%APPDATA%\\SharkHub\\backups</div></div><div class="row"><button class="btn small" id="bkNow">Fazer backup</button><button class="btn small" id="bkOpen">Abrir pasta</button></div></div>

    <h3>Log</h3>
    <div class="log" id="logBox">${logLines.map(esc).join('<br>')}</div>
    <p class="muted" style="font-size:12px">SharkHub 1.1 · protocolo baseado no projeto open-source attack-shark-x11-driver (MIT).</p>
  </div></div>`;
  $$('[data-mc]').forEach(b => b.onclick = () => { cfg.MouseColor = b.dataset.mc; save(); render(); });
  $('#battTray').onclick = () => { cfg.ShowBatteryTray = cfg.ShowBatteryTray === false; save(true); render(); };
  $('#forceSafe').onclick = () => { cfg.ForceSafeMode = !cfg.ForceSafeMode; save(true); render(); };
  $$('[data-rm]').forEach(b => b.onclick = () => { cfg.AntiCheatProcesses.splice(+b.dataset.rm, 1); save(); render(); });
  $('#acAdd').onclick = () => { const x = $('#acNew').value.trim().toLowerCase().replace(/\.exe$/, ''); if (x && !cfg.AntiCheatProcesses.includes(x)) { cfg.AntiCheatProcesses.push(x); save(); render(); } };
  $('#sleep').onchange = e => { cfg.SleepMinutes = Math.max(0.5, Math.min(30, Math.round((parseFloat(String(e.target.value).replace(',', '.')) || 1) * 2) / 2)); save(); render(); };
  $('#deep').onchange = e => { cfg.DeepSleepMinutes = Math.max(1, Math.min(60, Math.round(+e.target.value || 10))); save(); render(); };
  $('#deb').onchange = e => { cfg.DebounceMs = Math.max(4, Math.min(50, Math.round((+e.target.value || 8) / 2) * 2)); save(); render(); };
  $('#startup').onclick = async () => { startup = await api.call('startup', { on: !startup }); render(); };
  const run = (cmd, ok) => api.call(cmd).then(r => toast(r || ok, 'ok')).catch(e => toast(e.message, 'err'));
  $('#restore').onclick = () => confirmBox('Restaurar', 'Regravar no mouse as configurações de antes do SharkHub?', 'Restaurar', () => run('restore'));
  $('#factory').onclick = () => confirmBox('Padrão de fábrica', 'Apagar DPI, botões e luz atuais do mouse?', 'Resetar', () => run('factory'));
  $('#reapply').onclick = () => run('reapply', 'Perfil regravado');
  $('#bkNow').onclick = () => run('backupNow');
  $('#bkOpen').onclick = () => api.call('openBackups');
  const lb = $('#logBox'); if (lb) lb.scrollTop = 1e9;
}

// ------------------------------------------------------------------ live events
api.on('state', m => {
  const prev = state.activeId; state = m.state;
  if (prev === state.activeId || tab === 'lua' || recording) return renderTop(); // never wipe the editor or a recording
  render();
});
api.on('log', m => { logLines.push(m.line); if (logLines.length > 400) logLines.shift(); const lb = $('#logBox'); if (lb) { lb.innerHTML += '<br>' + esc(m.line); lb.scrollTop = 1e9; } });
api.on('scriptlog', m => {
  if (m.line === '\u0001clear') scriptLines = []; else scriptLines.push(...m.line.replace(/\n$/, '').split('\n'));
  if (scriptLines.length > 500) scriptLines.splice(0, scriptLines.length - 500);
  renderConsole();
});
api.on('button', m => $$(`.pin[data-btn="${m.id}"]`).forEach(h => h.classList.toggle('flash', m.down)));

$('#profBtn').onclick = openProfMenu;
$$('#tabs button').forEach(b => b.onclick = () => { stopRecording(); tab = b.dataset.tab; render(); });
$('#btnSettings').onclick = () => { stopRecording(); tab = tab === 'settings' ? 'buttons' : 'settings'; render(); };
window.addEventListener('keydown', e => { if (e.key === 'Escape' && !recording) { $('#profMenu').classList.add('hidden'); $$('.modal-bg').forEach(m => m.remove()); } });
// a focused textarea can scroll the (overflow:hidden) page itself; never let that hide the top bar
document.addEventListener('scroll', () => { document.scrollingElement.scrollTop = 0; document.scrollingElement.scrollLeft = 0; }, true);
window.addEventListener('error', e => toast('Erro na interface: ' + e.message, 'err'));
window.addEventListener('unhandledrejection', e => toast(String((e.reason && e.reason.message) || e.reason), 'err'));

// ------------------------------------------------------------------ demo data (browser preview only)
const DEMO = {
  cfg: {
    Profiles: [
      { Id: 'desktop', Name: 'Desktop', Exe: null, Dpi: { Stages: [400, 800, 1600, 3200, 6400], Colors: ['#FF2D2D', '#2DFF6E', '#2D8BFF', '#FFD12D', '#C42DFF'], Current: 2, AngleSnap: false, Ripple: true, Indicator: 2 }, Polling: 1000, Light: { Mode: 'Breathing', Color: '#00E5FF', Speed: 3, Brightness: 8 }, Buttons: { back: { Kind: 'macro', Macro: 'Combo', Trigger: 'release', Mods: [] } }, Script: TEMPLATES['Exemplo básico'], ScriptEnabled: true },
      { Id: 'val', Name: 'VALORANT', Exe: 'valorant.exe', Dpi: { Stages: [800], Colors: ['#FF2D2D'], Current: 1, AngleSnap: false, Ripple: true, Indicator: 2 }, Polling: 1000, Light: { Mode: 'Static', Color: '#FF4655', Speed: 3, Brightness: 8 }, Buttons: {}, Script: '', ScriptEnabled: false },
    ],
    Macros: [{ Name: 'Combo', Steps: [{ Type: 'key', Key: 'e', Down: true }, { Type: 'delay', Ms: 90 }, { Type: 'key', Key: 'e', Down: false }, { Type: 'delay', Ms: 90 }, { Type: 'key', Key: 'q', Down: true }, { Type: 'delay', Ms: 80 }, { Type: 'key', Key: 'q', Down: false }, { Type: 'delay', Ms: 120 }, { Type: 'key', Key: 'e', Down: true }, { Type: 'delay', Ms: 70 }, { Type: 'key', Key: 'e', Down: false }, { Type: 'delay', Ms: 600 }, { Type: 'mouse', Button: 1, Down: true }, { Type: 'delay', Ms: 120 }, { Type: 'mouse', Button: 1, Down: false }], Firmware: false, FwMode: 'once', Repeat: 1 }],
    AntiCheatProcesses: ['vgc', 'faceit', 'easyanticheat', 'beservice'], ForceSafeMode: false, SleepMinutes: 1, DeepSleepMinutes: 10, DebounceMs: 8, MouseColor: 'black',
  },
  handle(cmd) {
    if (cmd === 'init') return { config: this.cfg, state: { connected: true, mode: '2.4 GHz', battery: 78, activeId: 'desktop', guard: false, hasBackup: true }, keys: 'abcdefghijklmnopqrstuvwxyz1234567890'.split('').map(c => ({ Name: c, Label: c.toUpperCase() })).concat([{ Name: 'spacebar', Label: 'Espaço' }, { Name: 'lshift', Label: 'Shift Esq' }, { Name: 'f1', Label: 'F1' }]), dpiMax: 22000 };
    if (cmd === 'runningApps') return [];
    return null;
  },
};

// ------------------------------------------------------------------ boot
(async () => {
  const init = await api.call('init');
  cfg = init.config; state = init.state; keyList = init.keys; dpiMax = init.dpiMax; startup = !!init.startup;
  const q = new URLSearchParams(location.search);
  if (q.get('tab')) tab = q.get('tab');
  if (q.get('btn')) selBtn = q.get('btn');
  if (q.get('long')) profile().Script = Array.from({ length: 400 }, (_, i) => '-- linha ' + (i + 1) + ' ' + 'x'.repeat(i % 7 * 20)).join('\n'); // layout test only
  render();
})();