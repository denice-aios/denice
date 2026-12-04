/* Orb startup proposal (orb-startup.html). One window (LayoutShell, None, 1024 x 768: the app's start size), one Orb.
 * The phases are the app's real start order (origin/working 34b2cbc); the orb's look in each comes from Tim's answers.
 * Answers are saved in localStorage 'denice-orb-startup-v1'. */
(function () {
  'use strict';
  const { h, esc, LayoutShell } = DeniceUI, { WindowFrame, Marks, savedWhen } = DesignPages;
  const W = 1024, H = 768, KEY = 'denice-orb-startup-v1';

  // ── The questions. The first option of each is the recommendation. Pressing an option chooses it and shows it. ──
  const QUESTIONS = [
    { id: 'look', title: 'The orb’s look while Denice starts',
      why: 'Today the app’s orb has one look (OrbScene.cs:105-160), so nothing on screen says "not ready yet" except the start page’s words. Two existing orb states fit; neither has a written state yet (components.html, Orb states: idle and compacting are open).',
      options: [
        ['compacting', 'Held breath, then idle', 'From the moment it appears until the screen is ready, the orb is in JARVIS’s compacting look (small, dim, slow, no lines); at ready it eases to idle.',
          'JARVIS uses compacting for "answers nothing for a few seconds" (orb.ts:29-33), which is what starting is; the change at ready says "ready" with no words.'],
        ['idle', 'Idle all through', 'The orb appears in the idle look and keeps it; only the start page’s words going away marks ready.', ''],
      ] },
    { id: 'words', title: 'The start page’s words',
      why: 'Today the start page shows "DENICE" and "DENICE is starting." at the bottom left (StartupPage.cs:34) while the orb waits; a server problem replaces the second line with its reason (ApplicationPageFollower.cs:82-86).',
      options: [
        ['trouble', 'Orb alone; words only when something is wrong', 'A normal start shows the orb alone. The words appear only when the server or the screen is slow or failing, with the reason.',
          'Your start is "None (just orb)"; the reasons still show when they matter.'],
        ['keep', 'Keep the words as today', '"DENICE" and "DENICE is starting." show through every start.', ''],
      ] },
    { id: 'first', title: 'The orb before the browser engine is up',
      why: 'Today the window opens dark and the orb appears only once the start page reports its slot (DesktopFrames.cs:51). How long that gap is has never been measured.',
      options: [
        ['today', 'As today: the orb arrives with the browser engine', 'The window is dark until the start page’s first frame; then the orb appears in place.',
          'Measure the gap first: drawing earlier needs the host to know the None slot without the page, and that formula lives only in layout.js.'],
        ['first', 'The orb from the window’s first frame', 'The host draws the orb at the None slot from the first frame, in the start look, so the window is never empty.', ''],
      ] },
  ];
  let ans = {};
  try { ans = JSON.parse(localStorage.getItem(KEY) || '{}'); } catch (e) { ans = {}; }
  ans.comments = ans.comments || {};
  const pick = (id) => ans[id] || QUESTIONS.find((q) => q.id === id).options[0][0];   // unanswered: the recommendation is shown

  // ── The phases: the app's real start order. look: what the orb shows; the answers decide 'start'. ──
  const PHASES = [
    { id: 'launch', name: 'Loader, host, .NET', ms: 600, window: false, orb: 'none',
      what: 'The loader starts the versioned host; the host loads .NET in its own process and runs Denice’s gui command. No window yet.',
      ends: 'The gui command opens the window.',
      src: 'denice-loader/src/main.rs:3-4 · denice-entry/src/main.rs:3-5 · denice-entry/src/hosting.rs:3-5 · Program.cs:167-191' },
    { id: 'window', name: 'Window and GPU', ms: 400, orb: 'early',
      what: 'On the Mac, the graphics check runs first. The window opens at 1024 × 768 in the scene colour, the orb’s particle sprite is made on the GPU and the first frame is drawn. No orb: no page has reported its slot yet.',
      ends: 'The first frame is drawn.',
      src: 'MacDesktopHost.cs:75-78 · DesktopRun.cs:64-68 · OrbScene.cs:55-62 · DesktopFrames.cs:51, 113-117 · MacGpuWindow.cs:29, 287-290' },
    { id: 'audio', name: 'Audio output', ms: 300, orb: 'early',
      what: 'The browser’s audio output starts and returns after its first cycle; then page speech starts where the system serves it (the Mac has none: MacDesktopHost.cs:70).',
      ends: 'The audio output’s first cycle.',
      src: 'DesktopRun.cs:70-77 · IDesktopHost.cs:41-43' },
    { id: 'engine', name: 'Browser engine', ms: 1200, orb: 'early',
      what: 'The browser engine (CEF) loads, starts and opens the start page: a page bundled in Denice that needs no server.',
      ends: 'The start page’s first frame arrives. Deadline 15 s, then the run ends.',
      src: 'DesktopRun.cs:79-80 · CefPlatformBrowser.cs:48-57 · ApplicationPageFollower.cs:17, 93-106 · StartupPage.cs:7-12' },
    { id: 'start', name: 'Start page: the orb appears', ms: 2600, orb: 'start', words: true,
      what: 'The start page reports the None layout’s orb slot, so the orb appears centred where the screen will draw it. Denice’s server starts now.',
      ends: 'The server answers its health check "ready"; the browser moves to the screen.',
      src: 'StartupPage.cs:34, 46-52 · ApplicationPageFollower.cs:82-99 · ApplicationSupervisor.cs:9-12 · ApplicationServer.cs:102' },
    { id: 'screen', name: 'Screen loading', ms: 800, orb: 'start', words: true,
      what: 'The browser loads the screen; the start page’s last frame stays until the screen’s first. Both pages compute the orb slot with the same function and options, so the orb does not move.',
      ends: 'The screen has loaded. Deadline 15 s, then back to the start page (see below).',
      src: 'ApplicationPageFollower.cs:134-141, 160-171 · DesktopFrames.cs:127-143 · StartupPage.cs:47 · screen.js:10-19' },
    { id: 'ready', name: 'Ready', ms: 0, orb: 'ready', controls: true,
      what: 'The screen in None: the orb alone, centred, with the Diagnostics button. The display’s slide runs once, hidden (the warm-up); nothing moves on screen. When the Mac asks for reduced motion the warm-up waits until motion is allowed, and ready does not wait for it.',
      ends: 'Nothing: this is the start state the screen test reads ("None").',
      src: 'screen.js:17-21 · components.js:570-608 (warmDisplay) · ScreenSlice.cs:192, 209-219' },
  ];

  // ── The window ──
  const tools = document.getElementById('tools');
  const frame = WindowFrame(document.getElementById('frame'), { width: W, height: H, fit: true });
  const shell = LayoutShell.mount(frame.stage, { mode: 'none', width: W, height: H, speech: false, display: { content: 'empty' } });
  const marks = Marks(frame);
  const orbRegion = shell.el.querySelector('[data-region="orb"]'), controls = shell.el.querySelector('[data-region="controls"]');
  const status = h('div', { class: 'os-status' });
  const words = h('div', { class: 'os-startwords', 'aria-hidden': 'true' }, [h('div', { class: 'os-brand', text: 'DENICE' }), status]);
  shell.el.append(words);

  const startLook = () => pick('look');
  function lookOf(phase) {
    if (phase.orb === 'none') return null;
    if (phase.orb === 'early') return pick('first') === 'first' ? startLook() : null;
    if (phase.orb === 'start') return startLook();
    return 'idle';
  }
  const LOOK_NAME = { compacting: 'compacting look', idle: 'idle look' };

  let current = 0, failCase = null;
  /** Shows a phase (index) or a failure case in the one window. */
  function show(i, fail) {
    current = i; failCase = fail || null;
    const p = PHASES[i], look = fail ? startLook() : lookOf(p);
    shell.el.classList.toggle('os-nowindow', p.window === false);
    orbRegion.style.visibility = look ? '' : 'hidden';
    if (look) shell.parts.orb.set({ state: look });
    controls.style.visibility = p.controls && !fail ? '' : 'hidden';
    const text = fail ? fail.words : 'DENICE is starting.';
    words.hidden = !(fail || (p.words && pick('words') === 'keep'));
    status.textContent = text;
    marks.set(p.window === false ? [{ text: 'No window yet' }] : []);
    document.getElementById('now').textContent = fail ? 'Showing: ' + fail.name + '. The orb: ' + LOOK_NAME[look] + ', in place.'
      : 'Phase ' + (i + 1) + ' of ' + PHASES.length + ': ' + p.name + '. The orb: ' + (look ? LOOK_NAME[look] : 'not drawn') + '.';
    renderPhases();
  }

  // ── Play: runs the phases one after another, in real time, with the sample lengths ──
  let timer = 0;
  const play = h('button', { class: 'pg-btn', type: 'button', text: 'Play', onclick: () => (timer ? stop() : run()) });
  const real = h('input', { type: 'checkbox' });
  real.addEventListener('change', () => frame.setFit(!real.checked));
  tools.append(play, h('label', { class: 'pg-check' }, [real, h('span', { text: 'Real size (1:1)' })]));
  function stop() { clearTimeout(timer); timer = 0; play.textContent = 'Play'; }
  function run() {
    play.textContent = 'Stop';
    const step = (i) => { show(i); if (i < PHASES.length - 1) timer = setTimeout(() => step(i + 1), PHASES[i].ms); else stop(); };
    step(0);
  }

  // ── The phase list ──
  const list = document.getElementById('phases');
  function renderPhases() {
    list.replaceChildren(...PHASES.map((p, i) => {
      const look = lookOf(p);
      return h('li', {}, [h('button', { class: 'os-phase', type: 'button', 'aria-pressed': String(!failCase && i === current), onclick: () => { stop(); show(i); },
        html: '<b>' + (i + 1) + '. ' + esc(p.name) + '</b>' + esc(p.what) + ' <span class="os-look">Orb: ' + esc(look ? LOOK_NAME[look] : 'not drawn') + '.</span> '
          + '<i>Ends:</i> ' + esc(p.ends) + '<span class="os-src">' + esc(p.src) + '</span>' })]);
    }));
  }

  // ── Open for Tim: view-and-vote ──
  const qHost = document.getElementById('questions'), savedEl = document.getElementById('saved');
  const save = () => { ans.at = new Date().toISOString(); localStorage.setItem(KEY, JSON.stringify(ans)); savedEl.textContent = 'Saved ' + savedWhen(ans.at); };
  function renderQuestions() {
    qHost.replaceChildren(...QUESTIONS.map((q, n) => {
      const chosen = ans[q.id], rec = q.options[0];
      const btns = q.options.map(([id, name, , ], k) => h('button', { class: 'pg-btn', type: 'button', 'aria-pressed': String(chosen === id),
        html: esc(name) + (k === 0 ? '<span class="pg-rec">Recommended</span>' : ''),
        onclick: () => { ans[q.id] = id; save(); renderQuestions(); stop(); show(q.id === 'first' ? 3 : 4); } }));
      const shown = q.options.find(([id]) => id === pick(q.id));
      const comment = h('textarea', { class: 'os-comment', 'aria-label': 'Comment on question ' + (n + 1), placeholder: 'Comment (optional)' });
      comment.value = ans.comments[q.id] || '';
      comment.addEventListener('input', () => { ans.comments[q.id] = comment.value; save(); });
      return h('section', { class: 'os-q' }, [
        h('h3', { html: (n + 1) + '. ' + esc(q.title) + (chosen ? '' : ' <span class="os-unanswered">Not answered: the window shows the recommendation</span>') }),
        h('p', { class: 'pg-small', text: q.why }),
        h('div', { class: 'pg-seg', role: 'group', 'aria-label': q.title }, btns),
        h('p', { class: 'pg-small', html: '<b>' + esc(shown[1]) + ':</b> ' + esc(shown[2]) }),
        h('p', { class: 'pg-small pg-soft', html: '<b>Why recommended:</b> ' + esc(rec[3]) }),
        comment,
      ]);
    }));
  }
  document.getElementById('copy').addEventListener('click', async () => {
    const text = 'Orb startup\n' + QUESTIONS.map((q, n) => {
      const o = q.options.find(([id]) => id === ans[q.id]);
      return (n + 1) + '. ' + q.title + ': ' + (o ? o[1] : 'no answer yet') + (ans.comments[q.id] ? '\n   Comment: ' + ans.comments[q.id] : '');
    }).join('\n');
    try { await navigator.clipboard.writeText(text); savedEl.textContent = 'Copied'; } catch (e) { savedEl.textContent = 'Copy failed: ' + text; }
  });

  // ── Failures: what the app does today, and the proposed orb ──
  const NO_ORB = 'None possible: there is no window, so no orb. Needs a message the user can see (below).';
  const FAILS = [
    ['This Mac’s graphics are refused by the browser engine', 'No window. "DENICE could not start: This Mac’s graphics (…) cannot run Denice’s browser: …" on standard error only.', NO_ORB,
      'MacDesktopHost.cs:75-77 · BrowserGraphicsCheck.cs:61 · Program.cs:207-210'],
    ['No GPU', 'No window. "DENICE requires a Metal GPU." (Mac) or "No hardware D3D11 adapter with video support is available; …" (Windows), on standard error only.', NO_ORB,
      'MetalWindow.cs:41-44 · WindowsGpuContext.cs:174 · Program.cs:207-210'],
    ['Audio output cannot start', 'The dark window, no orb yet; then it closes. The reason on standard error only.', 'No orb yet (question 3 would show the start look until the window closes).',
      'DesktopRun.cs:70-74 · Program.cs:207-210'],
    ['Browser engine missing or fails', 'The dark window, no orb; then it closes. "The CEF native library was not deployed." or "CEF did not create the native application browser." on standard error only.', 'As above.',
      'CefRuntimeLoader.cs:24 · CefChromiumRuntime.cs:79'],
    ['Browser engine slow', 'The dark window with no orb for up to 15 s, then "The bundled startup page could not be shown within fifteen seconds: …" and it closes.', 'As above.',
      'ApplicationPageFollower.cs:17, 102-106'],
    ['Server slow or failing', 'The start page’s second line becomes the reason; the server is retried after 250 ms, 500 ms, 1 s, 2 s, then every 5 s.', 'Stays in the start look, in place.',
      'ApplicationSupervisor.cs:9-12, 24-25, 190-201 · ApplicationPageFollower.cs:82-86', { name: 'Server slow', words: 'The DENICE server did not start within ten seconds.', at: 4 }],
    ['Screen fails or is slow to load', 'Back to the start page with the reason; retried after 1 s, doubling to 5 s.', 'Stays in, or goes back to, the start look, in place.',
      'ApplicationPageFollower.cs:144-157', { name: 'Screen did not load', words: 'The application page did not load within fifteen seconds.', at: 5 }],
  ];
  document.getElementById('failures').replaceChildren(...FAILS.map(([what, today, orb, src, view]) => h('tr', {}, [
    h('td', { text: what }), h('td', { text: today }), h('td', { text: orb }), h('td', { class: 'pg-soft', text: src }),
    h('td', {}, view ? [h('button', { class: 'pg-btn', type: 'button', text: 'View', onclick: () => { stop(); show(view.at, view); frame.stage.scrollIntoView({ block: 'center', behavior: 'smooth' }); } })] : []),
  ])));

  // ── Would need building ──
  document.getElementById('building').innerHTML = [
    'Orb states in the app’s GPU orb. Today <code>OrbScene</code> draws one look (<code>OrbScene.cs:105-160</code>). The start look and the change at ready need the state targets (JARVIS’s numbers, already in <code>components.js</code> <code>ORB_STATES</code>) in the GPU orb, and the host telling it whether the screen is up (it already knows: <code>ApplicationPageFollower.cs:54</code>).',
    'Reduced motion for the GPU orb: the change of look is one step, not an ease (style guide: "Reduced motion (OS setting): nothing slides or moves; regions, orb and display jump; the listening pulse stops."). The GPU orb has no reduced-motion handling today.',
    'Phase times in the run log. No phase is timed today, so the lengths in Play are samples and question 3 has no numbers.',
    'A message the user can see when start fails before there is an orb (graphics, GPU, audio, browser engine). Today the reason goes to standard error only (<code>Program.cs:209</code>), which nobody sees when Denice is opened from the Finder.',
    'If question 2 is "Orb alone": the start page stops showing its words on a normal start (<code>StartupPage.cs:34, 43</code>) and shows them only with a reason.',
    'If question 3 is "From the first frame": the host draws the orb at the None slot before any page reports one (<code>DesktopFrames.cs:51</code>), without a second copy of the layout formula.',
  ].map((t) => '<li>' + t + '</li>').join('');

  if (ans.at) savedEl.textContent = 'Saved ' + savedWhen(ans.at);
  renderQuestions();
  show(PHASES.length - 1);
})();
