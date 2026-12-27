'use strict';
const $ = id => document.getElementById(id);
const send = obj => { try { window.chrome.webview.postMessage(obj); } catch (e) {} };
let state = null;
let capturing = null; // 'bn' | 'en'

function esc(s) {
  return String(s == null ? '' : s).replace(/[&<>"']/g,
    c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
}
function setStatus(id, st) {
  const el = $(id);
  el.textContent = st && st.text ? st.text : '';
  el.className = 'status' + (st && st.kind ? ' ' + st.kind : '');
}
function setToggle(id, on) {
  const el = $(id);
  el.classList.toggle('on', !!on);
  el.querySelector('span').textContent = on ? 'ON' : 'OFF';
  el.setAttribute('aria-checked', on ? 'true' : 'false');
}
function render(s) {
  state = s;
  $('homeView').classList.toggle('hidden', !!s.inSettings);
  $('settingsView').classList.toggle('hidden', !s.inSettings);
  $('navBtn').textContent = s.inSettings ? 'Back' : 'Settings';
  $('versionText').textContent = s.version ? 'v' + s.version : '';
  const pill = $('readyPill');
  pill.className = 'ready-pill' + (s.readyKind === 'warn' ? ' warn' : s.readyKind === 'busy' ? ' busy' : '');
  $('readyText').textContent = s.readyText || 'READY';
  $('wave').classList.toggle('live', !!s.recording);

  $('matrixWord').textContent = s.matrixWord || 'ShuneLikhi';
  $('lastSentence').textContent = s.lastText ||
    ('Nothing yet — hold ' + s.banglaKey + ' and speak Bengali.');
  $('youSaidTime').textContent = s.lastTime || '';
  $('banglaChipHome').textContent = s.banglaKey;
  $('englishChipHome').textContent = s.englishKey;
  $('cloudBtn').classList.toggle('active', true);
  $('offlineBtn').classList.toggle('active', false);
  $('modeNote').textContent = s.modeNote || 'Uses your free API key';

  $('geminiCount').textContent = s.geminiUsed + ' / ~300';
  $('groqCount').textContent = s.groqUsed + ' / ~100';
  $('geminiBar').style.width = Math.min(100, s.geminiUsed / 3) + '%';
  $('groqBar').style.width = Math.min(100, s.groqUsed) + '%';

  $('earlierHeader').textContent = 'EARLIER' + (s.history.length ? ' (' + s.history.length + ')' : '');
  const list = $('historyList');
  if (!s.history.length) {
    list.innerHTML = '<div class="hist-empty">Earlier dictations will appear here.</div>';
  } else {
    list.innerHTML = s.history.map((h, i) =>
      '<div class="hist-row"><div class="hist-main">' +
      '<div class="hist-text' + (h.lang === 'en' ? ' en' : '') + '" title="' + esc(h.text) + '">' + esc(h.text) + '</div>' +
      '<div class="hist-meta">' + esc(h.time) + (h.note ? ' · ' + esc(h.note) : '') + '</div></div>' +
      '<button class="btn3d small" data-copy="' + i + '">Copy</button></div>').join('');
    list.querySelectorAll('[data-copy]').forEach(b =>
      b.addEventListener('click', () => send({ type: 'copyHistory', index: Number(b.dataset.copy) })));
  }

  // settings
  $('geminiBtn').classList.toggle('active', s.effectiveMode === 'Gemini');
  $('groqBtn').classList.toggle('active', s.effectiveMode === 'Groq');
  $('offlineBtn2').classList.toggle('active', false);
  $('providerNote').textContent = s.modeNote || 'Uses your free API key.';
  const gk = $('geminiKeyState'), rk = $('groqKeyState');
  gk.textContent = s.hasGemini ? 'saved ' + s.geminiMasked : 'not saved yet';
  gk.className = 'key-state' + (s.hasGemini ? '' : ' missing');
  rk.textContent = s.hasGroq ? 'saved ' + s.groqMasked : 'not saved yet';
  rk.className = 'key-state' + (s.hasGroq ? '' : ' missing');
  $('geminiKeyInput').placeholder = s.hasGemini ? 'Saved — paste to replace' : 'Paste Gemini key';
  $('groqKeyInput').placeholder = s.hasGroq ? 'Saved — paste to replace' : 'Paste Groq key (gsk_...)';
  setStatus('keyStatus', s.keyStatus);
  setStatus('shortcutStatus', s.shortcutStatus);
  setStatus('micStatus', s.micStatus);
  if (capturing !== 'bn') $('banglaChipSet').textContent = s.banglaKey;
  if (capturing !== 'en') $('englishChipSet').textContent = s.englishKey;
  const mic = $('micSelect');
  const want = s.micDevices.join('|');
  if (mic.dataset.devices !== want) {
    mic.dataset.devices = want;
    mic.innerHTML = s.micDevices.map((n, i) =>
      '<option value="' + (i - 1) + '">' + esc(n) + '</option>').join('');
  }
  mic.value = String(s.micIndex);
  setToggle('loginToggle', s.openAtLogin);
  setToggle('liveToggle', s.livePreview);
  $('pillAutoBtn').classList.toggle('active', s.pillVisibility === 'OnlyWhileDictating');
  $('pillAlwaysBtn').classList.toggle('active', s.pillVisibility === 'AlwaysVisible');
}

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener('message', e => {
    try { render(typeof e.data === 'string' ? JSON.parse(e.data) : e.data); } catch (err) {}
  });
}

$('navBtn').addEventListener('click', () =>
  send({ type: 'nav', settings: !(state && state.inSettings) }));
$('copyLastBtn').addEventListener('click', () => send({ type: 'copyLast' }));
$('copyLastBtn2').addEventListener('click', () => send({ type: 'copyLast' }));
$('clearHistoryBtn').addEventListener('click', () => send({ type: 'clearHistory' }));
$('offlineBtn').addEventListener('click', () => send({ type: 'setMode', mode: 'Offline' }));
$('offlineBtn2').addEventListener('click', () => send({ type: 'setMode', mode: 'Offline' }));
$('cloudBtn').addEventListener('click', () => send({ type: 'setMode', mode: 'Cloud' }));
$('geminiBtn').addEventListener('click', () => send({ type: 'setMode', mode: 'Gemini' }));
$('groqBtn').addEventListener('click', () => send({ type: 'setMode', mode: 'Groq' }));
$('getGeminiBtn').addEventListener('click', () => send({ type: 'openUrl', url: 'https://aistudio.google.com/apikey' }));
$('getGroqBtn').addEventListener('click', () => send({ type: 'openUrl', url: 'https://console.groq.com/keys' }));
$('saveKeysBtn').addEventListener('click', () => {
  send({ type: 'saveKeys', gemini: $('geminiKeyInput').value, groq: $('groqKeyInput').value });
  $('geminiKeyInput').value = ''; $('groqKeyInput').value = '';
});
$('testKeysBtn').addEventListener('click', () =>
  send({ type: 'testKeys', gemini: $('geminiKeyInput').value, groq: $('groqKeyInput').value }));
$('clearKeysBtn').addEventListener('click', () => send({ type: 'clearKeys' }));
$('banglaResetBtn').addEventListener('click', () => send({ type: 'resetKey', lang: 'bn' }));
$('englishResetBtn').addEventListener('click', () => send({ type: 'resetKey', lang: 'en' }));
$('micSelect').addEventListener('change', e =>
  send({ type: 'micSelect', index: Number(e.target.value) }));
$('testMicBtn').addEventListener('click', () => send({ type: 'testMic' }));
$('loginToggle').addEventListener('click', () =>
  send({ type: 'setLogin', value: !(state && state.openAtLogin) }));
$('liveToggle').addEventListener('click', () =>
  send({ type: 'setLive', value: !(state && state.livePreview) }));
$('pillAutoBtn').addEventListener('click', () =>
  send({ type: 'setPillVisibility', value: 'OnlyWhileDictating' }));
$('pillAlwaysBtn').addEventListener('click', () =>
  send({ type: 'setPillVisibility', value: 'AlwaysVisible' }));
$('openLogBtn').addEventListener('click', () => send({ type: 'openLog' }));

// shortcut capture: click chip, then press Alt/Ctrl/Shift (left or right)
function beginCapture(lang) {
  capturing = lang;
  const btn = $(lang === 'bn' ? 'banglaChipSet' : 'englishChipSet');
  btn.textContent = 'Press a key…';
  btn.classList.add('capturing');
  send({ type: 'captureBegin', lang });
}
function endCapture() {
  $('banglaChipSet').classList.remove('capturing');
  $('englishChipSet').classList.remove('capturing');
  capturing = null;
}
$('banglaChipSet').addEventListener('click', () => beginCapture('bn'));
$('englishChipSet').addEventListener('click', () => beginCapture('en'));
const VK = { AltRight: 0xA5, AltLeft: 0xA4, ControlRight: 0xA3,
             ControlLeft: 0xA2, ShiftRight: 0xA1, ShiftLeft: 0xA0 };
document.addEventListener('keydown', e => {
  if (!capturing) return;
  e.preventDefault();
  if (e.code === 'Escape') { const l = capturing; endCapture(); send({ type: 'captureCancel', lang: l }); return; }
  const vk = VK[e.code];
  if (!vk) { send({ type: 'captureBad' }); return; }
  const lang = capturing; endCapture();
  send({ type: 'captureKey', lang, vk });
}, true);

// per-section 3D tilt: only the card under the pointer moves
document.querySelectorAll('.tilt').forEach(card => {
  card.addEventListener('pointermove', e => {
    const r = card.getBoundingClientRect();
    const x = (e.clientX - r.left) / r.width - 0.5;
    const y = (e.clientY - r.top) / r.height - 0.5;
    card.style.transform =
      'perspective(1100px) rotateX(' + (-y * 5).toFixed(2) + 'deg) rotateY(' +
      (x * 6).toFixed(2) + 'deg) translateY(-3px)';
  });
  card.addEventListener('pointerleave', () => { card.style.transform = ''; });
});

send({ type: 'ready' });
