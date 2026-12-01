// DENICE page speech (linux-speech-route). Chromium's own speechSynthesis reaches this extension speech engine, which owns
// no speech: each chrome.ttsEngine event goes to DENICE over a WebSocket to DENICE's application server, DENICE's speech
// engine plays the utterance through DENICE's browser mixer, and DENICE pushes each event, once the mixer has played it,
// which the worker hands to Chromium through sendTtsEvent. The content script stores the application page's origin and
// the run's token; the worker connects to it at startup and whenever it changes, keeps the socket alive every 20 s, and
// reconnects from the stored value when the socket closes. Nothing here is written by DENICE at run time.
const PATH = '/platform/speech';
const KEEPALIVE_MS = 20000;
const RETRY_MS = 1000;
// The manifest declares no voice; DENICE sends its engine's voices on every connection and they are declared with
// updateVoices, with pause and resume, which the manifest's parser would refuse. sendTtsEvent accepts only declared types.
const TYPES = ['start', 'word', 'end', 'error', 'pause', 'resume'];
const engine = typeof chrome.ttsEngine === 'object' && chrome.ttsEngine !== null ? chrome.ttsEngine : null;
const has = name => !!engine && typeof engine[name] === 'object' && typeof engine[name].addListener === 'function';
const loaded = { id: chrome.runtime.id, ttsEngine: !!engine, onSpeak: has('onSpeak'), onStop: has('onStop'), onPause: has('onPause'), onResume: has('onResume') };
const pending = new Map();
let declared = new Set();
let socket = null;
let open = false;
let keepalive = 0;
let retry = 0;
let connects = 0;
let current = 0;
const send = message => {
  if (!open) return false;
  try { socket.send(JSON.stringify(message)); return true; } catch (e) { return false; }
};
const log = (kind, details) => send({ op: 'log', kind, details });
// Without DENICE the utterance cannot sound or end, so the page gets an error event instead of waiting.
const fail = (deliver, error) => { try { deliver({ type: 'error', errorMessage: 'DENICE page speech is unavailable: ' + error }); } catch (e) { } };
function closed(reason) {
  open = false;
  clearInterval(keepalive);
  for (const deliver of pending.values()) fail(deliver, reason);
  pending.clear();
}
function reconnectLater() {
  clearTimeout(retry);
  retry = setTimeout(() => chrome.storage.local.get('denice').then(stored => connect(stored.denice), () => reconnectLater()), RETRY_MS);
}
function connect(endpoint) {
  clearTimeout(retry);
  if (socket) {
    const previous = socket;
    socket = null;
    previous.onclose = null;
    try { previous.close(); } catch (e) { }
    closed('DENICE moved to a new address');
  }
  if (!endpoint || typeof endpoint.origin !== 'string' || typeof endpoint.token !== 'string') return;
  let opened;
  try { opened = new WebSocket(endpoint.origin.replace(/^http/, 'ws') + PATH + '?token=' + encodeURIComponent(endpoint.token)); } catch (e) { reconnectLater(); return; }
  socket = opened;
  opened.onopen = () => {
    if (socket !== opened) return;
    open = true;
    connects++;
    keepalive = setInterval(() => send({ op: 'keepalive' }), KEEPALIVE_MS);
    log('connected', { origin: endpoint.origin, connects, workerOrigin: self.location.origin });
    log('loaded', loaded);
  };
  opened.onmessage = event => receive(event.data);
  opened.onclose = event => {
    if (socket !== opened) return;
    socket = null;
    closed('the connection to DENICE closed (' + event.code + ')');
    reconnectLater();
  };
}
function receive(data) {
  let message;
  try { message = JSON.parse(data); } catch (e) { return; }
  if (message.type === 'voices') { declare(message.voices || []); return; }
  if (message.type === 'finished') { pending.delete(message.id); return; }
  if (message.type === 'rejected') {
    const deliver = pending.get(message.id);
    pending.delete(message.id);
    if (deliver) fail(deliver, message.error);
    log('rejected', { id: message.id, error: message.error });
    return;
  }
  const deliver = pending.get(message.id);
  if (!deliver) return;
  if (!declared.has(message.type)) { log('skipped', { id: message.id, seq: message.seq, type: message.type }); return; }
  const event = { type: message.type, charIndex: message.charIndex };
  if (typeof message.length === 'number') event.length = message.length;
  if (typeof message.errorMessage === 'string') event.errorMessage = message.errorMessage;
  try { deliver(event); } catch (e) { log('send-error', { id: message.id, seq: message.seq, type: message.type, error: String(e) }); }
}
const voicesNow = () => new Promise(res => { try { chrome.tts.getVoices(v => res(v || [])); } catch (e) { res([]); } });
async function declare(voices) {
  // updateVoices replaces the extension's voices with DENICE's engine voices, declaring pause and resume with them.
  const result = { requested: TYPES, ok: false, error: null, reportedEventTypes: null };
  if (!engine || typeof engine.updateVoices !== 'function') result.error = 'chrome.ttsEngine.updateVoices is not a function';
  else {
    try {
      const returned = engine.updateVoices(voices.map(v => ({ voiceName: v.name, lang: v.lang, eventTypes: TYPES })));
      if (returned && typeof returned.then === 'function') await returned;
      if (chrome.runtime.lastError) throw new Error(chrome.runtime.lastError.message);
      result.ok = true;
    } catch (e) { result.error = String((e && e.message) || e); }
  }
  const listed = await voicesNow();
  const first = voices.length > 0 ? voices[0].name : null;
  const mine = listed.find(v => v.voiceName === first && v.extensionId === chrome.runtime.id) || listed.find(v => v.voiceName === first);
  result.reportedEventTypes = mine && Array.isArray(mine.eventTypes) ? mine.eventTypes : null;
  declared = new Set(result.reportedEventTypes || (result.ok ? TYPES : []));
  if (result.ok && !(declared.has('pause') && declared.has('resume'))) { result.ok = false; result.error = 'pause and resume are not declared: ' + JSON.stringify(result.reportedEventTypes); }
  log('declared', result);
  log('voices', { voices: listed.map(x => ({ name: x.voiceName, lang: x.lang, extensionId: x.extensionId || null, remote: !!x.remote, eventTypes: x.eventTypes || null })) });
}
if (has('onSpeak')) {
  engine.onSpeak.addListener((utterance, options, deliver) => {
    const id = ++current;
    if (!send({ op: 'speak', id, utterance, options })) { fail(deliver, 'DENICE is not connected'); return; }
    pending.set(id, deliver);
  });
}
if (has('onStop')) engine.onStop.addListener(() => send({ op: 'stop', id: current }));
if (has('onPause')) engine.onPause.addListener(() => send({ op: 'pause', id: current }));
if (has('onResume')) engine.onResume.addListener(() => send({ op: 'resume', id: current }));
chrome.storage.onChanged.addListener((changes, area) => { if (area === 'local' && changes.denice) connect(changes.denice.newValue); });
chrome.storage.local.get('denice').then(stored => connect(stored.denice));
