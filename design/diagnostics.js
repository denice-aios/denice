/* PROPOSED: the Diagnostics view (diagnostics.html). Design pages only until Tim says yes; then the components move
 * into components.js and the tokens in diagnostics.css into components.css, as the speech control's did.
 *
 * Built only from the library (components.js): IconButton, Panel and Icons. New here, one per concept:
 *   STEP_STATES, TRANSITIONS   the ONE step state machine every step and every run uses (drawn and specced from these)
 *   KINDS                      the three step kinds; they share the one state machine and the one stage line
 *   MISSING                    the words for a fact with no value (machine-facts.html, the Full states)
 *   DiagnosticsCard(props)     ONE card, drawn at three densities: compact | golden | full
 *   OsTile(props)              CHOICE: three designs of the This machine card in Compact (Tim chooses one)
 *   DiagnosticsView(props)     the card toggles and the cards; the one element the window moves between places
 *   runOf(steps)               a run's state, worked out from its steps' states (the run uses the same machine)
 *   sample(moment, os)         SAMPLE data: one Mac, one 4-step run, drawn at a moment (design pages only)
 *   place(win, view, where)    DESIGN PAGES ONLY: puts the one view in the display's empty slot or in the right bar
 * Every value in sample() is Sample. */
(function () {
  'use strict';
  const UI = window.DeniceUI;
  const { h, IconButton, Panel, Icons, PIcons } = UI;

  // ─────────────────────────── The one step state machine ───────────────────────────
  /** Six states. Two are on the way (Waiting, Running); four are final (nothing leaves them). */
  const STEP_STATES = [
    { id: 'waiting', word: 'Waiting', final: false, means: 'Not started yet.' },
    { id: 'running', word: 'Running', final: false, means: 'Doing its work. Its stage says what, right now.' },
    { id: 'passed', word: 'Passed', final: true, means: 'Did what it checks.' },
    { id: 'failed', word: 'Failed', final: true, means: 'Did not, broke, or ran past its time limit. Always has a reason.' },
    { id: 'stopped', word: 'Stopped', final: true, means: 'Started, then stopped because Stop was pressed. Always has a reason.' },
    { id: 'skipped', word: 'Skipped', final: true, means: 'Never started. Always has a reason.' },
  ];
  /** The only moves a step can make: [from, to, when]. */
  const TRANSITIONS = [
    ['waiting', 'running', 'The run reaches the step'],
    ['waiting', 'skipped', 'The run was stopped first, or the step doesn’t apply on this system'],
    ['running', 'passed', 'Its check holds'],
    ['running', 'failed', 'Its check fails, it breaks, or its time limit runs out'],
    ['running', 'stopped', 'Stop was pressed and the step has stopped'],
  ];
  const stateOf = (id) => STEP_STATES.find((s) => s.id === id);

  /** The three kinds. Same states, same stage line; only the work differs. */
  const KINDS = {
    code: { word: 'Run code', icon: Icons.stepCode, does: 'Denice runs code to do or check something.',
      stage: 'What the code is doing: “Drawing frames on Apple M2 Pro”', passes: 'The code finishes and its check holds.' },
    user: { word: 'Scripted user interaction', icon: Icons.stepUser, does: 'The run plays the user: it says or types the user’s words, and Denice takes them as the user’s.',
      stage: 'The words being played: “Saying: …”', passes: 'Denice has taken the words in.' },
    event: { word: 'Event', icon: Icons.stepEvent, does: 'Something from outside that triggers Denice, played by the run, such as a simulated incoming email.',
      stage: 'What is arriving: “Delivering a sample email to Denice”', passes: 'Denice has received it.' },
  };

  /** A run is in the same machine: Waiting until a step starts; Running while one runs; then Stopped if any step was
   *  stopped, Failed if any failed, else Passed. */
  function runOf(steps) {
    const has = (s) => steps.some((x) => x.state === s);
    if (has('running')) return 'running';
    if (steps.every((x) => x.state === 'waiting')) return 'waiting';
    if (has('stopped')) return 'stopped';
    if (!steps.every((x) => stateOf(x.state).final)) return 'running';
    return has('failed') ? 'failed' : 'passed';
  }

  /** A fact with no value: the Full states (machine-facts.html, "How a missing value shows"). Quiet, except err. */
  const MISSING = {
    na: { word: 'Doesn’t apply on this system', tone: 'quiet' },
    unavailable: { word: 'Not available on this machine', tone: 'quiet' },
    wait: { word: 'Not known yet', tone: 'quiet' },
    err: { word: 'Couldn’t read', tone: 'bad' },
  };

  // ─────────────────────────── DiagnosticsCard ───────────────────────────
  /** DiagnosticsCard: ONE card at three densities.
   *  props: id, title, pill (the border title, if not the title), icon (svg), headline, layout 'pair' (label and value) | 'item' (mark, name, line under),
   *         rows [{ label, value } | { label, missing: { state, reason } } | { mark, name, kind, sub }, each with golden bool],
   *         action { icon, label, onClick } | null (sits on the top border, right), density 'compact'|'golden'|'full'.
   *  compact: one line, the icon and the headline. golden: the headline and the rows marked golden. full: every row.
   *  Frame: Panel soft (text over the GPU scene); compact has no box (Panel none): it is one line of a list. */
  function DiagnosticsCard(props) {
    const frame = Panel({ emphasis: 'soft' });
    const el = frame.el;
    el.classList.add('dn-dg-card');
    const title = h('h3', { class: 'dn-dg-title dn-dg-pill' });
    const icon = h('span', { class: 'dn-dg-icon', 'aria-hidden': 'true' });
    const head = h('span', { class: 'dn-dg-headtext' });
    const headline = h('p', { class: 'dn-dg-headline' }, [icon, head]);
    const rows = h('ul', { class: 'dn-dg-rows' });
    const btn = IconButton({ size: 'small', label: '', onClick: (e) => c.props.action && c.props.action.onClick && c.props.action.onClick(e) });
    const action = h('div', { class: 'dn-dg-action dn-dg-pill' }, [btn]);
    el.append(title, headline, rows, action);
    const c = { props: Object.assign({ id: '', title: '', pill: '', icon: '', headline: '', layout: 'pair', rows: [], action: null, density: 'golden' }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props, compact = q.density === 'compact';
      frame.set({ emphasis: compact ? 'none' : 'soft', label: q.title });
      el.dataset.density = q.density;
      title.textContent = q.pill || q.title;
      title.classList.toggle('dn-visually-hidden', compact);
      icon.innerHTML = q.icon;
      head.textContent = q.headline; head.title = q.headline;
      action.hidden = !q.action;
      if (q.action) btn.set({ icon: q.action.icon, label: q.action.label });
      rows.hidden = compact;
      rows.dataset.layout = q.layout;
      rows.replaceChildren(...(compact ? [] : q.rows.filter((r) => q.density === 'full' || r.golden).map((r) => row(r, q))));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }
  /** One row of a card. pair: label and value (or a missing state with its reason). item: state mark, name, kind, line under. */
  function row(r, q) {
    const full = q.density === 'full';
    if (q.layout === 'item') {
      const st = stateOf(r.mark) || {};
      const k = r.kind && KINDS[r.kind];
      return h('li', { class: 'dn-dg-row', 'data-layout': 'item', 'data-mark': r.mark }, [
        h('span', { class: 'dn-dg-mark', role: 'img', 'aria-label': r.markWord || st.word, title: r.markWord || st.word, html: Icons.stepState(r.mark) }),
        h('span', { class: 'dn-dg-name', text: r.name }),
        k ? h('span', { class: 'dn-dg-kind', title: k.word }, [h('span', { class: 'dn-dg-kind-icon', 'aria-hidden': 'true', html: k.icon() }),
          h('span', { class: full ? '' : 'dn-visually-hidden', text: k.word })]) : h('span'),
        h('span', { class: 'dn-dg-sub', text: r.sub, title: r.sub }),
      ]);
    }
    const m = r.missing && MISSING[r.missing.state];
    const text = m ? m.word + ': ' + r.missing.reason : r.value;
    return h('li', { class: 'dn-dg-row', 'data-layout': 'pair', 'data-tone': m ? m.tone : 'normal' }, [
      h('span', { class: 'dn-dg-label', text: r.label }),
      h('span', { class: 'dn-dg-value', title: text }, [m && m.tone === 'bad' ? h('span', { class: 'dn-dg-warn', 'aria-hidden': 'true', html: Icons.warning() }) : null, h('span', { text })]),
    ]);
  }

  // ─────────────────────────── DiagnosticsView ───────────────────────────
  /** DiagnosticsView: one row of card toggles, then the cards that are on, in order. The one choice of cards holds in
   *  every density (the view is one element, moved, never copied).
   *  props: density, cards [DiagnosticsCard props], shown [ids], onToggle(id), status (said once, politely). */
  function DiagnosticsView(props) {
    const toggles = h('div', { class: 'dn-dg-toggles', role: 'group', 'aria-label': 'Cards' });
    const list = h('div', { class: 'dn-dg-cards dn-focusable', tabindex: '0', role: 'region', 'aria-label': 'Diagnostics cards' });
    const empty = h('p', { class: 'dn-dg-empty', text: 'No cards chosen. Turn one on above.' });
    const status = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics' }, [toggles, list, status]);
    const made = {};
    const c = { props: Object.assign({ density: 'golden', cards: [], shown: [], onToggle: null, status: '' }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props;
      el.dataset.density = q.density;
      const kids = [], tk = [];
      for (const cd of q.cards) {
        const m = made[cd.id] || (made[cd.id] = { card: DiagnosticsCard({}), toggle: IconButton({ size: 'small', onClick: () => c.props.onToggle && c.props.onToggle(cd.id) }) });
        const on = q.shown.includes(cd.id);
        m.toggle.set({ icon: cd.icon, label: cd.title, pressed: on });
        tk.push(m.toggle.el);
        if (on) { m.card.set(Object.assign({}, cd, { density: q.density })); kids.push(m.card.el); }
      }
      toggles.replaceChildren(...tk);
      list.replaceChildren(...(kids.length ? kids : [empty]));
      if (status.textContent !== q.status) status.textContent = q.status;
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── SAMPLE data (design pages only) ───────────────────────────
  const OS = {   // the fact list's own examples (machine-facts.html, 1. Operating system)
    macos: { icon: Icons.osMac, name: 'macOS', headline: 'macOS 26.1 Tahoe', version: 'macOS 26.1', release: 'Tahoe', chip: 'Apple M2 Pro', memory: '32 GB', machine: 'MacBook Pro' },
    windows: { icon: Icons.osWindows, name: 'Windows', headline: 'Windows 11 24H2', version: 'Windows 11', release: '24H2', chip: 'Intel Core Ultra 7 155H', memory: '16 GB', machine: 'XPS 13 9340' },
    linux: { icon: Icons.osLinux, name: 'Linux', headline: 'Ubuntu 24.04 noble', version: 'Ubuntu 24.04', release: 'noble', chip: 'AMD Ryzen 7 7840U', memory: '32 GB', machine: 'ThinkPad T14 Gen 4' },
  };
  const RUN = 'Sample run 1';
  const CAPABILITIES = [
    { id: 'graphics', name: 'Draws on the graphics card', step: 1 },
    { id: 'recording', name: 'Records the window', step: 4 },
    { id: 'sound', name: 'Plays a web page’s sound', step: null },
  ];
  const STEPS = [
    { n: 1, kind: 'code', name: 'Draw on the graphics card', records: 'graphics' },
    { n: 2, kind: 'event', name: 'A simulated email arrives' },
    { n: 3, kind: 'user', name: 'Ask Denice to record the window' },
    { n: 4, kind: 'code', name: 'Record the window for 5 seconds', records: 'recording' },
  ];
  const WAIT = ['waiting', 'Waiting to start'];
  const S1 = ['passed', 'Rendered 300 frames. Mean GPU render: 1.84 ms.'];
  const SAYS = '“Sample: Record the window for five seconds.”';
  /** Each moment: every step's [state, stage], when it ended, and what is said to screen readers. */
  const MOMENTS = {
    before: { name: 'Before start', steps: [WAIT, WAIT, WAIT, WAIT], at: '', said: '' },
    mid: { name: 'Mid-run', steps: [S1, ['passed', 'Denice received the email'], ['running', 'Saying: ' + SAYS], WAIT], at: '9:41 PM', said: 'Step 2 passed.' },
    failed: { name: 'Finished, one failure', at: '9:42 PM', said: 'Run failed. 3 passed, 1 failed.',
      steps: [S1, ['passed', 'Denice received the email'], ['passed', 'Said: ' + SAYS], ['failed', 'Recording could not start: the encoder accepted no video frames.']] },
    stopped: { name: 'Stopped', at: '9:41 PM', said: 'Run stopped. 1 passed, 1 stopped, 2 skipped.',
      steps: [S1, ['stopped', 'Stopped by you while delivering the email'], ['skipped', 'The run was stopped first'], ['skipped', 'The run was stopped first']] },
  };
  const count = (list, words) => Object.keys(words).map((k) => [list.filter((x) => x === k).length, words[k]]).filter(([n]) => n).map(([n, w]) => n + ' ' + w).join(', ');
  const v = (label, value, golden) => ({ label, value, golden: !!golden });
  const miss = (label, state, reason, golden) => ({ label, missing: { state, reason }, golden: !!golden });

  /** The six cards for one SAMPLE Mac (Apple M2 Pro, macOS 26.1) and one SAMPLE run, at a moment.
   *  onStart / onStop: the run card's button. os: 'macos' | 'windows' | 'linux' (the This machine icon only). */
  function sample(momentId, o) {
    o = o || {};
    const mo = MOMENTS[momentId], os = OS[o.os || 'macos'];
    const steps = STEPS.map((s, i) => Object.assign({}, s, { state: mo.steps[i][0], stage: mo.steps[i][1] }));
    const run = runOf(steps), states = steps.map((s) => s.state);
    const runHead = { waiting: 'Not started · ' + steps.length + ' steps', running: 'Running · step ' + (states.indexOf('running') + 1) + ' of ' + steps.length,
      failed: 'Failed · ' + count(states, { passed: 'passed', failed: 'failed' }) + ' · ' + mo.at,
      passed: 'Passed · ' + mo.at, stopped: 'Stopped · ' + count(states, { passed: 'passed', stopped: 'stopped', skipped: 'skipped' }) + ' · ' + mo.at }[run];
    // Capabilities: the latest result a Passed or Failed step recorded; nothing else changes them.
    const caps = CAPABILITIES.map((cap) => {
      const s = cap.step && steps[cap.step - 1];
      const when = s && (s.n === 1 ? '9:41 PM' : mo.at);
      if (s && s.state === 'passed') return { mark: 'passed', markWord: 'Works', name: cap.name, sub: 'Works · ' + when + ' · ' + RUN + ', step ' + s.n, result: 'works', golden: true };
      if (s && s.state === 'failed') return { mark: 'failed', markWord: 'Doesn’t work', name: cap.name, sub: 'Doesn’t work: ' + s.stage + ' · ' + when + ' · ' + RUN + ', step ' + s.n, result: 'doesnt', golden: true };
      return { mark: 'waiting', markWord: 'Not checked', name: cap.name, sub: 'Not checked', result: 'not', golden: true };
    });
    const results = caps.map((x) => x.result);
    const capHead = results.every((x) => x === 'not') ? 'Not checked · ' + caps.length + ' capabilities'
      : count(results, { works: 'works', doesnt: 'doesn’t work', not: 'not checked' }).replace(/, /g, ' · ');
    const running = run === 'running';
    return [
      { id: 'run', title: 'Diagnostics run', pill: 'Diagnostics run \u00b7 ' + RUN, icon: Icons.run(), headline: runHead, layout: 'item',
        action: running ? { icon: PIcons.stop(), label: 'Stop the run', onClick: o.onStop } : { icon: Icons.start(), label: 'Start the run', onClick: o.onStart },
        rows: steps.map((s) => ({ mark: s.state, name: s.n + '. ' + s.name, kind: s.kind, sub: s.stage, golden: true })) },
      { id: 'capabilities', title: 'Capabilities', icon: Icons.capabilities(), headline: capHead, layout: 'item', rows: caps },
      { id: 'machine', title: 'This machine', icon: os.icon(), headline: os.headline, rows: [
        v('Chip', 'Apple M2 Pro', true), v('Memory', '32 GB', true), v('Machine', 'MacBook Pro (Mac14,10)', true),
        v('Build', '25B78'), v('Kernel', 'Darwin 25.6.0'), v('Architecture', 'arm64'), v('Denice runs as', 'arm64'),
        v('Cores', '12: 8 performance, 4 efficiency'), v('Threads for Denice', '12'),
        miss('Clock speed', 'unavailable', 'no supported call reports it on Apple chips'),
        v('Virtual machine', 'No'), v('Running emulated', 'No'),
      ] },
      { id: 'graphics', title: 'Graphics and display', icon: Icons.display(), headline: 'Apple M2 Pro · 2 displays', rows: [
        v('Graphics card', 'Apple M2 Pro, in use by Denice', true), v('Main display', 'Built-in Liquid Retina XDR Display', true), v('Size', '3456 × 2234 at 2×', true),
        v('Refresh rate', '120 Hz'), v('HDR', 'Yes'), v('Software drawing', 'No'), v('Graphics level', 'Metal 3'),
        miss('Video memory', 'na', 'Apple chips share memory with graphics'),
        v('Second display', 'LG HDR 4K · 3840 × 2160 at 1× · 60 Hz'),
      ] },
      { id: 'sound', title: 'Sound', icon: Icons.speaker('silent'), headline: 'MacBook Pro Speakers · MacBook Pro Microphone', rows: [
        v('Speaker', 'MacBook Pro Speakers', true), v('Speaker format', '48 kHz · 2 channels', true), v('Microphone', 'MacBook Pro Microphone', true),
        miss('Microphone format', 'wait', 'waits on the microphone starting'),
        miss('Sound server', 'na', 'CoreAudio is part of macOS'),
      ] },
      { id: 'denice', title: 'Denice', icon: Icons.denice(), headline: '0.1.42 · internal', rows: [
        v('Version', '0.1.42-internal+3f9c2a1', true), v('Channel', 'internal', true), v('Started through', 'The loader and host · loader 0.1.7', true),
        v('.NET', '10.0.1'), v('Browser', 'CEF 156.0.15 · Chromium 156'), v('Runtime ID', 'osx-arm64'), v('Encoder', 'VideoToolbox H.264'),
      ] },
    ];
  }

  // ─────────────────────────── OsTile (CHOICE: three designs for Tim) ───────────────────────────
  /** OsTile: the This machine card in Compact at JARVIS's compact-tile size (style.css .compact-tile: 76 tall, radius 16,
   *  title on the top border at the right, a 60 badge column, gap 10, padding 8 12), on Denice's grid: 80 tall (76 rounded
   *  up), radius 16, title 16 tall at 16 from the right (14 rounded up), badge column 64 (60), gap 8 (10), padding 8 12.
   *  props: design 'badge' | 'border' | 'disc', os (an OS entry: icon, version, release, chip, memory, machine).
   *   badge:  JARVIS's layout. "THIS MACHINE" on the border; the logo in the badge column; the OS, then chip and memory.
   *   border: the OS rides the border as the title; a bigger logo; the chip, then memory and the machine.
   *   disc:   no border title; the OS large on the left; the logo in an accent disc on the right. */
  function OsTile(props) {
    const el = h('section', { class: 'dn-dg-os' });
    const c = { props: Object.assign({ design: 'badge', os: OS.macos }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const { design, os } = c.props, d = ' \u00b7 ';
      const lines = { badge: [os.version + d + os.release, os.chip + d + os.memory, 'This machine'],
        border: [os.chip, os.memory + d + os.machine, os.version + ' ' + os.release],
        disc: [os.version, os.release + d + os.chip + d + os.memory, ''] }[design];
      el.dataset.design = design;
      el.setAttribute('aria-label', 'This machine: ' + os.version + ' ' + os.release + ', ' + os.chip + ', ' + os.memory);
      el.replaceChildren(
        lines[2] ? h('span', { class: 'dn-dg-os-title', 'aria-hidden': 'true', text: lines[2] }) : '',
        h('span', { class: 'dn-dg-os-logo', role: 'img', 'aria-label': os.name, html: os.icon() }),
        h('span', { class: 'dn-dg-os-text' }, [h('b', { text: lines[0] }), h('span', { text: lines[1] })]));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  /** DESIGN PAGES ONLY: put the one view where the window shows Diagnostics: the display's empty slot (Golden, Full) or
   *  the right bar (Compact). The view element moves; it is never copied. */
  function place(win, view, where) {
    const into = where === 'rightBar' ? win.s.parts.rightBar.el : win.s.parts.display.empty;
    if (view.el.parentNode !== into) into.append(view.el);
  }

  window.DeniceDiagnostics = { STEP_STATES, TRANSITIONS, KINDS, MISSING, MOMENTS, STEPS, CAPABILITIES, OS, RUN, runOf, stateOf, DiagnosticsCard, DiagnosticsView, OsTile, sample, place };
})();
