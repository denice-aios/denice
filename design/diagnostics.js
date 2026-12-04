/* PROPOSED: the Diagnostics cards (diagnostics.html): the OS card and the CPU card. Design pages only until Tim says yes;
 * then they move into components.js, and diagnostics.css into components.css, as the speech control's did.
 *
 * Built from the library (components.js). New here:
 *   HeadCard(props)             ONE card naming one part of the machine (the OS card, the CPU card): the maker's logo, two lines
 *   osHead(os), cpuHead(cpu)    the OS card's and the CPU card's data for HeadCard
 *   CardsView(props)            the cards, in the place the window gives Diagnostics: the right bar (Compact) or the display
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
   *  record is written in the fact list's missing-value words, never made up. logo: the maker's own file in icons/os/
   *  (null where the maker publishes no file: Windows; see diagnostics.html, "Logos"). */
  const OS = {
    macos: { logo: 'icons/os/apple.svg', name: 'macOS', major: 'macOS 26', release: 'Tahoe',
      full: '26.6.2 (25G83)', kernelLine: 'Darwin 25.6.0',
      source: 'Tim\u2019s Mac, read Dec 3, 2026 (sysctl, sw_vers, system_profiler)' },
    windows: { logo: null, name: 'Windows', major: 'Windows Server',
      release: '2022', full: '10.0.20348 \u00b7 UBR not read', kernelLine: 'NT 10.0.20348',
      source: 'Windows GPU runner, run 46794589260, Dec 1, 2026, 8:35 PM (windows-host.json, dxdiag.xml)' },
    linux: { logo: 'icons/os/ubuntu-tag.svg', name: 'Ubuntu', major: 'Ubuntu 24.04',
      release: 'Noble Numbat', full: '24.04.5 LTS', kernel: '6.17.0-1011-azure', kernelLine: 'Linux 6.17.0-1011-azure',
      source: 'Linux GPU runner, run 47249040254, Dec 3, 2026, 8:06 PM (linux-host.txt, nvidia-smi.txt, Xorg99.log)' },
  };
  /** The chip makers' own logo files (machine-facts.html, "2. Processor": Manufacturer, cleaned). */
  const MAKER_LOGO = { Intel: 'icons/cpu/intel.svg', AMD: 'icons/cpu/amd.svg', Apple: 'icons/os/apple.svg', Qualcomm: 'icons/cpu/qualcomm.svg', Arm: 'icons/cpu/arm.svg' };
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

  // ─────────────────────────── CardsView ───────────────────────────
  /** CardsView: the OS card, then the CPU card. Compact and Golden: one column; Full: side by side (the Golden cards).
   *  props: density 'compact' | 'golden' | 'full', heads [HeadCard head data]. The view is one element, moved, never copied. */
  function CardsView(props) {
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics' });
    const cards = [];
    const c = { props: Object.assign({ density: 'golden', heads: [] }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props;
      el.dataset.density = q.density;
      q.heads.forEach((head, i) => (cards[i] = cards[i] || HeadCard({})).set({ density: q.density === 'compact' ? 'compact' : 'golden', head }));
      el.replaceChildren(...cards.slice(0, q.heads.length).map((x) => x.el));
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

  window.DeniceDiagnostics = { MISSING, OS, CPU, HeadCard, osHead, cpuHead, CardsView, place };
})();
