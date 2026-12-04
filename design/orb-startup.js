/* Orb startup (orb-startup.html): the startup animation and its sound, in Denice's window (LayoutShell, None, 1280 x 800).
 * The orb is DeniceOrb (denice-orb.js), drawn in the shell's orb slot. The sound is made here with the Web Audio API. */
(function () {
  'use strict';
  const { h, LayoutShell } = DeniceUI, { WindowFrame } = DesignPages;
  const W = 1280, H = 800;
  const sm = (x) => (x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x));
  const mix = (a, b, u) => a + (b - a) * u;

  // ── The beats (seconds at normal speed) ──
  const BEATS = [
    { id: 'tight', name: 'Start tight', from: 0, to: 0.6 },
    { id: 'mark', name: 'Core becomes the mark', from: 0.6, to: 2.0 },
    { id: 'jitter', name: 'Jitter: power on', from: 2.0, to: 2.35 },
    { id: 'open', name: 'Into the Denice orb', from: 2.35, to: 3.9 },
    { id: 'idle', name: 'Denice orb, idle', from: 3.9, to: 4.5 },
  ];
  const END = BEATS[BEATS.length - 1].to, JIT = 2.0, OPEN = 2.35;
  const TIGHT = { radius: 0.55, density: 1, core: 1, filaments: 0.5 }, IDLE = { radius: 1, density: 0.5, core: 0, filaments: 0.15 };   // IDLE = JARVIS's idle (orb.ts)
  const MARK_R = 0.75;   // the sphere opens a little while the mark shows, so the mark is large enough to read

  /** What the orb looks like at time t of the startup. */
  function lookAt(t, reduced) {
    if (reduced) {
      // Reduced motion: no jitter, no shaking, nothing moves; each change is a quick fade.
      const L = Object.assign({ still: true, mark: MARK }, TIGHT);
      if (t < 0.6) return Object.assign(L, { fade: sm(t / 0.2) });
      if (t < JIT + 0.15) return Object.assign(L, { radius: MARK_R, morph: 1, filaments: 0.1, fade: t < 0.7 ? 1 - sm((t - 0.6) / 0.1) : t < JIT ? sm((t - 0.7) / 0.1) : 1 - sm((t - JIT) / 0.15) });
      return Object.assign({ still: true, fade: sm((t - JIT - 0.15) / 0.2) }, IDLE);
    }
    const L = { mark: MARK, fade: 1, morph: 0, jitter: 0 };
    if (t < 0.6) return Object.assign(L, TIGHT, { fade: sm(t / 0.25) });
    if (t < JIT) {
      const u = sm((t - 0.6) / 0.55);
      return Object.assign(L, TIGHT, { radius: mix(TIGHT.radius, MARK_R, u), morph: u, filaments: mix(0.5, 0.1, u) });
    }
    if (t < OPEN) {
      const k = (t - JIT) / (OPEN - JIT);
      return Object.assign(L, TIGHT, { radius: MARK_R, filaments: 0.25 + 0.75 * k, morph: t < JIT + 0.1 ? 1 : 1 - sm((t - JIT - 0.1) / 0.15), jitter: 1 - 0.4 * k });
    }
    const u = sm((t - OPEN) / 1.55);
    return Object.assign(L, { radius: mix(MARK_R, IDLE.radius, u), density: mix(TIGHT.density, IDLE.density, u),
      core: mix(TIGHT.core, IDLE.core, u), filaments: mix(1, IDLE.filaments, u) });
  }

  // ── The sound: a power-on surge, electrical crackle and a low thump on the jitter; a soft swell under the opening ──
  let audio = null, master = null;
  /** A gain envelope: silent at t0, up to peak over attack, back down over decay. */
  const env = (g, t0, peak, attack, decay) => { g.gain.setValueAtTime(0.0001, t0); g.gain.exponentialRampToValueAtTime(peak, t0 + attack); g.gain.exponentialRampToValueAtTime(0.0001, t0 + attack + decay); };
  /** Sparse sparks of noise, seconds long. */
  function sparks(ctx, seconds, rate) {
    const len = Math.ceil(ctx.sampleRate * seconds), buf = ctx.createBuffer(1, len, ctx.sampleRate), d = buf.getChannelData(0);
    for (let i = 0; i < len; i++) d[i] = Math.random() < rate ? (Math.random() * 2 - 1) : (Math.random() * 2 - 1) * 0.05 * (Math.random() < 0.3 ? 1 : 0);
    return buf;
  }

  /** The previous sound (Tim: "THE soudn is VERY good but not perfect"). at: the context time t = 0 plays at; k: stretch
   *  (4 in slow motion). */
  function previousSound(at, k, reduced) {
    const ctx = audio, J = at + JIT * k, out = master;
    if (!reduced) {
      // Surge: a buzzing rise through a band-pass, sharp and short.
      const surge = ctx.createOscillator(), sf = ctx.createBiquadFilter(), sg = ctx.createGain();
      surge.type = 'sawtooth'; surge.frequency.setValueAtTime(70, J - 0.03 * k); surge.frequency.exponentialRampToValueAtTime(1100, J + 0.12 * k);
      sf.type = 'bandpass'; sf.frequency.setValueAtTime(600, J); sf.Q.value = 2;
      env(sg, J - 0.03 * k, 0.32, 0.03 * k, 0.2 * k);
      surge.connect(sf).connect(sg).connect(out); surge.start(J - 0.03 * k); surge.stop(J + 0.3 * k);
      // Crackle: sparse sparks of noise through a high-pass, for the length of the jitter.
      const buf = sparks(ctx, 0.35 * k, 0.012);
      const crackle = ctx.createBufferSource(), cf = ctx.createBiquadFilter(), cg = ctx.createGain();
      crackle.buffer = buf; cf.type = 'highpass'; cf.frequency.value = 1800;
      cg.gain.setValueAtTime(0.5, J); cg.gain.linearRampToValueAtTime(0.0001, J + 0.35 * k);
      crackle.connect(cf).connect(cg).connect(out); crackle.start(J);
      // Thump: a low sine dropping in pitch, on the first jitter frame.
      const thump = ctx.createOscillator(), tg = ctx.createGain();
      thump.frequency.setValueAtTime(120, J); thump.frequency.exponentialRampToValueAtTime(38, J + 0.2 * k);
      env(tg, J, 0.9, 0.006 * k, 0.28 * k);
      thump.connect(tg).connect(out); thump.start(J); thump.stop(J + 0.4 * k);
    }
    // Swell: two soft tones under the opening, well below the jitter.
    const S = at + (reduced ? JIT + 0.15 : OPEN) * k, Sl = (reduced ? 0.6 : 1.55) * k, lp = ctx.createBiquadFilter(), wg = ctx.createGain();
    lp.type = 'lowpass'; lp.frequency.value = 900;
    wg.gain.setValueAtTime(0.0001, S); wg.gain.linearRampToValueAtTime(0.05, S + Sl * 0.45); wg.gain.linearRampToValueAtTime(0.0001, S + Sl);
    lp.connect(wg).connect(out);
    for (const f of [220, 329.6]) { const o = ctx.createOscillator(); o.type = 'sine'; o.frequency.value = f; o.connect(lp); o.start(S); o.stop(S + Sl + 0.05); }
  }

  /** The same start-up sound, a touch more inviting (Tim: "make it a touch more "inviting""): a softer, rounder surge; a short,
   *  warm sparkle in place of the harsh crackle; a round thump; and the swell rising to a major chord (A, C sharp, E, A) with a
   *  light chorus and a short room tail, landing as a welcome. Same moments: the jitter and the opening. */
  function invitingSound(at, k, reduced) {
    const ctx = audio, J = at + JIT * k, out = master;
    // A short room: a decaying noise impulse, mixed in lightly.
    const room = ctx.createConvolver(), rl = Math.ceil(ctx.sampleRate * 1.1), ir = ctx.createBuffer(2, rl, ctx.sampleRate);
    for (let c = 0; c < 2; c++) { const d = ir.getChannelData(c); for (let i = 0; i < rl; i++) d[i] = (Math.random() * 2 - 1) * Math.pow(1 - i / rl, 3); }
    room.buffer = ir; const wet = ctx.createGain(); wet.gain.value = 0.28; room.connect(wet).connect(out);
    const send = (node) => { node.connect(out); node.connect(room); };
    if (!reduced) {
      // Surge: a triangle rising through a low-pass, eased in rather than struck.
      const surge = ctx.createOscillator(), sf = ctx.createBiquadFilter(), sg = ctx.createGain();
      surge.type = 'triangle'; surge.frequency.setValueAtTime(90, J - 0.08 * k); surge.frequency.exponentialRampToValueAtTime(660, J + 0.12 * k);
      sf.type = 'lowpass'; sf.frequency.value = 1400; sf.Q.value = 0.7;
      env(sg, J - 0.08 * k, 0.24, 0.08 * k, 0.22 * k);
      surge.connect(sf).connect(sg); send(sg); surge.start(J - 0.08 * k); surge.stop(J + 0.3 * k);
      // Sparkle: the crackle, shorter and warmer (band-passed, its harsh top rolled off).
      const sp = ctx.createBufferSource(), bp = ctx.createBiquadFilter(), lp2 = ctx.createBiquadFilter(), cg = ctx.createGain();
      sp.buffer = sparks(ctx, 0.18 * k, 0.01); bp.type = 'bandpass'; bp.frequency.value = 2600; bp.Q.value = 0.8; lp2.type = 'lowpass'; lp2.frequency.value = 4500;
      cg.gain.setValueAtTime(0.32, J); cg.gain.exponentialRampToValueAtTime(0.0001, J + 0.18 * k);
      sp.connect(bp).connect(lp2).connect(cg); send(cg); sp.start(J);
      // Thump: rounder and softer, a slower attack and a gentler drop.
      const thump = ctx.createOscillator(), tl = ctx.createBiquadFilter(), tg = ctx.createGain();
      thump.frequency.setValueAtTime(95, J); thump.frequency.exponentialRampToValueAtTime(52, J + 0.3 * k);
      tl.type = 'lowpass'; tl.frequency.value = 400;
      env(tg, J, 0.55, 0.02 * k, 0.34 * k);
      thump.connect(tl).connect(tg).connect(out); thump.start(J); thump.stop(J + 0.45 * k);
    }
    // Swell: A major rising (A3, C#4, E4, A4), each note two voices a few cents apart (a light chorus), into the room.
    const S = at + (reduced ? JIT + 0.15 : OPEN) * k, Sl = (reduced ? 0.6 : 1.55) * k, lp = ctx.createBiquadFilter(), wg = ctx.createGain();
    lp.type = 'lowpass'; lp.frequency.value = 1800;
    wg.gain.setValueAtTime(0.0001, S); wg.gain.linearRampToValueAtTime(0.045, S + Sl * 0.5); wg.gain.linearRampToValueAtTime(0.0001, S + Sl);
    lp.connect(wg); send(wg);
    [220, 277.18, 329.63, 440].forEach((f, n) => {
      const on = S + n * 0.12 * k;
      for (const cents of [-4, 4]) {
        const o = ctx.createOscillator(), g = ctx.createGain();
        o.type = 'sine'; o.frequency.value = f; o.detune.value = cents;
        g.gain.setValueAtTime(0.0001, on); g.gain.linearRampToValueAtTime(0.5, on + 0.15 * k);
        o.connect(g).connect(lp); o.start(on); o.stop(S + Sl + 0.05);
      }
    });
  }
  const SOUNDS = { previous: previousSound, inviting: invitingSound };

  // ── The window and the orb in its slot ──
  const tools = document.getElementById('tools');
  const frame = WindowFrame(document.getElementById('frame'), { width: W, height: H, fit: true });
  const shell = LayoutShell.mount(frame.stage, { mode: 'none', width: W, height: H, speech: false, display: { content: 'empty' } });
  const slot = shell.parts.orb.el, size = shell.geometry.orb.size;
  slot.querySelector('canvas').style.visibility = 'hidden';   // the design site's current stand-in; DeniceOrb draws here instead
  const canvas = h('canvas', { class: 'os-orb', 'aria-hidden': 'true' });
  slot.append(canvas);
  canvas.width = canvas.height = Math.round(size * (devicePixelRatio || 1));
  const MARK = DeniceOrb.readMark(window.AAIE_MARK_POINTS, { n: [96, 128, 255], t: [40, 224, 204], w: [236, 246, 255] });
  const orb = DeniceOrb.create(canvas);

  // ── Controls ──
  let voice = 'inviting', speed = 1, reduced = matchMedia('(prefers-reduced-motion: reduce)').matches, muted = false;
  let playing = false, t0 = 0, held = END, clock0 = performance.now();
  const btn = (text, onclick) => h('button', { class: 'pg-btn', type: 'button', text, onclick });
  const check = (text, on, onchange) => { const i = h('input', { type: 'checkbox' }); i.checked = on; i.addEventListener('change', () => onchange(i.checked)); return h('label', { class: 'pg-check' }, [i, h('span', { text })]); };
  const play = btn('Play', () => start());
  const replay = btn('Replay', () => start());
  tools.append(play, replay,
    h('span', { class: 'pg-small pg-soft', text: 'Sound' }),
    (() => { const row = h('span'); DesignPages.Picker(row, [['previous', 'Previous sound'], ['inviting', 'Inviting']], voice, (v) => { voice = v; }, 'Sound'); return row; })(),
    check('Sound off', muted, (v) => { muted = v; if (master) master.gain.value = v ? 0 : 0.8; }),
    check('Slow motion (0.25×)', false, (v) => { speed = v ? 0.25 : 1; }),
    check('Reduced motion', reduced, (v) => { reduced = v; }),
    check('Real size (1:1)', false, (v) => frame.setFit(!v)));
  function start() {
    if (!audio) { audio = new AudioContext(); master = audio.createGain(); master.gain.value = muted ? 0 : 0.8; master.connect(audio.destination); }
    const go = () => {
      document.body.dataset.audio = audio.state;
      SOUNDS[voice](audio.currentTime + 0.05, 1 / speed, reduced);
      t0 = performance.now() + 50; playing = true; play.textContent = 'Playing';
    };
    if (audio.state !== 'running') audio.resume().then(go); else go();
  }

  // ── At idle: JARVIS's real orb beside the Denice orb, the same size (the window's orb, 288) on JARVIS's background ──
  JarvisOrb.createOrb(document.getElementById('jarvisOrb'), { core: true, ownRenderer: true }).setState('idle');
  const side = document.getElementById('deniceOrb');
  side.width = side.height = Math.round(288 * (devicePixelRatio || 1));
  const sideOrb = DeniceOrb.create(side);

  // ── The timeline under the window ──
  const tl = document.getElementById('timeline'), head = h('div', { class: 'os-head' });
  tl.append(...BEATS.map((b) => h('button', { class: 'os-beat', type: 'button', 'data-id': b.id, style: 'flex:' + (b.to - b.from),
    html: '<b>' + b.name + '</b><span>' + b.from.toFixed(2) + '–' + b.to.toFixed(2) + ' s</span>',
    onclick: () => { playing = false; play.textContent = 'Play'; held = (b.from + b.to) / 2; } })), head);

  function tick(now) {
    let t = held;
    if (playing) {
      t = Math.max(0, (now - t0) / 1000 * speed);
      if (t >= END) { playing = false; held = END; t = END; play.textContent = 'Play'; }
    }
    head.style.left = (t / END * 100) + '%';
    // Each orb is drawn only while it is on screen.
    const seen = (el) => { const r = el.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight; };
    if (seen(canvas)) orb.draw(lookAt(t, reduced), (now - clock0) / 1000 * speed);
    if (seen(side)) sideOrb.draw(IDLE, (now - clock0) / 1000);
    requestAnimationFrame(tick);
  }
  requestAnimationFrame(tick);

  // ── The real start phases (origin/working 34b2cbc) and the beat each would carry ──
  const PHASES = [
    ['Loader, host, .NET', 'No window yet.', '', 'denice-loader main.rs:3-4 · denice-entry main.rs:3-5 · Program.cs:167-191'],
    ['Window and GPU', 'The window opens; first frame.', 'Start tight', 'DesktopRun.cs:64-68 · DesktopFrames.cs:113-117'],
    ['Audio output', 'Denice can play sound from here.', 'Start tight (held)', 'DesktopRun.cs:70-74'],
    ['Browser engine', 'CEF loads and opens the start page; up to 15 s.', 'Core becomes the mark; the jitter as the start page’s first frame arrives', 'DesktopRun.cs:79-80 · ApplicationPageFollower.cs:93-106'],
    ['Start page', 'The server starts.', 'Into the Denice orb', 'StartupPage.cs:46-52 · ApplicationPageFollower.cs:95-99'],
    ['Screen loading', 'Same orb slot; the orb does not move.', 'Into the Denice orb (ends)', 'ApplicationPageFollower.cs:134-171 · screen.js:10-19'],
    ['Ready', 'None: the orb alone, the Diagnostics button.', 'Denice orb, idle', 'screen.js:17-21 · ScreenSlice.cs:209-219'],
  ];
  const strip = document.getElementById('strip');
  strip.append(...PHASES.map(([name, what, beat, src], i) => h('li', { html: '<b>' + (i + 1) + '. ' + name + '</b>' + what
    + '<span class="os-on">' + (beat || 'No orb') + '</span><span class="os-src">' + src + '</span>' })));
  strip.after(h('p', { class: 'pg-small', html: '<b>Would need building:</b> the app’s GPU orb draws one look today (<code>OrbScene.cs:105-160</code>) and nothing before the page reports its slot (<code>DesktopFrames.cs:51</code>), so the host would draw this orb, with its core modes, from the window’s first frame, and play the sound through its own audio output. No start phase is timed yet, so whether the beats fit the real phases is not known: if the browser engine is slow, the mark holds until it is up.' }));
})();
