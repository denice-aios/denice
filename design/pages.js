/* The design pages' window frame harness. NOT part of Denice: it only hosts a 1:1 Denice window on a web page.
 * WindowFrame(host, { width, height, onResize(w, h) }) -> { stage, setSize(w, h), size() }
 * - The stage is exactly width x height CSS px (= window points). Nothing inside is scaled.
 * - Drag the corner grip or type a size. Minimum 800 x 600 (Tim's smallest supported window).
 * - "Zoom to fit" scales the PICTURE only, to see a big window on a small screen. It is labelled on the title bar.
 * - opts.fit (Choices page): no size tools and no grip; the picture is scaled so the whole window fits the viewport's
 *   width and height (the viewport's height comes from the page), and the title bar says so. The window itself is still width x height points inside. */
(function () {
  'use strict';
  const { h } = window.DeniceUI;
  const MIN_W = 800, MIN_H = 600, MAX_W = 3840, MAX_H = 2160, TITLE = 28;
  const PRESETS = [[800, 600], [1024, 768], [1280, 800], [1440, 900], [1920, 1080], [2560, 1440]];

  function WindowFrame(host, opts) {
    let W = opts.width || 1280, H = opts.height || 800, zoom = false;
    const wIn = h('input', { class: 'pg-num', type: 'number', min: MIN_W, max: MAX_W, step: 4, 'aria-label': 'Window width (points)' });
    const hIn = h('input', { class: 'pg-num', type: 'number', min: MIN_H, max: MAX_H, step: 4, 'aria-label': 'Window height (points)' });
    const presets = h('div', { class: 'pg-seg' }, PRESETS.map(([pw, ph]) =>
      h('button', { class: 'pg-btn', type: 'button', text: pw + ' × ' + ph, onclick: () => setSize(pw, ph) })));
    const zoomBox = h('input', { type: 'checkbox' });
    const tools = h('div', { class: 'pg-tools' }, [
      h('span', { class: 'pg-small pg-soft', text: 'Window' }), wIn, h('span', { text: '×' }), hIn, presets,
      h('label', { class: 'pg-check' }, [zoomBox, h('span', { text: 'Zoom to fit (view only: not the real size)' })]),
    ]);
    const size = h('span', { class: 'pg-size' });
    const zoomTag = h('span', { class: 'pg-zoomtag', hidden: true });
    const titlebar = h('div', { class: 'pg-titlebar' }, [h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }),
      h('b', { text: 'Denice' }), size, zoomTag]);
    const stage = h('div', { class: 'pg-stage' });
    const grip = h('div', { class: 'pg-grip', title: 'Drag to resize the window', 'aria-hidden': 'true' });
    const win = h('div', { class: 'pg-window' }, [titlebar, stage, grip]);
    const sizer = h('div', { class: 'pg-sizer' }, [win]);
    const viewport = h('div', { class: 'pg-viewport' }, [sizer]);
    host.append(opts.fit ? viewport : tools, viewport);
    if (opts.fit) { zoom = true; grip.hidden = true; viewport.classList.add('pg-viewport-fit'); }

    function scale() {
      if (!zoom) return 1;
      const avail = viewport.clientWidth - 24, availH = Math.max(320, innerHeight - 140);
      if (opts.fit) return Math.min(1, (avail - 4) / W, Math.max(40, viewport.clientHeight - 28) / (H + TITLE));   // whole window in view
      return Math.min(1, avail / W, availH / (H + TITLE));
    }
    function layout() {
      const s = scale();
      win.style.width = W + 'px'; stage.style.width = W + 'px'; stage.style.height = H + 'px';
      win.style.transform = s === 1 ? '' : 'scale(' + s + ')';
      sizer.style.width = Math.ceil(W * s + 2) + 'px'; sizer.style.height = Math.ceil((H + TITLE) * s + 2) + 'px';
      size.textContent = W + ' × ' + H + ' pt' + (s === 1 ? ' · 1:1' : '');
      zoomTag.hidden = s === 1; zoomTag.textContent = 'Zoomed ' + Math.round(s * 100) + '% · view only';
      wIn.value = W; hIn.value = H;
    }
    function setSize(w, hh) {
      W = Math.max(MIN_W, Math.min(MAX_W, Math.round(w / 4) * 4)); H = Math.max(MIN_H, Math.min(MAX_H, Math.round(hh / 4) * 4));
      layout(); if (opts.onResize) opts.onResize(W, H);
    }
    wIn.addEventListener('change', () => setSize(+wIn.value, H));
    hIn.addEventListener('change', () => setSize(W, +hIn.value));
    zoomBox.addEventListener('change', () => { zoom = zoomBox.checked; layout(); });
    addEventListener('resize', layout);
    if (opts.fit && window.ResizeObserver) new ResizeObserver(() => layout()).observe(viewport);
    grip.addEventListener('pointerdown', (e) => {
      e.preventDefault(); grip.setPointerCapture(e.pointerId);
      const x0 = e.clientX, y0 = e.clientY, w0 = W, h0 = H, s = scale();
      const move = (ev) => setSize(w0 + (ev.clientX - x0) / s, h0 + (ev.clientY - y0) / s);
      const up = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); };
      grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', up);
    });
    layout();
    /** setFit(false) shows the window 1:1 (the viewport scrolls inside itself); setFit(true) fits it again. */
    function setFit(on) { zoom = !!on; layout(); }
    return { stage, setSize, size: () => [W, H], scale, viewport, setFit };
  }

  /** Steps (Choices page): a row of step buttons that drive a behaviour shown in a window (open -> close, Move away ->
   *  back). steps [caption]; onStep(index). Play runs through them every `ms`. Page chrome, not Denice. */
  function Steps(host, steps, start, onStep, ms) {
    let i = start || 0, timer = 0;
    const row = h('div', { class: 'pg-seg', role: 'group', 'aria-label': 'Steps' });
    const play = h('button', { class: 'pg-btn', type: 'button', text: 'Play', onclick: () => { if (timer) stop(); else { go(0); timer = setInterval(() => go((i + 1) % steps.length), ms || 2400); play.textContent = 'Stop'; } } });
    function stop() { clearInterval(timer); timer = 0; play.textContent = 'Play'; }
    function render() { row.replaceChildren(...steps.map((s, k) => h('button', { class: 'pg-btn', type: 'button', 'aria-pressed': String(k === i), text: 'Step ' + (k + 1) + ': ' + s, onclick: () => { stop(); go(k); } }))); }
    function go(k) { i = k; render(); onStep(i); }
    host.append(h('div', { class: 'pg-tools pg-steps' }, steps.length > 1 ? [row, play] : [row]));
    render();
    return { go, get: () => i, stop };
  }

  /** Marks (Choices page): page-chrome callouts over a window, NOT Denice: a dashed ring around a part with a short
   *  note, or a note alone (a key press). The window stays exactly as Denice would draw it.
   *  marks: [{ el (element inside the stage) | rect {x,y,width,height} (window points) | null, text }]. */
  function Marks(frame) {
    const layer = h('div', { class: 'pg-marks', 'aria-hidden': 'true' });
    frame.stage.append(layer);
    let list = [], timers = [];
    function draw() {
      layer.replaceChildren();
      const s = frame.scale(), base = frame.stage.getBoundingClientRect();
      list.forEach((m) => {
        let r = m.rect;
        if (m.el) {
          if (!m.el.isConnected || m.el.closest('[hidden]')) return;
          const b = m.el.getBoundingClientRect();
          r = { x: (b.left - base.left) / s, y: (b.top - base.top) / s, width: b.width / s, height: b.height / s };
        }
        const note = h('span', { class: 'pg-mark-note', text: m.text, style: 'font-size:' + Math.round(13 / s) + 'px' });
        if (r) {
          const ring = h('div', { class: 'pg-mark', style: 'left:' + (r.x - 6) + 'px;top:' + (r.y - 6) + 'px;width:' + (r.width + 12) + 'px;height:' + (r.height + 12) + 'px;border-width:' + Math.max(2, Math.round(2 / s)) + 'px' }, [note]);
          if (r.y < 80) ring.classList.add(r.height < 240 ? 'pg-mark-below' : 'pg-mark-inside');
          if (r.x + r.width > frame.size()[0] - 240) ring.classList.add('pg-mark-right');
          layer.append(ring);
        } else layer.append(h('div', { class: 'pg-mark-key' }, [note]));
      });
    }
    // Redraw once the window's own motion settles (regions move for 300 to 450 ms).
    let pend = 0;
    const redraw = () => { cancelAnimationFrame(pend); pend = requestAnimationFrame(draw); };
    frame.stage.addEventListener('transitionend', redraw);
    if (window.ResizeObserver) new ResizeObserver(redraw).observe(frame.viewport);
    return { set(marks) { list = marks || []; timers.forEach(clearTimeout); timers = [0, 120, 520, 1000, 2000].map((t) => setTimeout(draw, t)); }, draw };
  }

  /** A row of toggle buttons for the design pages. items [[value, text]], onPick(value). */
  function Picker(host, items, value, onPick, label) {
    const row = h('div', { class: 'pg-seg', role: 'group', 'aria-label': label || '' });
    const render = () => { row.innerHTML = ''; items.forEach(([v, t]) => row.append(h('button', { class: 'pg-btn', type: 'button', 'aria-pressed': String(v === value), text: t,
      onclick: () => { value = v; render(); onPick(v); } }))); };
    render(); host.append(row);
    return { set(v) { value = v; render(); } };
  }

  /** Draws a SAMPLE page into a BrowserDisplay's view slot (design pages only; in the app the host draws the tab).
   *  dir 'r' (forward: in from the right) | 'l' (back: in from the left) | 'f' (reload or tab swap: fade). */
  function samplePage(view, page, dir, onLink) {
    const esc = window.DeniceUI.esc;
    [...view.querySelectorAll('.dn-sample-page')].forEach((o) => { o.classList.add(dir === 'f' ? 'in-f' : dir === 'l' ? 'in-r' : 'in-l'); setTimeout(() => o.remove(), 360); });
    // page.box: a SAMPLE text box that belongs to the web page (page content drawn by the site, not a Denice control)
    const box = page.box ? '<div class="dn-sample-box" data-focus="' + !!page.box.focus + '">' + (page.box.value ? esc(page.box.value) : '<span>' + esc(page.box.placeholder || '') + '</span>') + '</div>' : '';
    const el = h('div', { class: 'dn-sample-page in-' + (dir || 'f'), html: '<h3>' + esc(page.title) + '</h3><p>' + esc(page.body) + '</p>' + box +
      (page.links || []).map((l) => '<p><a data-go="' + esc(l) + '">' + esc(l) + '</a></p>').join('') +
      '<div class="dn-sample-line" style="width:92%"></div><div class="dn-sample-line" style="width:74%"></div><div class="dn-sample-line" style="width:84%"></div>' +
      '<span class="dn-sample-tag">Sample page</span>' });
    el.addEventListener('click', (e) => { const a = e.target.closest('[data-go]'); if (a && onLink) onLink(a.dataset.go); });
    view.append(el);
    requestAnimationFrame(() => requestAnimationFrame(() => el.classList.remove('in-r', 'in-l', 'in-f')));
  }

  /** A sample browser for the design pages: history, loading and the sample sites, driving one BrowserDisplay. */
  const SITES = {
    'https://example.com/': { title: 'Sample page', body: 'Sample text. A secure (https) sample address.', links: ['https://example.com/two', 'http://example.net/'] },
    'https://example.com/two': { title: 'Sample page two', body: 'Sample text. Reached by a link, so Back is now enabled.', links: ['https://example.com/'] },
    'http://example.net/': { title: 'Sample insecure page', body: 'Sample text. A plain http address, so the address bar shows Not secure.', links: ['https://example.com/'] },
  };
  function SampleBrowser(display) {
    const tab = { hist: ['https://example.com/'], i: 0 };
    let timer = 0;
    function show(dir) {
      const u = tab.hist[tab.i], page = SITES[u] || { title: 'Sample: no page', body: 'Sample text. No sample page at ' + u + '.', links: ['https://example.com/'] };
      display.set({ url: u, canGoBack: tab.i > 0, canGoForward: tab.i < tab.hist.length - 1, loading: true, progress: .3 });
      samplePage(display.view, page, dir, go);
      clearTimeout(timer); timer = setTimeout(() => display.set({ loading: false, progress: 1 }), 450);
    }
    function go(u) { tab.hist = tab.hist.slice(0, tab.i + 1); tab.hist.push(u); tab.i++; show('r'); }
    display.set({
      onBack: () => { if (tab.i > 0) { tab.i--; show('l'); } },
      onForward: () => { if (tab.i < tab.hist.length - 1) { tab.i++; show('r'); } },
      onReload: () => show('f'), onNavigate: go,
    });
    show('f');
    return { go, show, tab };
  }

  /** A looping SAMPLE exchange for the design pages: the user's words arrive interim (grey) then final, then Denice
   *  speaks with the spoken word lit. emit({ turns, spoken, voice, phase }) on every step. */
  const SAMPLE_USER = 'Sample words from the user, grey while still being heard and solid once final.';
  const SAMPLE_DENICE = 'Sample words Denice says. The word she is saying right now is the one that is lit.';
  function SampleConversation(emit, opts) {
    const o = Object.assign({ wpm: 170, pause: 2200 }, opts);
    let turns = [], id = 0, timers = [], clock = null, stopped = false;
    const later = (fn, ms) => timers.push(setTimeout(fn, ms));
    const level = () => 0.02 + Math.random() * 0.12;
    function out(extra) { emit(Object.assign({ turns: turns.slice(-6) }, extra)); }
    function run() {
      if (stopped) return;
      const uid = ++id, words = SAMPLE_USER.split(' ');
      turns.push({ id: uid, who: 'user', text: '', final: false });
      let n = 0;
      (function hear() {
        if (stopped) return;
        n++;
        turns[turns.length - 1] = { id: uid, who: 'user', text: words.slice(0, n).join(' '), final: n >= words.length };
        out({ spoken: null, voice: { level: level(), saying: 'silent' }, phase: n >= words.length ? 'heard' : 'hearing' });
        if (n < words.length) later(hear, 60000 / o.wpm); else later(speak, 600);
      })();
    }
    function speak() {
      if (stopped) return;
      const did = ++id;
      turns.push({ id: did, who: 'denice', text: SAMPLE_DENICE, final: true });
      clock = window.DeniceUI.SpeakingClock(SAMPLE_DENICE, (w) => {
        out({ spoken: w === null ? null : { turn: did, word: w }, voice: { level: 0.004, saying: w === null ? 'silent' : 'speaking' }, phase: w === null ? 'spoken' : 'speaking' });
      }, () => later(run, o.pause), o.wpm);
    }
    run();
    return { stop() { stopped = true; timers.forEach(clearTimeout); if (clock) clock.stop(); }, sampleUser: SAMPLE_USER, sampleDenice: SAMPLE_DENICE };
  }

  /** Simulates dictation into a TextField-like setter: listening, interim words growing, then final.
   *  set({ dictation, interim, value }); onWord(interimText) and onFinal(text) let a page mirror it elsewhere. */
  function DictationSim(set, base, text, hooks) {
    const words = text.split(' '), ms = 60000 / 170, k = Object.assign({ final: null, onWord: null, onFinal: null, onDone: null }, hooks);
    const fin = k.final || text;
    let n = 0, timer = 0;
    set({ dictation: 'listening', interim: '', value: base });
    (function step() {
      n++;
      if (n <= words.length) {
        const interim = words.slice(0, n).join(' ');
        set({ dictation: 'listening', interim, value: base });
        if (k.onWord) k.onWord(interim);
        timer = setTimeout(step, ms);
      } else {
        const value = (base ? base + ' ' : '') + fin;
        set({ dictation: 'listening', interim: '', value });
        if (k.onFinal) k.onFinal(fin);
        timer = setTimeout(() => { set({ dictation: 'idle', interim: '', value }); if (k.onDone) k.onDone(); }, 900);
      }
    })();
    return { stop() { clearTimeout(timer); } };
  }

  /** AnswerStore (Choices pages): Tim's answers in the artifact's own data store, collection "feedback", one document per
   *  question id. onChange(saved) runs on every delivery; onState('ready' | 'unavailable' | 'slow' | 'error', code).
   *  save(id, body) writes the whole document and resolves when stored. */
  function AnswerStore(onChange, onState) {
    const saved = {};
    let db = null;
    (async () => {
      const api = window.claude && window.claude.use ? await window.claude.use('db') : null;
      if (!api) { onState('unavailable'); return; }
      const timer = setTimeout(() => { if (!db) onState('slow'); }, 10000);
      api.collection('feedback').onSnapshot((snap) => {
        db = api; clearTimeout(timer);
        snap.docs.forEach((d) => { if (d.exists) saved[d.id] = d.data(); });
        snap.docChanges().forEach((c) => { if (c.type === 'removed') delete saved[c.doc.id]; });
        onState('ready'); onChange(saved);
      }, (e) => { clearTimeout(timer); onState('error', e.code); });
    })();
    return {
      saved, ready: () => !!db,
      async save(id, body) { if (!db) throw { code: 'not connected' }; await db.collection('feedback').doc(id).set(body); saved[id] = body; onChange(saved); },
    };
  }
  /** Local time for a saved answer: "Dec 2, 1:19 PM". */
  const savedWhen = (iso) => new Date(iso).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

  /** SAMPLE: a speech-like level (0..1) for the speaking orb, standing for the audio JARVIS's orb reads from its player
   *  (syllables about 6 a second, phrases about every 2 seconds). */
  const sampleSpeechLevel = () => { const t = performance.now() / 1000; return Math.max(0, 0.35 * Math.abs(Math.sin(t * 6)) * (0.6 + 0.4 * Math.sin(t * 1.6))); };
  window.DesignPages = { sampleSpeechLevel, WindowFrame, Picker, Steps, Marks, samplePage, SampleBrowser, SampleConversation, DictationSim, SAMPLE_USER, SAMPLE_DENICE,
    AnswerStore, savedWhen };
})();
