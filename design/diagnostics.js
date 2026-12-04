/* PROPOSED: the Diagnostics cards (diagnostics.html): the OS card and the CPU card. Design pages only until Tim says yes;
 * then they move into components.js, and diagnostics.css into components.css, as the speech control's did.
 *
 * Built from the library (components.js). New here:
 *   HeadCard(props)             ONE card naming one part of the machine (the OS card, the CPU card): the maker's logo, two lines
 *   osHead(os), cpuHead(cpu)    the OS card's and the CPU card's data for HeadCard
 *   CardsView(props)            the cards, in the place the window gives Diagnostics: the right bar (Compact) or the display
 *   BRANDS, logoFor(key, out)   each logo, its caption and its maker's trademark line; a maker on the opt-out list shows no logo
 *   STEP_STATES, COMMANDS, run  the diagnostics run: one state model for every step and the run; the commands; the runner
 *   RunnerPanel(props)          the run, in the bottom half of the display: three looks under decision (script, flip, timeline)
 *   Credits(props)              the credits panel: slides up from the window's bottom edge; its button sits at the bottom left
 *   OS, CPU                     SAMPLE data: real readings from three machines (sources: diagnostics.html)
 *   place(win, view, where)     DESIGN PAGES ONLY: puts the one view in the display's empty slot or in the right bar */
(function () {
  'use strict';
  const UI = window.DeniceUI;
  const { h, Icons } = UI;

  /** The words for a fact with no value (machine-facts.html, "How a missing value shows", Full). */
  const MISSING = {
    na: { word: 'Doesn’t apply on this system', tone: 'quiet' },
    unavailable: { word: 'Not available on this machine', tone: 'quiet' },
    wait: { word: 'Not known yet', tone: 'quiet' },
    err: { word: 'Couldn’t read', tone: 'bad' },
  };

  /** Real readings from machines we have, so every value on a card agrees with the others. A fact the source didn't
   *  record is written in the fact list's missing-value words, never made up. brand: the logo's key in BRANDS. */
  const OS = {
    macos: { brand: 'apple', name: 'macOS', major: 'macOS 26', release: 'Tahoe',
      full: '26.6.2 (25G83)', kernelLine: 'Darwin 25.6.0',
      source: 'Tim\u2019s Mac, read Dec 3, 2026 (sysctl, sw_vers, system_profiler)' },
    windows: { brand: 'windows', name: 'Windows', major: 'Windows Server',
      release: '2022', full: '10.0.20348 \u00b7 UBR not read', kernelLine: 'NT 10.0.20348',
      source: 'Windows GPU runner, run 46794589260, Dec 1, 2026, 8:35 PM (windows-host.json, dxdiag.xml)' },
    linux: { brand: 'ubuntu', name: 'Ubuntu', major: 'Ubuntu 24.04',
      release: 'Noble Numbat', full: '24.04.5 LTS', kernel: '6.17.0-1011-azure', kernelLine: 'Linux 6.17.0-1011-azure',
      source: 'Linux GPU runner, run 47249040254, Dec 3, 2026, 8:06 PM (linux-host.txt, nvidia-smi.txt, Xorg99.log)' },
  };
  /** Every logo the cards can show: the maker's own file (sources: diagnostics.html, 4. Logos), its caption (the logo's
   *  accessible name and hover text: required, a logo never draws without it), the maker, and the trademark line in the
   *  form the maker publishes (attribution: the credit the artist asks for). Policy (Tim): "start with Attribution and let
   *  them chose to have their logo not indicated as being supported for our product": a maker on the opt-out list shows
   *  no logo (the plain display mark and the name stand in) and drops out of the credits. */
  const BRANDS = {
    apple: { src: 'icons/os/apple.svg', caption: 'Apple', maker: 'Apple Inc.',
      notice: 'Apple, the Apple logo and macOS are trademarks of Apple Inc., registered in the U.S. and other countries and regions.' },
    windows: { src: 'icons/os/windows.svg', caption: 'Windows', maker: 'Microsoft',
      notice: 'Microsoft, Windows and Windows Server are trademarks of the Microsoft group of companies.' },
    ubuntu: { src: 'icons/os/ubuntu-tag.svg', caption: 'Ubuntu', maker: 'Canonical Ltd.',
      notice: 'Ubuntu and Canonical are registered trademarks of Canonical Ltd.' },
    tux: { src: 'icons/os/tux.svg', caption: 'Linux', maker: 'Larry Ewing',
      attribution: 'Tux was created by Larry Ewing. The vector version was re-illustrated by Garrett LeSage and refined and cleaned up by IFo Hancroft.' },
    intel: { src: 'icons/cpu/intel.svg', caption: 'Intel', maker: 'Intel Corporation',
      notice: 'Intel, the Intel logo and Intel Core are trademarks of Intel Corporation or its subsidiaries.' },
    amd: { src: 'icons/cpu/amd.svg', caption: 'AMD', maker: 'Advanced Micro Devices, Inc.',
      notice: 'AMD, the AMD Arrow logo and AMD EPYC are trademarks of Advanced Micro Devices, Inc.' },
    qualcomm: { src: 'icons/cpu/qualcomm.svg', caption: 'Qualcomm', maker: 'Qualcomm Technologies, Inc.',
      notice: 'Snapdragon and Qualcomm branded products are products of Qualcomm Technologies, Inc. and/or its subsidiaries.' },
    arm: { src: 'icons/cpu/arm.svg', caption: 'Arm', maker: 'Arm Limited',
      notice: 'Arm is a trademark or registered trademark of Arm Limited (or its subsidiaries or affiliates) in the US and/or elsewhere.' },
  };
  /** The chip maker's brand key (machine-facts.html, "2. Processor": Manufacturer, cleaned). */
  const MAKER_BRAND = { Intel: 'intel', AMD: 'amd', Apple: 'apple', Qualcomm: 'qualcomm', Arm: 'arm' };
  /** The logo for a brand, or null when the maker is on the opt-out list (optOut: brand keys). */
  const logoFor = (key, optOut) => (key && BRANDS[key] && !(optOut || []).includes(key)) ? { src: BRANDS[key].src, caption: BRANDS[key].caption } : null;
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
  // ─────────────────────────── HeadCard: the OS card and the CPU card ───────────────────────────
  /** HeadCard: one card that names one part of the machine: the maker's logo at the left, then line 1 (a name with a
   *  qualifier as a subscript) and line 2. The OS card and the CPU card are this one component with different data.
   *  compact (the OS card's D, decided by Tim 2026-12-03): 80 tall (JARVIS .compact-tile 76, on the grid), radius 16,
   *    padding 8 12; logo 56, gap 8; line 1 24, line 2 20, centred beside the logo.
   *  golden (the OS card's A, decided by Tim 2026-12-03: "D, larger"): padding 16; logo 80, gap 16; line 1 32 at the
   *    larger size, then line 2 and line 3, 24 each (80 beside the logo, 112 tall).
   *  props: density 'compact' | 'golden', head { logo { src, caption } | null, title, sub, line2, line2Title, line3 (golden only) }.
   *  A logo must have its caption: it is the logo's accessible name and its hover text, and the card reads as the caption
   *  then the lines ("Intel, Core i9-9980HK, 8 cores, 16 threads, 2.4 GHz"). No logo (the maker opted out): the plain
   *  display mark stands in and the name is on line 1 instead.
   *  A fact that wasn't read is left off the lines and named in the tooltip (line2Title) with its missing words. */
  function HeadCard(props) {
    const el = h('section', { class: 'dn-dg-head' });
    const c = { props: Object.assign({ density: 'compact', head: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const { density, head: d } = c.props;
      if (!d) return c;
      el.dataset.density = density;
      if (d.logo && !d.logo.caption) throw new Error('HeadCard: a logo needs its caption');
      const words = (x) => (x || '').split(' \u00b7 ').filter(Boolean);
      el.setAttribute('aria-label', [d.logo && d.logo.caption, [d.title, d.sub].filter(Boolean).join(' ')].concat(words(d.line2), density === 'golden' ? words(d.line3) : []).filter(Boolean).join(', '));
      const logo = d.logo ? h('img', { src: d.logo.src, alt: d.logo.caption, title: d.logo.caption }) : null;
      const lines = [h('b', {}, [d.title, d.sub ? ' ' : '', d.sub ? h('sub', { text: d.sub }) : '']), h('span', { text: d.line2, title: d.line2Title || null })];
      if (density === 'golden' && d.line3) lines.push(h('span', { text: d.line3 }));
      el.replaceChildren(
        h('span', { class: 'dn-dg-head-logo', 'aria-hidden': logo ? null : 'true', html: logo ? '' : Icons.display() }, [logo]),
        h('span', { class: 'dn-dg-head-text' }, lines));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }
  /** The OS card's head: OS facts only (Tim: "that's the process data not the OS"). Line 1 is the OS and its version
   *  ("macOS 26"), so it stays with or without the logo. */
  const osHead = (os, optOut) => ({ logo: logoFor(os.brand, optOut), title: os.major, sub: os.release, line2: os.full,
    line2Title: os.full + (os.kernel ? ' \u00b7 kernel ' + os.kernel : ''), line3: os.kernelLine });
  /** The CPU card's head: processor facts only (machine-facts.html, "2. Processor"). Line 1 the chip (the maker's name
   *  as the subscript only when its logo isn't shown: the logo carries it); line 2 cores, threads, speed; Golden adds line 3: the architecture, how Denice runs, and performance and
   *  efficiency cores where the chip has them. A fact that wasn't read is left off the line and named in the tooltip with
   *  its missing words (the lines have no room for the reason; the same as the OS card's kernel). */
  function cpuHead(cpu, optOut) {
    const facts = [['cores', 'Cores', (v) => v + ' cores'], ['threads', 'Threads', (v) => v + ' threads'], ['speed', 'Speed', (v) => v],
      ['runs', 'How Denice runs', (v) => 'Denice runs ' + v], ['perf', 'Performance and efficiency cores', (v) => v]];
    const say = {}, missing = [];
    for (const [k, label, fmt] of facts) {
      const x = cpu[k];
      if (!x || (x.missing && x.missing === 'na')) say[k] = null;
      else if (x.missing) { say[k] = null; missing.push(label + ': ' + MISSING[x.missing].word); } else say[k] = fmt(x.v);
    }
    const line = (...xs) => xs.filter(Boolean).join(' \u00b7 ');
    const logo = logoFor(MAKER_BRAND[cpu.maker], optOut);
    return { logo, title: cpu.chip, sub: logo ? '' : cpu.maker, line2: line(say.cores, say.threads, say.speed),
      line2Title: [cpu.raw].concat(missing).join('\n'), line3: line(cpu.arch, say.runs, say.perf) };
  }

  // ─────────────────────────── CardsView ───────────────────────────
  /** CardsView: the OS card, then the CPU card. Compact and Golden: one column; Full: side by side (the Golden cards).
   *  props: density 'compact' | 'golden' | 'full', heads [HeadCard head data], footer (an element pinned to the bottom:
   *  the RunnerPanel) | null, enter (a card added by this set comes in with the entrance), onShown(i) (its entrance ended).
   *  A card once shown stays (Tim: "AS there is no remove once shown they STAY"). The view is one element, moved, never copied. */
  function CardsView(props) {
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics' });
    const cards = [];
    let shown = 0;
    const c = { props: Object.assign({ density: 'golden', heads: [], footer: null, enter: false, onShown: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props;
      el.dataset.density = q.density;
      q.heads.forEach((head, i) => (cards[i] = cards[i] || HeadCard({})).set({ density: q.density === 'compact' ? 'compact' : 'golden', head }));
      for (let i = shown; i < q.heads.length; i++) {
        const card = cards[i].el;
        if (!q.enter) { delete card.dataset.enter; continue; }
        card.dataset.enter = 'true';
        card.addEventListener('animationend', () => { delete card.dataset.enter; if (c.props.onShown) c.props.onShown(i); }, { once: true });
      }
      shown = q.heads.length;
      el.replaceChildren(...cards.slice(0, q.heads.length).map((x) => x.el).concat(q.footer ? [q.footer] : []));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── The diagnostics run ───────────────────────────
  /** One state model for every step, and the run uses the same one (the earlier draft's six states). A step starts
   *  Waiting; Waiting -> Running | Skipped; Running -> Passed | Failed | Stopped. Passed, Failed, Stopped and Skipped are
   *  final: nothing leaves them. Every step always has a stage: a short line saying what it is doing right now. */
  const STEP_STATES = ['Waiting', 'Running', 'Passed', 'Failed', 'Stopped', 'Skipped'];
  const MOVES = { Waiting: ['Running', 'Skipped'], Running: ['Passed', 'Failed', 'Stopped'] };
  /** The commands (names are placeholders: the language is being designed). Each has its Running stage, the line once it has Passed (done), and what it does:
   *  do(ctx) resolves when it is done; the step is then Passed. ctx: show(what) (resolves when the card's entrance ends),
   *  stopRecording() (resolves when the recording has stopped). */
  const COMMANDS = {
    'show OS': { stage: 'Showing the OS', done: 'The OS is shown', does: 'Shows the OS card; Passed when its entrance ends', do: (ctx) => ctx.show('os') },
    'show Chip': { stage: 'Showing the chip', done: 'The chip is shown', does: 'Shows the CPU card below it; Passed when its entrance ends', do: (ctx) => ctx.show('cpu') },
    'end': { stage: 'Stopping the recording', done: 'The recording stopped', does: 'Ends the run and tells the recording to stop; then the run is Passed', do: (ctx) => ctx.stopRecording() },
  };
  /** run(script, ctx, onChange): runs the commands in order. onChange({ run: {state, stage}, steps: [{command, state}] })
   *  after every move; the strip and the page both read only this. ctx.pause(): page pacing between steps. */
  async function run(script, ctx, onChange) {
    const snap = { run: { state: 'Waiting', stage: 'Not started' }, steps: script.map((command) => ({ command, state: 'Waiting' })) };
    const move = (x, to) => { if (!(MOVES[x.state] || []).includes(to)) throw new Error('No move ' + x.state + ' -> ' + to); x.state = to; };
    const tell = () => onChange(JSON.parse(JSON.stringify(snap)));
    tell();
    move(snap.run, 'Running');
    for (const step of snap.steps) {
      const cmd = COMMANDS[step.command];
      move(step, 'Running'); snap.run.stage = cmd.stage; tell();
      await cmd.do(ctx);
      move(step, 'Passed'); snap.run.stage = cmd.done; tell();
      if (ctx.pause) await ctx.pause();
    }
    move(snap.run, 'Passed'); snap.run.stage = 'Run ended; the recording stopped'; tell();
  }

  /** stateWord: a state, written in its colour (one look everywhere a state shows). */
  const stateWord = (state) => h('b', { class: 'dn-dg-st', 'data-state': state.toLowerCase(), text: state });

  /** RunnerPanel: the run, in the bottom half of the Diagnostics display (Tim: "THIS woudl take up about 1/2 of the
   *  bottom of the display and SHOW the execution"). It reads only the runner's snapshot. A heading line ("Diagnostics
   *  run" and the run's state) over one of three looks, under decision on diagnostics.html:
   *   'script'   the script listing, a live cursor: each command with its state; the running one carries its stage under it;
   *   'flip'     two tabs, Now (the current step large: step n of N, the command, its state, its stage, one mark per step)
   *              and Script (the listing); it turns to Now when a step starts and to Script when it ends; a tab click turns it too;
   *   'timeline' one mark per step on a line, the running one lit; the current stage large under it.
   *  When no step is running, the run's own stage stands where the step's would. A polite status says each new stage.
   *  props: look, snap ({ run, steps }), tab 'now' | 'script' (flip only), onTab(tab). */
  function RunnerPanel(props) {
    const el = h('section', { class: 'dn-dg-runner', 'aria-label': 'Diagnostics run' });
    const say = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const c = { props: Object.assign({ look: 'script', snap: null, tab: 'now', onTab: null }, props) };
    const listing = (steps, cur, expand) => h('ol', { class: 'dn-dg-list' }, steps.map((x, i) =>
      h('li', { 'data-state': x.state.toLowerCase(), 'aria-current': x === cur ? 'step' : null }, [
        h('span', { class: 'dn-dg-list-n', text: String(i + 1) }), h('span', { class: 'dn-dg-list-cmd', text: x.command }), stateWord(x.state)]
        .concat(expand && x === cur ? [h('span', { class: 'dn-dg-list-stage', text: COMMANDS[x.command].stage })] : []))));
    const marks = (steps) => h('span', { class: 'dn-dg-marks', 'aria-hidden': 'true' }, steps.map((x) => h('i', { 'data-state': x.state.toLowerCase() })));
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props, snap = q.snap;
      el.dataset.look = q.look;
      if (!snap) return c;
      const cur = snap.steps.find((x) => x.state === 'Running') || null;
      const n = cur ? snap.steps.indexOf(cur) : -1;
      const stage = cur ? COMMANDS[cur.command].stage : snap.run.stage;
      const body = [];
      if (q.look === 'script') {
        body.push(listing(snap.steps, cur, true));
        if (!cur) body.push(h('p', { class: 'dn-dg-runstage', text: snap.run.stage }));
      } else if (q.look === 'flip') {
        const tab = (id, words) => h('button', { type: 'button', role: 'tab', class: 'dn-dg-tab', 'aria-selected': String(q.tab === id), text: words,
          onclick: () => { c.set({ tab: id }); if (c.props.onTab) c.props.onTab(id); } });
        body.push(h('div', { class: 'dn-dg-tabs', role: 'tablist', 'aria-label': 'Show' }, [tab('now', 'Now'), tab('script', 'Script')]));
        body.push(q.tab === 'script' ? listing(snap.steps, cur, false) : h('div', { class: 'dn-dg-now', role: 'tabpanel' }, [
          h('span', { class: 'dn-dg-now-n', text: cur ? 'Step ' + (n + 1) + ' of ' + snap.steps.length : 'The run' }),
          h('b', { class: 'dn-dg-now-cmd', text: cur ? cur.command : (snap.run.state === 'Waiting' ? 'Not started' : 'Ended') }),
          stateWord(cur ? cur.state : snap.run.state), h('span', { class: 'dn-dg-now-stage', text: stage }), marks(snap.steps)]));
      } else {
        body.push(h('ol', { class: 'dn-dg-line' }, snap.steps.map((x, i) => h('li', { 'data-state': x.state.toLowerCase(), 'aria-current': x === cur ? 'step' : null }, [
          h('i', { 'aria-hidden': 'true', text: String(i + 1) }), h('span', { class: 'dn-dg-list-cmd', text: x.command }), stateWord(x.state)]))));
        body.push(h('p', { class: 'dn-dg-runstage dn-dg-runstage-big', text: stage }));
      }
      el.replaceChildren(h('header', { class: 'dn-dg-runner-head' }, [h('b', { text: 'Diagnostics run' }), stateWord(snap.run.state)]), ...body, say);
      if (say.textContent !== stage) say.textContent = stage;
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── Credits ───────────────────────────
  /** Credits: a button at the bottom left of Denice's window (IconButton, small) opens a panel that slides up from the
   *  bottom edge (Panel, soft). It says Denice is open source and that the logos imply no endorsement, then one line per
   *  logo: the logo, its maker, the maker's trademark line (or the artist's attribution). A maker on the opt-out list is
   *  left out. Escape or the button closes it. props: open, brands [keys of the logos Denice can show], optOut [keys], onToggle(open). */
  function Credits(props) {
    const panel = UI.Panel({ emphasis: 'soft', label: 'Credits' });
    panel.el.classList.add('dn-dg-credits');
    panel.el.id = 'dn-dg-credits-' + Math.random().toString(36).slice(2, 8);
    const list = h('ul', { class: 'dn-dg-credits-list' });
    panel.el.append(h('h2', { class: 'dn-dg-credits-title', text: 'Credits' }),
      h('p', { class: 'dn-dg-credits-oss', text: 'Denice is open source. These logos identify the systems and hardware Denice reads on this machine. No maker endorses or supports Denice, and none is implied.' }), list);
    const button = UI.IconButton({ size: 'small', icon: Icons.credits(), label: 'Credits', pressed: null, onClick: () => toggle(!c.props.open) });
    button.el.classList.add('dn-dg-credits-button');
    button.el.setAttribute('aria-controls', panel.el.id);
    const el = h('div', { class: 'dn-dg-credits-host' }, [panel.el, button.el]);
    el.addEventListener('keydown', (e) => { if (e.key === 'Escape' && c.props.open) { toggle(false); button.el.focus(); } });
    const c = { props: Object.assign({ open: false, brands: Object.keys(BRANDS), optOut: [], onToggle: null }, props) };
    const toggle = (open) => { c.set({ open }); if (c.props.onToggle) c.props.onToggle(open); };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props;
      panel.el.dataset.open = String(q.open);
      panel.el.inert = !q.open;
      button.el.setAttribute('aria-expanded', String(q.open));
      list.replaceChildren(...q.brands.filter((k) => !q.optOut.includes(k)).map((k) => {
        const b = BRANDS[k];
        return h('li', {}, [h('span', { class: 'dn-dg-credits-logo' }, [h('img', { src: b.src, alt: b.caption, title: b.caption })]),
          h('span', {}, [h('b', { text: b.maker }), h('span', { text: b.notice || b.attribution })])]);
      }));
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

  window.DeniceDiagnostics = { MISSING, OS, CPU, BRANDS, logoFor, HeadCard, osHead, cpuHead, CardsView, STEP_STATES, MOVES, COMMANDS, run, RunnerPanel, Credits, place };
})();
