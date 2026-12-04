/* PROPOSED: the Diagnostics view (diagnostics.html). Design pages only until Tim says yes; then the components move
 * into components.js and the tokens in diagnostics.css into components.css, as the speech control's did.
 *
 * Built only from the library (components.js): IconButton, Panel and Icons. New here, one per concept:
 *   STEP_STATES, TRANSITIONS   the ONE step state machine every step and every run uses (drawn and specced from these)
 *   KINDS                      the three step kinds; they share the one state machine and the one stage line
 *   MISSING                    the words for a fact with no value (machine-facts.html, the Full states)
 *   DiagnosticsCard(props)     ONE card, drawn at three densities: compact | golden | full
 *   HeadCard(props)            ONE card naming one part of the machine (the OS card, the CPU card): logo, two lines
 *   osHead(os), cpuHead(cpu)    the OS card's and the CPU card's data for HeadCard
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
   *  props: density, cards [DiagnosticsCard props], shown [ids], onToggle(id), status (said once, politely),
   *  lead (elements shown first in the list, above the cards: the OS card). */
  function DiagnosticsView(props) {
    const toggles = h('div', { class: 'dn-dg-toggles', role: 'group', 'aria-label': 'Cards' });
    const list = h('div', { class: 'dn-dg-cards dn-focusable', tabindex: '0', role: 'region', 'aria-label': 'Diagnostics cards' });
    const empty = h('p', { class: 'dn-dg-empty', text: 'No cards chosen. Turn one on above.' });
    const status = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics' }, [toggles, list, status]);
    const made = {};
    const c = { props: Object.assign({ density: 'golden', cards: [], shown: [], onToggle: null, status: '', lead: [] }, props) };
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
      list.replaceChildren(...q.lead, ...(kids.length ? kids : [empty]));
      if (status.textContent !== q.status) status.textContent = q.status;
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── SAMPLE data (design pages only) ───────────────────────────
  /** Real readings from machines we have, so every value on a card agrees with the others. A fact the source didn't
   *  record is written in the fact list's missing-value words, never made up. logo: the maker's own file in icons/os/
   *  (null where the maker publishes no file: Windows; see diagnostics.html, Open for Tim, "Logos"). */
  const OS = {
    macos: { logo: 'icons/os/apple.svg', name: 'macOS', headline: 'macOS 26.6.2 Tahoe', major: 'macOS 26', release: 'Tahoe',
      full: '26.6.2 (25G83)', kernelLine: 'Darwin 25.6.0',
      source: 'Tim\u2019s Mac, read Dec 3, 2026 (sysctl, sw_vers, system_profiler)' },
    windows: { logo: null, name: 'Windows', headline: 'Windows Server 2022', major: 'Windows Server',
      release: '2022', full: '10.0.20348 \u00b7 UBR not read', kernelLine: 'NT 10.0.20348',
      source: 'Windows GPU runner, run 46794589260, Dec 1, 2026, 8:35 PM (windows-host.json, dxdiag.xml)' },
    linux: { logo: 'icons/os/ubuntu-tag.svg', name: 'Ubuntu', headline: 'Ubuntu 24.04 Noble Numbat', major: 'Ubuntu 24.04',
      release: 'Noble Numbat', full: '24.04.5 LTS', kernel: '6.17.0-1011-azure', kernelLine: 'Linux 6.17.0-1011-azure',
      source: 'Linux GPU runner, run 47249040254, Dec 3, 2026, 8:06 PM (linux-host.txt, nvidia-smi.txt, Xorg99.log)' },
  };
  /** The Tux fallback: a distro with no logo of its own. Drawn from the same Linux runner, as if its distro weren't on the list. */
  const TUX = Object.assign({}, OS.linux, { logo: 'icons/os/tux.svg', name: 'Linux', major: 'Linux', release: 'distro not on the list',
    full: 'kernel 6.17.0-1011-azure', kernelLine: 'debian family', source: 'the Linux runner\u2019s kernel, as if its distro had no logo' });
  /** The chip makers' own logo files (machine-facts.html, "2. Processor": Manufacturer, cleaned). */
  const MAKER_LOGO = { Intel: 'icons/cpu/intel.svg', AMD: 'icons/cpu/amd.svg', Apple: 'icons/os/apple.svg', Qualcomm: 'icons/cpu/qualcomm.svg', Arm: 'icons/cpu/arm.svg' };
  /** A logo as a card icon: the maker's file, or the plain display mark where the maker publishes none. */
  const markHtml = (logo) => logo ? '<img src="' + logo + '" alt="">' : Icons.display();
  /** The processors of the same three machines (machine-facts.html, "2. Processor"); v: the value, or missing: a MISSING id.
   *  chip: the brand string with the maker and the words after the model taken off (raw: the whole string). */
  const CPU = {
    macos: { maker: 'Intel', chip: 'Core i9-9980HK', raw: 'Intel(R) Core(TM) i9-9980HK CPU @ 2.40GHz', arch: 'x64', runs: { v: 'native' },
      cores: { v: '8' }, threads: { v: '16' }, speed: { v: '2.4 GHz' },
      source: 'Tim\u2019s Mac, read Dec 3, 2026: machdep.cpu.brand_string, hw.physicalcpu 8, hw.logicalcpu 16, hw.cpufrequency 2400000000, uname -m x86_64' },
    windows: { maker: 'AMD', chip: 'EPYC 7V12', raw: 'AMD EPYC 7V12 64-Core Processor', arch: 'x64', runs: { v: 'native' },
      cores: { missing: 'wait' }, threads: { v: '4' }, speed: { v: '2.4 GHz' },
      source: 'Windows GPU runner, run 46794589260: windows-host.json (name, 64-bit), dxdiag.xml ("(4 CPUs), ~2.4GHz"), tests run as win-x64' },
    linux: { maker: 'AMD', chip: 'EPYC 7V12', raw: 'AMD EPYC 7V12 64-Core Processor', arch: 'x64', runs: { missing: 'wait' },
      cores: { v: '4' }, threads: { v: '4' }, speed: { missing: 'unavailable' },
      source: 'Linux GPU runner, run 47249040254: linux-host.txt (lscpu: x86_64, 4 CPUs, 4 cores, 1 thread per core, no MHz line)' },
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
  const S1 = ['passed', 'Drew frames on AMD Radeon Pro 5600M'];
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

  /** The six cards for Tim's Mac (OS.macos: real readings) and one SAMPLE run, at a moment.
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
      { id: 'machine', title: 'This machine', icon: markHtml(os.logo), headline: os.headline, rows: [
        v('Chip', 'Intel Core i9-9980HK', true), v('Memory', '64 GB', true), v('Machine', 'MacBook Pro (MacBookPro16,4)', true),
        v('Build', '25G83'), v('Kernel', 'Darwin 25.6.0'), v('Architecture', 'x64'), v('Denice runs as', 'x64'),
        v('Cores', '8'), v('Threads', '16'), miss('Performance cores', 'na', 'this chip has one kind of core'),
        v('Clock speed', '2.4 GHz'), v('Virtual machine', 'No'), v('Running emulated', 'No'),
      ] },
      { id: 'graphics', title: 'Graphics and display', icon: Icons.display(), headline: '2 graphics cards \u00b7 1 display', rows: [
        v('Graphics cards', 'AMD Radeon Pro 5600M, Intel UHD Graphics 630', true), miss('In use by Denice', 'wait', 'waits on Denice opening its window', true),
        v('Main display', 'Color LCD, built in, 3072 \u00d7 1920', true),
        v('Video memory', 'AMD Radeon Pro 5600M: 8 GB'), v('Graphics level', 'Metal 3'),
        miss('Refresh rate', 'wait', 'not read yet'), miss('Scale', 'wait', 'read for Denice\u2019s window when it opens'),
      ] },
      { id: 'sound', title: 'Sound', icon: Icons.speaker('silent'), headline: 'MacBook Pro Speakers \u00b7 MacBook Pro Microphone', rows: [
        v('Speaker', 'MacBook Pro Speakers', true), v('Speaker format', '48 kHz \u00b7 2 channels', true), v('Microphone', 'MacBook Pro Microphone', true),
        v('Microphone format', '48 kHz \u00b7 1 channel'), miss('Sound server', 'na', 'CoreAudio is part of macOS'),
      ] },
      { id: 'denice', title: 'Denice', icon: Icons.denice(), headline: '0.1.109256010 \u00b7 fast', rows: [
        v('Version', '0.1.109256010-internal+b4f509b', true), v('Channel', 'fast', true), miss('Started through', 'wait', 'waits on the loader handshake', true),
        miss('.NET', 'wait', 'read while running'), v('Browser', 'CEF 156.0.15 (pinned)'), v('Runtime ID', 'osx-x64'), miss('Encoder', 'wait', 'waits on the recorder starting'),
      ] },
    ];
  }

  // ─────────────────────────── HeadCard: the OS card and the CPU card ───────────────────────────
  /** HeadCard: one card that names one part of the machine: the maker's logo at the left, then line 1 (a name with a
   *  qualifier as a subscript) and line 2. The OS card and the CPU card are this one component with different data.
   *  compact (the OS card's D, decided by Tim 2026-12-03): 80 tall (JARVIS .compact-tile 76, on the grid), radius 16,
   *    padding 8 12; logo 56, gap 8; line 1 24, line 2 20, centred beside the logo.
   *  golden (the OS card's A, decided by Tim 2026-12-03: "D, larger"): padding 16; logo 80, gap 16; line 1 32 at the
   *    larger size, then line 2 and line 3, 24 each (80 beside the logo, 112 tall).
   *  props: density 'compact' | 'golden', head { logo (the maker's file) | null,
   *    name (the logo's words), title, sub, line2, line2Title, line3 (golden only), label (what a screen reader hears) }.
   *  No logo file (the maker publishes none): the plain display mark stands in.
   *  A fact that wasn't read is left off the lines and named in the tooltip (line2Title) with its missing words. */
  function HeadCard(props) {
    const el = h('section', { class: 'dn-dg-head' });
    const c = { props: Object.assign({ density: 'compact', head: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const { density, head: d } = c.props;
      if (!d) return c;
      el.dataset.density = density;
      el.setAttribute('aria-label', d.label);
      const logo = d.logo ? h('img', { src: d.logo, alt: d.name }) : null;
      const lines = [h('b', {}, [d.title + ' ', h('sub', { text: d.sub })]), h('span', { text: d.line2, title: d.line2Title || null })];
      if (density === 'golden' && d.line3) lines.push(h('span', { text: d.line3 }));
      el.replaceChildren(
        h('span', { class: 'dn-dg-head-logo', role: logo ? null : 'img', 'aria-label': logo ? null : d.name, html: logo ? '' : Icons.display() }, [logo]),
        h('span', { class: 'dn-dg-head-text' }, lines));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }
  /** The OS card's head: OS facts only (Tim: "that's the process data not the OS"). */
  const osHead = (os) => ({ logo: os.logo, name: os.name, title: os.major, sub: os.release, line2: os.full,
    line2Title: os.full + (os.kernel ? ' · kernel ' + os.kernel : ''), line3: os.kernelLine,
    label: 'Operating system: ' + os.major + ' ' + os.release + ', ' + os.full });
  /** The CPU card's head: processor facts only (machine-facts.html, "2. Processor"). Line 1 the chip, the maker as the
   *  subscript; line 2 cores, threads, speed; Golden adds line 3: the architecture, how Denice runs, and performance and
   *  efficiency cores where the chip has them. A fact that wasn't read is left off the line and named in the tooltip with
   *  its missing words (the lines have no room for the reason; the same as the OS card's kernel). */
  function cpuHead(cpu) {
    const facts = [['cores', 'Cores', (v) => v + ' cores'], ['threads', 'Threads', (v) => v + ' threads'], ['speed', 'Speed', (v) => v],
      ['runs', 'How Denice runs', (v) => 'Denice runs ' + v], ['perf', 'Performance and efficiency cores', (v) => v]];
    const say = {}, missing = [];
    for (const [k, label, fmt] of facts) {
      const x = cpu[k];
      if (!x || (x.missing && x.missing === 'na')) say[k] = null;
      else if (x.missing) { say[k] = null; missing.push(label + ': ' + MISSING[x.missing].word); } else say[k] = fmt(x.v);
    }
    const line = (...xs) => xs.filter(Boolean).join(' \u00b7 ');
    return { logo: MAKER_LOGO[cpu.maker] || null, name: cpu.maker, title: cpu.chip, sub: cpu.maker, line2: line(say.cores, say.threads, say.speed),
      line2Title: [cpu.raw].concat(missing).join('\n'), line3: line(cpu.arch, say.runs, say.perf),
      label: 'Processor: ' + cpu.maker + ' ' + cpu.chip + ', ' + line(say.cores, say.threads, say.speed, cpu.arch, say.runs) + (missing.length ? '. ' + missing.join('. ') : '') };
  }

  /** DESIGN PAGES ONLY: put the one view where the window shows Diagnostics: the display's empty slot (Golden, Full) or
   *  the right bar (Compact). The view element moves; it is never copied. */
  function place(win, view, where) {
    const into = where === 'rightBar' ? win.s.parts.rightBar.el : win.s.parts.display.empty;
    if (view.el.parentNode !== into) into.append(view.el);
  }

  window.DeniceDiagnostics = { STEP_STATES, TRANSITIONS, KINDS, MISSING, MOMENTS, STEPS, CAPABILITIES, OS, RUN, runOf, stateOf, DiagnosticsCard, DiagnosticsView, HeadCard, osHead, cpuHead, markHtml, CPU, TUX, sample, place };
})();
