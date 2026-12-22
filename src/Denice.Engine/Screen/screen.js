/* The Denice screen: the decided layout, with only what is real today. It starts in None, the orb alone. The
 * Diagnostics button opens the Diagnostics display in Golden Right, entering from the right, and pressing it again
 * returns to None. There is no speech region and no way to switch layouts yet. The host draws the GPU orb where the
 * Orb slot reports, and its boot show follows the motion preference the page reports. The Credits button sits at the
 * window's bottom left.
 *
 * Diagnostics draws only what the core sends over the screen channel (channel.js; Diagnostics/DiagnosticsMessages.cs):
 * the cards' facts, the cards shown so far (each { key, card, message }: the OS and CPU cards keyed by their names, each
 * message card by its place among the messages), and the run's snapshots. The core asks it to open Diagnostics (answered once
 * the display has slid in, after the hidden warm-up), to close it (answered once it has slid out), to show each card (answered once the card's entrance ends), and
 * before each step runs, to say it has drawn what was sent (answered once the frame holding it has been drawn).
 */
(function () {
  'use strict';

  const UI = window.DeniceUI;
  const opensIn = 'goldenRight';
  const shell = UI.LayoutShell.mount(document.body, {
    mode: 'none',
    width: innerWidth,
    height: innerHeight,
    speech: false,
    hostDrawn: true,
    display: { content: 'empty' },
    onDiagnostics: (open) => shell.set({ mode: open ? opensIn : 'none' }),
  });
  shell.parts.orb.set({ onRect: window.DeniceHost.orb });
  // The display's slide runs once now, unseen, so the browser has prepared it and the first press slides.
  shell.warmDisplay(opensIn);
  addEventListener('resize', () => shell.set({ width: innerWidth, height: innerHeight }));

  const credits = UI.Credits({});
  shell.el.append(credits.el);

  // ── Diagnostics ──
  /** Where the window shows Diagnostics in a layout: the right bar at Compact density in the compacted layouts, the
   *  display otherwise (Full side by side, Golden in one column). The run shows in Golden only for now (Tim: "Let me
   *  see it in Goldan Right first then We'll figure out how to compress it"). */
  const placeOf = (mode) => (mode.startsWith('compact') ? { density: 'compact', slot: shell.parts.rightBar.el }
    : { density: mode === 'full' ? 'full' : 'golden', slot: shell.parts.display.empty });
  const entering = new Map();
  const runner = UI.RunnerPanel({});
  const view = UI.CardsView({ onShown: (key) => { const done = entering.get(key); entering.delete(key); if (done) done(); } });
  let facts = null, run = null;
  /** The cards shown so far, in the order shown: { key, card, message } as the core sends them. */
  const shown = [];
  const has = (key) => shown.some((x) => x.key === key);
  /** A shown card as CardsView draws it: a message card its message, the OS and CPU cards their heads from the facts. */
  const drawn = (x) => (x.card === 'message' ? { key: x.key, message: x.message } : { key: x.key, head: UI.HEADS[x.card](facts) });

  /** Draws the cards shown so far and the run where the layout puts them; enter: a card new in this draw comes in. */
  function draw(enter) {
    const place = placeOf(shell.props.mode);
    if (view.el.parentNode !== place.slot) place.slot.append(view.el);
    runner.set({ run });
    view.set({ density: place.density, enter, footer: run && place.density === 'golden' ? runner.el : null,
      cards: facts ? shown.map(drawn) : shown.filter((x) => x.card === 'message').map(drawn) });
  }

  const isOpen = () => shell.props.mode === opensIn;
  const press = () => { shell.parts.diagnostics.set({ pressed: true }); shell.set({ mode: opensIn }); draw(false); };
  const release = () => { shell.parts.diagnostics.set({ pressed: false }); shell.set({ mode: 'none' }); draw(false); };
  /** Resolves once the hidden warm-up slide is not running (it is done, or waits for motion and a set() ends it). */
  const warmed = () => new Promise((resolve) => {
    const settled = () => shell.el.dataset.warm !== 'running';
    if (settled()) { resolve(); return; }
    const watch = new MutationObserver(() => { if (settled()) { watch.disconnect(); resolve(); } });
    watch.observe(shell.el, { attributes: true, attributeFilter: ['data-warm'] });
  });
  /** Resolves once the display's own slide ends; at once when nothing slides (reduced motion). */
  const slid = () => new Promise((resolve) => {
    const display = shell.parts.display.el;
    if (UI.reducedMotion(shell.el)) { resolve(); return; }
    const end = (e) => {
      if (e.target !== display || e.propertyName !== 'transform') return;
      display.removeEventListener('transitionend', end); display.removeEventListener('transitioncancel', end);
      resolve();
    };
    display.addEventListener('transitionend', end);
    display.addEventListener('transitioncancel', end);
  });

  // The application-page revision this page's address carries; the host's page checks belong to its connection.
  const revision = new URLSearchParams(location.search).get('revision');
  const reportScreen = (connected) => { if (revision) window.DeniceHost.screen(revision, connected); };
  const channel = window.DeniceChannel.connect({ endpoint: 'screen', onNote: (line) => console.warn(line), onState: reportScreen });
  channel.on('diagnostics.facts', (body) => { facts = body; draw(false); });
  channel.on('diagnostics.run', (body) => { run = body; draw(false); });
  // What the display holds, drawn at once with no entrance: a page that loads mid-run shows the same.
  channel.on('diagnostics.view', (body) => {
    for (const x of body.cards) if (!has(x.key)) shown.push(x);
    if (body.open && !isOpen()) press(); else draw(false);
  });
  channel.handle('diagnostics.open', async () => {
    await warmed();
    if (isOpen()) return {};
    const slide = slid();
    press();
    await slide;
    return {};
  });
  channel.handle('diagnostics.close', async () => {
    await warmed();
    if (!isOpen()) return {};
    const slide = slid();
    release();
    await slide;
    return {};
  });
  // Everything the core sent before this request is already in the page (envelopes arrive in order and each event draws
  // at once). The first animation frame's callback runs before that frame is drawn; the second runs only after the page
  // has finished that frame, so answering there means the frame holding the step now Running has been drawn.
  channel.handle('diagnostics.drawn', () => new Promise((resolve) => {
    requestAnimationFrame(() => requestAnimationFrame(() => resolve({})));
  }));
  channel.handle('diagnostics.show', (x) => {
    if (x.card !== 'message' && !facts) throw Object.assign(new Error('the ' + x.card + ' card has no facts yet'), { code: window.DeniceChannel.FAULTS.refused });
    if (has(x.key)) return {};
    shown.push(x);
    return new Promise((resolve) => {
      entering.set(x.key, () => resolve({}));
      try {
        draw(true);
      } catch (err) {
        // The card could not be drawn (a logo without its caption): it is not shown, and the core hears why.
        shown.splice(shown.indexOf(x), 1);
        entering.delete(x.key);
        throw err;
      }
    });
  });
})();
