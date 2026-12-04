/* Denice control library. ONE component per concept; every view is built only from these.
 *
 * Contract for every component:
 *   const c = DeniceUI.<Name>(props)  ->  { el, set(partialProps), props }
 *   - `el` is the component's root element. A view appends it; it never edits its inside or styles it.
 *   - `set` merges props and re-renders. State lives in props only.
 *   - Callbacks are props named on<Event>.
 * Styling is components.css only. Sizes are CSS px = window points; nothing scales.
 * Icons are the single icon set below (JARVIS's where JARVIS has the concept, the approved mock-up's otherwise).
 */
(function () {
  'use strict';

  // ─────────────────────────── helpers ───────────────────────────
  function h(tag, attrs, kids) {
    const el = document.createElement(tag);
    for (const k in attrs || {}) {
      const v = attrs[k];
      if (v === null || v === undefined || v === false) continue;
      if (k === 'class') el.className = v;
      else if (k === 'html') el.innerHTML = v;
      else if (k === 'text') el.textContent = v;
      else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
      else el.setAttribute(k, v === true ? '' : v);
    }
    for (const kid of [].concat(kids || [])) if (kid) el.append(kid.el || kid);
    return el;
  }
  const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  /** The layout tokens and the one layout function live in layout.js (loaded first). */
  const layout = window.DeniceLayout;
  const token = layout.token;
  function reducedMotion(el) {
    return matchMedia('(prefers-reduced-motion: reduce)').matches || !!(el && el.closest && el.closest('.dn-reduce-motion'));
  }
  function make(render, defaults, props) {
    const c = { props: Object.assign({}, defaults, props) };
    c.set = (p) => { Object.assign(c.props, p); render(c); return c; };
    return c;
  }
  const svg = (inner, vb) => '<svg viewBox="' + (vb || '0 0 24 24') + '" aria-hidden="true" focusable="false">' + inner + '</svg>';

  // ─────────────────────────── Icons (the one set) ───────────────────────────
  const Icons = {
    // JARVIS RightPanel.tsx Diagnostics tab
    diagnostics: () => svg('<polyline points="2,12 6,12 9,4 15,20 18,12 22,12"/>'),
    // approved display mock-up
    back: () => svg('<path d="M15 5l-7 7 7 7"/>'),
    forward: () => svg('<path d="M9 5l7 7-7 7"/>'),
    reload: () => svg('<path d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7"/>'),
    moveAway: () => svg('<path d="M9 6l6 6-6 6"/>'),
    lock: () => svg('<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>'),
    warning: () => svg('<path d="M12 4l9 16H3z"/><path d="M12 10v4M12 17v.5"/>'),
    // JARVIS MuteButton.tsx
    mic: (muted) => svg('<path d="M12 1a3 3 0 0 0-3 3v8a3 3 0 0 0 6 0V4a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="23"/>' +
      (muted ? '<line x1="3" y1="2" x2="21" y2="22" stroke-width="2.2"/>' : '')),
    // the listening mark: JARVIS's mic, small
    listening: () => svg('<path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/>'),
    // JARVIS SpeakerButton.tsx; saying: silent | speaking | stopped | muted
    speaker: (saying) => svg('<path class="dn-sp-body' + (saying === 'speaking' ? ' is-lit' : '') + '" d="M11 5 6 9H2v6h4l5 4V5z"/>' +
      (saying === 'speaking' ? '<path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/>' : '') +
      (saying === 'stopped' ? '<rect x="15" y="9" width="6" height="6" rx="1" fill="currentColor" stroke="none"/>' : '') +
      (saying === 'muted' ? '<line x1="15" y1="9" x2="21" y2="15" stroke-width="2.2"/><line x1="21" y1="9" x2="15" y2="15" stroke-width="2.2"/>' : '')),
    // JARVIS AudioHeadset.tsx; hearing: listening | starting | not-listening | muted | off
    headset: (hearing, saying, allOff) => {
      if (allOff) return svg('<path d="M18.36 6.64a9 9 0 1 1-12.73 0" stroke-width="2.2"/><line x1="12" y1="2" x2="12" y2="12" stroke-width="2.2"/>');
      const boom = hearing === 'listening' || hearing === 'starting' ? ' is-listening' : '';
      return svg('<path class="dn-hs-band" d="M4.5 14V12a7.5 7.5 0 0 1 15 0v2"/>' +
        '<g class="dn-hs-cups' + (saying === 'speaking' ? ' is-lit' : '') + '"><rect x="3" y="13" width="4" height="6.5" rx="1.5"/><rect x="17" y="13" width="4" height="6.5" rx="1.5"/></g>' +
        (saying === 'stopped' ? '<line x1="8.5" y1="16" x2="15.5" y2="16" stroke-width="2"/>' : '') +
        (saying === 'muted' ? '<g stroke-width="2"><line x1="1.5" y1="12" x2="8.5" y2="20.5"/><line x1="15.5" y1="12" x2="22.5" y2="20.5"/></g>' : '') +
        '<g class="dn-hs-boom' + boom + '"><path d="M5 19.5v.5a2.5 2.5 0 0 0 2.5 2.5h2.6"/><circle cx="12" cy="22.5" r="1.7"' +
        (hearing === 'starting' ? ' stroke-dasharray="1.6 1.4"' : '') + '/></g>' +
        (hearing === 'muted' || hearing === 'off' ? '<line x1="9" y1="18.5" x2="15.5" y2="24" stroke-width="2.2"/>' : ''), '0 0 24 25');
    },
    // ── Diagnostics (proposed: diagnostics.html). Same line weight and accent as the set above. ──
    // The three systems' logos (Tim: "I want to see the logo of the OS."): Apple's apple, the Windows four panes, Linux's
    // Tux. Drawn here as plain one-colour fills in the accent (currentColor); Tux's belly, eyes and beak are cut out in
    // --dn-logo-cut (the ground behind the logo by default), so it reads in one colour.
    osMac: () => svg('<g fill="currentColor" stroke="none"><path d="M15.9 12.7c0-1.6.8-2.8 2.1-3.6-.8-1.2-2-1.9-3.3-1.9-1.4 0-2.1.8-3.1.8-1 0-1.9-.8-3.2-.8C6.3 7.2 4.6 9 4.6 12c0 3.5 2.4 8.6 4.6 8.6 1 0 1.7-.7 2.9-.7 1.2 0 1.8.7 2.9.7 1.6 0 3-2.6 3.6-4.3-1.7-.7-2.7-2.1-2.7-3.6z"/>' +
      '<path d="M12.3 6.5c-.1-1.9 1.4-3.6 3.2-3.9.2 1.9-1.4 3.7-3.2 3.9z"/></g>'),
    osWindows: () => svg('<g fill="currentColor" stroke="none"><rect x="3" y="3" width="8.5" height="8.5" rx=".5"/><rect x="12.5" y="3" width="8.5" height="8.5" rx=".5"/>' +
      '<rect x="3" y="12.5" width="8.5" height="8.5" rx=".5"/><rect x="12.5" y="12.5" width="8.5" height="8.5" rx=".5"/></g>'),
    osLinux: () => svg('<g stroke="none"><path fill="currentColor" d="M12 2.2c-2.5 0-3.9 2.1-3.9 4.9 0 1.4-.6 2.4-1.5 3.8C5.4 12.6 4.6 14.6 4.6 16.6c0 2.6 3.1 4.2 7.4 4.2s7.4-1.6 7.4-4.2c0-2-.8-4-2-5.7-.9-1.4-1.5-2.4-1.5-3.8 0-2.8-1.4-4.9-3.9-4.9z"/>' +
      '<g style="fill:var(--dn-logo-cut, var(--dn-ground))"><ellipse cx="12" cy="15.4" rx="3.9" ry="4.3"/><circle cx="10.6" cy="6.4" r="1"/><circle cx="13.4" cy="6.4" r="1"/><path d="M10.6 8.4h2.8L12 10z"/></g>' +
      '<g fill="currentColor"><ellipse cx="8.6" cy="21.2" rx="2.4" ry="1"/><ellipse cx="15.4" cy="21.2" rx="2.4" ry="1"/></g></g>'),
    // A processor, as a plain mark (no maker's logo): the stand-in while a maker's logo terms are open.
    chip: () => svg('<rect x="6" y="6" width="12" height="12" rx="2"/><rect x="9.5" y="9.5" width="5" height="5" rx="1"/><path d="M9 2.5V6M15 2.5V6M9 18v3.5M15 18v3.5M2.5 9H6M2.5 15H6M18 9h3.5M18 15h3.5"/>'),
    display: () => svg('<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>'),
    denice: () => svg('<circle cx="12" cy="12" r="8"/><path d="M8.5 10.5a4 4 0 0 1 3.5-3.5"/>'),
    capabilities: () => svg('<path d="M4 7.5l2 2 3.5-3.5M4 15.5l2 2 3.5-3.5"/><path d="M13 8h7M13 16h7"/>'),
    run: () => svg('<g fill="currentColor" stroke="none"><circle cx="5" cy="6" r="1.5"/><circle cx="5" cy="12" r="1.5"/><circle cx="5" cy="18" r="1.5"/></g><path d="M9 6h11M9 12h11M9 18h11"/>'),
    start: () => svg('<path d="M8 5.5v13l10.5-6.5z" fill="currentColor" stroke="none"/>'),
    // Step kinds: run code, a scripted user interaction, an event from outside
    stepCode: () => svg('<path d="M9 7l-5 5 5 5M15 7l5 5-5 5"/>'),
    stepUser: () => svg('<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>'),
    stepEvent: () => svg('<path d="M13 3L5 13.5h6L10 21l8-10.5h-6z"/>'),
    // A step's state (and a capability's result): one circle, one inner mark per state, so colour is never the only sign
    stepState: (state) => svg('<circle cx="12" cy="12" r="8"/>' + ({
      waiting: '',
      running: '<circle cx="12" cy="12" r="3.5" fill="currentColor" stroke="none"/>',
      passed: '<path d="M8 12.5l2.7 2.7L16 9.5"/>',
      failed: '<path d="M9 9l6 6M15 9l-6 6"/>',
      stopped: '<rect x="9.5" y="9.5" width="5" height="5" rx=".5" fill="currentColor" stroke="none"/>',
      skipped: '<path d="M8.5 12h7"/>',
    }[state] || '')),
  };

  // ─────────────────────────── IconButton ───────────────────────────
  /** IconButton: every icon-only button.
   *  props: icon (svg string), label (required: aria-label + title), size 'control'|'toolbar'|'small',
   *         tone 'accent'|'plain', look 'normal'|'quiet'|'active'|'alert', pressed true|false|null (null = not a toggle),
   *         disabled, onClick.
   *  states: hover, :focus-visible ring, :active, aria-pressed, disabled (35% opacity), look. */
  function IconButton(props) {
    const el = h('button', { type: 'button', class: 'dn-iconbutton' });
    const c = make((c) => {
      const p = c.props;
      el.dataset.size = p.size; el.dataset.tone = p.tone; el.dataset.look = p.look;
      el.setAttribute('aria-label', p.label); el.title = p.label;
      if (p.pressed === null) el.removeAttribute('aria-pressed'); else el.setAttribute('aria-pressed', String(!!p.pressed));
      el.disabled = !!p.disabled;
      el.innerHTML = p.icon;
    }, { icon: '', label: '', size: 'control', tone: 'accent', look: 'normal', pressed: null, disabled: false, onClick: null }, props);
    el.addEventListener('click', (e) => { if (c.props.onClick) c.props.onClick(e); });
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── Panel ───────────────────────────
  /** Panel: the one region frame. props: emphasis 'strong' (JARVIS lit frame: the display) | 'soft' (JARVIS
   *  caption-box frame on a scrim: transcript, right bar) | 'none' (no visible box); label (makes it a named region). */
  function Panel(props) {
    const el = h('div', { class: 'dn-panel' });
    const c = make((c) => {
      el.dataset.emphasis = c.props.emphasis;
      if (c.props.label) { el.setAttribute('role', 'region'); el.setAttribute('aria-label', c.props.label); }
    }, { emphasis: 'soft', label: '' }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── Orb ───────────────────────────
  /** Orb: the square slot the host draws the GPU orb into (orb and glow stay inside the slot).
   *  props: size (px, set by LayoutShell), onRect(rect) called whenever the slot's window rect changes (the host
   *  reads it, as the spike's display reports `geo`). The drawing is a STAND-IN for the design pages (Tim: "JUST GIVE
   *  ME A FAKE BUT OBVIOUSE SPERE FOR THE ORB UNTIL I tell you I need more!"): a plain shaded sphere in the accent
   *  colour, lighter top-left and darker at the edge, filling the slot. No dots, no motion, no label. */
  /** Orb: a square slot the host draws the orb in. props: size, onRect({x, y, size}), state, level, draw.
   *  draw false (the app): the page draws nothing in the slot; the host draws the GPU orb at the reported rect.
   *  state null (the default, every layout window): the plain shaded sphere. Tim: "JUST GIVE ME A FAKE BUT OBVIOUSE
   *  SPERE FOR THE ORB UNTIL I tell you I need more!"
   *  state 'idle'|'listening'|'thinking'|'speaking'|'compacting': JARVIS's particle orb in that state (ORB_STATES; SPEC.md
   *  section 4.1), drawn in 2D from JARVIS's own numbers (jarvis/frontend/src/orb.ts). level (0..1) stands for the
   *  audio JARVIS reads from its player while speaking (bass and mid bands). */
  const ORB_STATES = {   // orb.ts:483-499 targets; colours orb.ts:75-77 (listening keeps the idle colour, orb.ts:736)
    idle:       { radius: 28, speed: 0.05, bright: 0.5,  size: 0.35, lines: 0.15, electrons: 0,     colour: 0x4ca8e8 },
    listening:  { radius: 22, speed: 0.3,  bright: 0.65, size: 0.4,  lines: 0.4,  electrons: 0,     colour: 0x4ca8e8 },
    thinking:   { radius: 16, speed: 1.6,  bright: 0.7,  size: 0.3,  lines: 1.0,  electrons: 0.015, colour: 0x6ec4ff },
    speaking:   { radius: 18, speed: 0.2,  bright: 0.7,  size: 0.4,  lines: 0.8,  electrons: 0,     colour: 0x5ab8f0 },
    compacting: { radius: 12, speed: 0.08, bright: 0.28, size: 0.28, lines: 0.0,  electrons: 0,     colour: 0x3a5f8a },
  };
  /** JARVIS's particle orb (orb.ts createOrb, main orb: 2000 particles, core on), one frame at a time on a 2D canvas.
   *  Same camera (fov 45, FILL .95, R_MAX 30, Z_NEAREST 10), same per-frame easing (.02), colour lerp (.015, .03 when
   *  compacting), tumble on a state change, thinking spin (.012), depth breathing, lines (distance 8, opacity x .12),
   *  thinking electrons and the core (#d8f3ff, halo 2.2x at .25). Additive blending = 'lighter'. */
  function particleOrb() {
    const N = 2000, R_MAX = 30, Z_NEAREST = 10, FILL = 0.95, MARGIN = 0.5, FOV = 45 * Math.PI / 180;
    const pos = new Float32Array(N * 3), vel = new Float32Array(N * 3), phase = new Float32Array(N);
    for (let i = 0; i < N; i++) {
      const th = Math.random() * Math.PI * 2, ph = Math.acos(2 * Math.random() - 1), r = Math.pow(Math.random(), 0.5) * 25;
      pos[i * 3] = r * Math.sin(ph) * Math.cos(th); pos[i * 3 + 1] = r * Math.sin(ph) * Math.sin(th); pos[i * 3 + 2] = r * Math.cos(ph);
      phase[i] = Math.random() * 1000;
    }
    const fitSin = Math.sin(Math.atan(FILL * Math.tan(FOV / 2))), camZ = Z_NEAREST + (R_MAX + MARGIN) / fitSin;
    const rgb = (n) => [(n >> 16) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
    const o = { state: 'idle', last: 'idle', radius: 25, speed: 0.3, bright: 0.6, size: 0.4, lines: 0, eRate: 0,
      base: rgb(0x4ca8e8), sx: 0, sy: 0, sz: 0, energy: 0, z: 0, zv: 0, t0: performance.now(), electrons: [], lastE: 0 };
    const sx = new Float32Array(N), sy = new Float32Array(N), sd = new Float32Array(N);
    o.draw = (ctx, W, level) => {
      const t = (performance.now() - o.t0) / 1000, T = ORB_STATES[o.state], e = 0.02;
      o.radius += (T.radius - o.radius) * e; o.speed += (T.speed - o.speed) * e; o.bright += (T.bright - o.bright) * e;
      o.size += (T.size - o.size) * e; o.lines += (T.lines - o.lines) * e; o.eRate += (T.electrons - o.eRate) * e;
      if (o.state !== o.last) { o.energy = 1; o.last = o.state; }
      o.energy *= 0.985;
      if (o.energy > 0.05) { o.sx += o.energy * 0.012 * Math.sin(t * 1.7); o.sy += o.energy * 0.015; o.sz += o.energy * 0.008 * Math.cos(t * 1.3); }
      if (o.state === 'thinking') { o.sy += 0.012; o.sx += 0.012 * 0.4 * Math.sin(t * 0.7); }
      const bass = o.state === 'speaking' ? level || 0 : 0, mid = bass;
      let zT = Math.sin(t * 0.12) * 8;
      if (o.state === 'idle') zT = Math.sin(t * 0.12) * 2;
      else if (o.state === 'thinking') zT = Math.sin(t * 0.3) * 15 + Math.sin(t * 0.9) * 6;
      else if (o.state === 'speaking') zT = Math.sin(t * 0.15) * 6 - bass * 10;
      else if (o.state === 'compacting') zT = -20 + Math.sin(t * 0.08) * 3;
      o.zv += (zT - o.z) * 0.008; o.zv *= 0.94; o.z += o.zv;
      const maxR = Math.min(R_MAX, (camZ - o.z) * fitSin - MARGIN), cs = o.speed;
      for (let i = 0; i < N; i++) {
        const i3 = i * 3, x = pos[i3], y = pos[i3 + 1], z = pos[i3 + 2], px = phase[i];
        vel[i3] += Math.sin(t * 0.05 + px) * 0.001 * cs; vel[i3 + 1] += Math.cos(t * 0.06 + px * 1.3) * 0.001 * cs; vel[i3 + 2] += Math.sin(t * 0.055 + px * 0.7) * 0.001 * cs;
        vel[i3] += Math.sin(t * 0.02 + px * 2.1 + y * 0.1) * 0.0008 * cs; vel[i3 + 1] += Math.cos(t * 0.025 + px * 1.7 + z * 0.1) * 0.0008 * cs; vel[i3 + 2] += Math.sin(t * 0.022 + px * 0.9 + x * 0.1) * 0.0008 * cs;
        const d = Math.sqrt(x * x + y * y + z * z) || 0.01, pull = Math.max(0, d - o.radius) * 0.002 + 0.001 * cs;
        vel[i3] -= x / d * pull; vel[i3 + 1] -= y / d * pull; vel[i3 + 2] -= z / d * pull;
        if (bass > 0.05) { vel[i3] += x / d * bass * 0.02; vel[i3 + 1] += y / d * bass * 0.02; vel[i3 + 2] += z / d * bass * 0.02; }
        if (o.state === 'speaking' && mid > 0.1) { const pu = Math.sin(t * 8 + px); vel[i3] += x / d * mid * 0.012 * pu; vel[i3 + 1] += y / d * mid * 0.012 * pu; }
        vel[i3] *= 0.992; vel[i3 + 1] *= 0.992; vel[i3 + 2] *= 0.992;
        pos[i3] += vel[i3]; pos[i3 + 1] += vel[i3 + 1]; pos[i3 + 2] += vel[i3 + 2];
        const r = Math.hypot(pos[i3], pos[i3 + 1], pos[i3 + 2]);
        if (r > maxR) {
          const k = maxR / r; pos[i3] *= k; pos[i3 + 1] *= k; pos[i3 + 2] *= k;
          const out = (vel[i3] * pos[i3] + vel[i3 + 1] * pos[i3 + 1] + vel[i3 + 2] * pos[i3 + 2]) / maxR;
          if (out > 0) { vel[i3] -= out * pos[i3] / maxR; vel[i3 + 1] -= out * pos[i3 + 1] / maxR; vel[i3 + 2] -= out * pos[i3 + 2] / maxR; }
        }
      }
      const target = rgb(T.colour), lk = o.state === 'compacting' ? 0.03 : 0.015;
      for (let k = 0; k < 3; k++) o.base[k] += (target[k] - o.base[k]) * lk;
      // rotation (three.js Euler XYZ) and projection (sizeAttenuation: px = size * (H / 2) / depth)
      const [cx, sxn] = [Math.cos(o.sx), Math.sin(o.sx)], [cy, syn] = [Math.cos(o.sy), Math.sin(o.sy)], [cz, szn] = [Math.cos(o.sz), Math.sin(o.sz)];
      const f = (W / 2) / Math.tan(FOV / 2), half = W / 2;
      const proj = (x, y, z) => {
        let x1 = x * cz - y * szn, y1 = x * szn + y * cz, z1 = z;                 // Rz
        let x2 = x1 * cy + z1 * syn, z2 = -x1 * syn + z1 * cy, y2 = y1;           // Ry
        const y3 = y2 * cx - z2 * sxn, z3 = y2 * sxn + z2 * cx;                   // Rx
        const depth = camZ - (z3 + o.z);
        return [half + f * x2 / depth, half - f * y3 / depth, depth];
      };
      for (let i = 0; i < N; i++) { const p = proj(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]); sx[i] = p[0]; sy[i] = p[1]; sd[i] = p[2]; }
      ctx.clearRect(0, 0, W, W);
      ctx.globalCompositeOperation = 'lighter';
      const col = (a) => 'rgba(' + Math.round(o.base[0] * 255) + ',' + Math.round(o.base[1] * 255) + ',' + Math.round(o.base[2] * 255) + ',' + a + ')';
      // lines (orb.ts:644-668): every step-th particle, pairs nearer than 8 (x (1 + bass/2)), opacity lines x .12
      const conns = [];
      if (o.lines > 0.01) {
        const step = Math.max(1, Math.floor(N / 600)), md = 8 * (1 + bass * 0.5), md2 = md * md;
        // each segment is stroked on its own so overlapping lines add up, as WebGL's additive blending does
        ctx.strokeStyle = col(o.lines * 0.12); ctx.lineWidth = 1;
        for (let i = 0; i < N; i += step) for (let j = i + step; j < N; j += step) {
          const dx = pos[j * 3] - pos[i * 3], dy = pos[j * 3 + 1] - pos[i * 3 + 1], dz = pos[j * 3 + 2] - pos[i * 3 + 2];
          if (dx * dx + dy * dy + dz * dz < md2) { ctx.beginPath(); ctx.moveTo(sx[i], sy[i]); ctx.lineTo(sx[j], sy[j]); ctx.stroke(); if (conns.length < 500) conns.push([i, j]); }
        }
      }
      // particles: opacity bright (+ bass x .08), size (+ bass x .05)
      ctx.fillStyle = col(Math.min(1, o.bright + bass * 0.08));
      const ps = (o.size + bass * 0.05) * half;
      for (let i = 0; i < N; i++) { const s = Math.max(0.5, ps / sd[i]); ctx.fillRect(sx[i] - s / 2, sy[i] - s / 2, s, s); }
      // electrons (orb.ts:684-719): only while thinking; one a second, at most 3, 2 to 4 s along a connection
      if (conns.length && o.eRate > 0.005 && o.electrons.length < 3 && t - o.lastE > 1) {
        const c = conns[Math.floor(Math.random() * conns.length)];
        o.electrons.push({ a: c[0], b: c[1], t: 0, speed: 0.003 + Math.random() * 0.003 }); o.lastE = t;
      }
      ctx.fillStyle = '#fff';
      o.electrons = o.electrons.filter((el) => (el.t += el.speed) < 1);
      for (const el of o.electrons) {
        const p = [0, 1, 2].map((k) => pos[el.a * 3 + k] + (pos[el.b * 3 + k] - pos[el.a * 3 + k]) * el.t), q = proj(p[0], p[1], p[2]), s = 0.8 * half / q[2];
        ctx.beginPath(); ctx.arc(q[0], q[1], s / 2, 0, Math.PI * 2); ctx.fill();
      }
      // the core (orb.ts:390-412): radius 1.2, #d8f3ff, halo 2.2x at .25
      const c0 = proj(0, 0, 0), cr = 1.2 * f / c0[2];
      ctx.fillStyle = 'rgba(216,243,255,.25)'; ctx.beginPath(); ctx.arc(c0[0], c0[1], cr * 2.2, 0, Math.PI * 2); ctx.fill();
      ctx.globalCompositeOperation = 'source-over';
      ctx.fillStyle = '#d8f3ff'; ctx.beginPath(); ctx.arc(c0[0], c0[1], cr, 0, Math.PI * 2); ctx.fill();
    };
    return o;
  }

  function Orb(props) {
    const canvas = h('canvas', { 'aria-hidden': 'true' });
    const el = h('div', { class: 'dn-orb', role: 'img', 'aria-label': 'Denice' }, [canvas]);
    let last = '', particles = null, drawn = '';
    const c = make((c) => {
      if (c.props.size) { el.style.width = c.props.size + 'px'; el.style.height = c.props.size + 'px'; }
      if (c.props.state && !particles) particles = particleOrb();
      if (particles && c.props.state) particles.state = c.props.state;
      el.dataset.state = c.props.state || '';
      drawn = '';
    }, { size: 0, onRect: null, state: null, level: 0, draw: true }, props);
    const ctx = canvas.getContext('2d');
    function sphere(W) {
      const r = W / 2, cx = r;
      ctx.clearRect(0, 0, W, W);
      const g = ctx.createRadialGradient(cx - r * .35, cx - r * .35, r * .05, cx, cx, r);
      g.addColorStop(0, '#e4f5ff'); g.addColorStop(.45, '#73c8fa'); g.addColorStop(.85, '#2a6f9e'); g.addColorStop(1, '#173f5e');
      ctx.fillStyle = g; ctx.beginPath(); ctx.arc(cx, cx, r * .98, 0, Math.PI * 2); ctx.fill();
    }
    (function frame() {
      if (el.isConnected) {
        const r = el.getBoundingClientRect();
        const key = [r.left, r.top, r.width].map(Math.round).join(',');
        if (key !== last) { last = key; if (c.props.onRect) c.props.onRect({ x: r.left, y: r.top, size: r.width }); }
      }
      if (el.isConnected && c.props.draw) {
        const r = el.getBoundingClientRect(), d = devicePixelRatio || 1;
        // A state is drawn at least at JARVIS's main-orb resolution (36vh on a 900pt screen at 2x is about 640 pixels),
        // so its 1-pixel lines and dots add up as densely as they do there.
        const px = Math.round(r.width * d) && (c.props.state ? Math.max(640, Math.round(r.width * d)) : Math.round(r.width * d));
        if (px && canvas.width !== px) { canvas.width = px; canvas.height = px; drawn = ''; }
        if (px && c.props.state && r.bottom > 0 && r.top < innerHeight) particles.draw(ctx, px, typeof c.props.level === 'function' ? c.props.level() : c.props.level);
        else if (px && drawn !== 'sphere') { sphere(px); drawn = 'sphere'; }
      }
      requestAnimationFrame(frame);
    })();
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── Transcript ───────────────────────────
  /** Transcript: the conversation, newest at the bottom, scrolled so the newest words show.
   *  props: turns [{ id, who: 'denice'|'user'|'echo'|'status', text, final: bool, field?: string (echo: the field's name) }]
   *         ('echo' = one greyed line naming the field dictated words went into; 'status' = a transient greyed line, not kept),
   *         spoken { turn: id, word: index } | null  (the word Denice is saying now),
   *         highlight 'glow'(JARVIS)|'background'|'underline', lines 4|2|1, align 'start'|'center',
   *         faded bool (option D2-c), speakerMuted bool (announce Denice's turns only when her voice is off).
   *  A11y: role=log (navigable, not live) + one polite status announcer for final user turns and echoes;
   *        interim text is never announced. */
  function Transcript(props) {
    const panel = Panel({ emphasis: 'soft' });
    const scroll = h('div', { class: 'dn-transcript-scroll', role: 'log', 'aria-live': 'off', 'aria-label': 'Conversation', tabindex: '0' });
    const live = h('div', { class: 'dn-visually-hidden', role: 'status', 'aria-live': 'polite' });
    panel.el.classList.add('dn-transcript'); panel.el.append(scroll, live);
    const announced = new Set();
    const c = make((c) => {
      const p = c.props, el = panel.el;
      el.dataset.highlight = p.highlight; el.dataset.lines = String(p.lines); el.dataset.align = p.align;
      el.classList.toggle('is-faded', !!p.faded);
      scroll.innerHTML = p.turns.map((t) => {
        const name = t.who === 'denice' ? 'Denice: ' : t.who === 'user' ? 'You: ' : '';
        const hidden = '<span class="dn-visually-hidden">' + name + '</span>';
        if (t.who === 'status') {
          return '<p class="dn-turn" data-who="echo" aria-hidden="true"><span class="dn-echo-mark">' + Icons.listening() + '</span>' + esc(t.text) + '</p>';
        }
        if (t.who === 'echo') {
          return '<p class="dn-turn" data-who="echo" title="' + esc('Dictated into ' + t.field + ': ' + t.text) + '"><span class="dn-echo-mark">' +
            Icons.listening() + '</span>Into ' + esc(t.field) + ': “' + esc(t.text) + '”</p>';
        }
        if (t.who === 'denice' && p.spoken && p.spoken.turn === t.id) {
          const words = t.text.split(/\s+/).filter(Boolean);
          return '<p class="dn-turn" data-who="denice">' + hidden + words.map((w, j) =>
            '<span class="dn-word' + (j === p.spoken.word ? ' is-now' : j === p.spoken.word - 1 ? ' is-fading' : '') + '">' + esc(w) + '</span>').join(' ') + '</p>';
        }
        return '<p class="dn-turn" data-who="' + t.who + '" data-final="' + (t.final !== false) + '"' +
          (t.final === false ? ' aria-hidden="true"' : '') + '>' + hidden + esc(t.text) + '</p>';
      }).join('');
      // Newest words in view (JARVIS). In a 1- or 2-line transcript the line holding the spoken word is kept in view.
      const now = scroll.querySelector('.dn-word.is-now');
      const lh = token('--dn-line-transcript');
      scroll.scrollTop = now && p.lines < 4 ? Math.max(0, now.offsetTop - (p.lines - 1) * lh) : scroll.scrollHeight;
      for (const t of p.turns) {
        if (t.who === 'status') continue;
        const key = t.id + ':' + t.who;
        if (t.final === false || announced.has(key)) continue;
        if (t.who === 'denice' && !p.speakerMuted) continue;
        announced.add(key);
        live.textContent = t.who === 'echo' ? 'Dictated into ' + t.field + ': ' + t.text : (t.who === 'user' ? 'You said: ' : 'Denice: ') + t.text;
      }
    }, { turns: [], spoken: null, highlight: 'glow', lines: 4, align: 'start', faded: false, speakerMuted: false }, props);
    c.el = panel.el; c.set({});
    return c;
  }

  // ─────────────────────────── VoiceControls ───────────────────────────
  /** VoiceControls: JARVIS MicControl. Order: health dot slot, level meter, mute, all audio (headset), speaker.
   *  The health dot's slot is always reserved (10pt), shown or not, so nothing in the row shifts when the dot comes and
   *  goes. Tim (2026-12-03): "BUT the space for the "error" must be reserved when not displayed.  WE do not want a jerky
   *  screen from it coming on and off."
   *  props: level 0..1 (RMS), hearing 'listening'|'starting'|'not-listening'|'muted'|'off',
   *         saying 'silent'|'speaking'|'stopped'|'muted', health null | { text, bad },
   *         onMute, onAllAudio, onSpeaker, onHealth. */
  function VoiceControls(props) {
    const SEG = 16, FAINT = 3, FLOOR = -50, CEIL = -12;
    const zone = (i) => i < FAINT ? 'faint' : (i + 1) / SEG > .85 ? 'high' : (i + 1) / SEG > .6 ? 'mid' : 'low';
    const slot = h('span', { class: 'dn-health-slot' });
    const meter = h('div', { class: 'dn-meter', title: 'Microphone level', role: 'meter', 'aria-label': 'Microphone level', 'aria-valuemin': '0', 'aria-valuemax': '16' });
    for (let i = 0; i < SEG; i++) meter.append(h('span', { class: 'dn-meter-seg', 'data-zone': zone(i) }));
    const word = h('span', { class: 'dn-meter-word' });
    const state = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const mute = IconButton({ size: 'small', label: 'Mute', pressed: false, onClick: () => c.props.onMute && c.props.onMute() });
    const all = IconButton({ size: 'small', label: 'All audio off', pressed: false, onClick: () => c.props.onAllAudio && c.props.onAllAudio() });
    const speaker = IconButton({ size: 'small', label: 'Mute Denice’s voice', pressed: false, onClick: () => c.props.onSpeaker && c.props.onSpeaker() });
    const el = h('div', { class: 'dn-voice', role: 'group', 'aria-label': 'Voice' }, [slot, meter, word, mute, all, speaker, state]);
    const c = make((c) => {
      const p = c.props;
      const db = 20 * Math.log10(Math.max(p.level, 1e-6)), lit = Math.round(Math.min(1, Math.max(0, (db - FLOOR) / (CEIL - FLOOR))) * SEG);
      [...meter.children].forEach((s, i) => s.classList.toggle('is-on', i < lit));
      meter.setAttribute('aria-valuenow', String(lit));
      const silenced = p.hearing === 'muted' ? 'Muted' : p.hearing === 'off' ? 'Mic off' : '';
      meter.hidden = !!silenced; word.hidden = !silenced; word.textContent = silenced;
      const allOff = p.hearing === 'off' && p.saying === 'muted';
      mute.set({ icon: Icons.mic(p.hearing === 'muted'), pressed: p.hearing === 'muted', look: p.hearing === 'muted' ? 'alert' : 'normal' });
      all.set({ icon: Icons.headset(p.hearing, p.saying, allOff), pressed: p.hearing === 'off', label: p.hearing === 'off' ? 'All audio on' : 'All audio off',
        look: p.hearing === 'muted' || p.hearing === 'off' || p.saying === 'muted' ? 'alert' : 'quiet' });
      speaker.set({ icon: Icons.speaker(p.saying), pressed: p.saying === 'muted', label: p.saying === 'muted' ? 'Unmute Denice’s voice' : 'Mute Denice’s voice',
        look: p.saying === 'muted' ? 'alert' : p.saying === 'speaking' ? 'active' : 'quiet' });
      slot.innerHTML = '';
      if (p.health) {
        const dot = h('button', { type: 'button', class: 'dn-health-dot', 'data-bad': String(!!p.health.bad), title: p.health.text, 'aria-label': p.health.text,
          onclick: () => p.onHealth && p.onHealth() });
        slot.append(dot);
      }
      state.textContent = { listening: 'Listening', starting: 'Starting to listen', 'not-listening': 'Not listening', muted: 'Muted', off: 'Microphone off' }[p.hearing];
    }, { level: 0, hearing: 'listening', saying: 'silent', health: null, onMute: null, onAllAudio: null, onSpeaker: null, onHealth: null }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── SpeechRegion (the decided speech control) ───────────────────────────

  // ── Proposed icons ──
  const PIcons = {
    // JARVIS CentreArea.tsx, the Conversation view's tab icon
    conversation: () => svg('<path d="M4 5h16v10H9l-5 4z"/><line x1="8" y1="9" x2="16" y2="9"/><line x1="8" y1="12" x2="13" y2="12"/>'),
    stop: () => svg('<rect x="6" y="6" width="12" height="12" rx="2" fill="currentColor" stroke="none"/>'),
    // Choices page: a window with a panel sliding in from the right (Show the display)
    showDisplay: () => svg('<rect x="3" y="4" width="18" height="16" rx="2"/><line x1="14" y1="4" x2="14" y2="20"/><path d="M11 9l-3 3 3 3"/>'),
    // Choices page: three columns (the six layouts)
    layouts: () => svg('<rect x="3" y="4" width="18" height="16" rx="2"/><line x1="9" y1="4" x2="9" y2="20"/><line x1="15" y1="4" x2="15" y2="20"/>'),
    // Choices page: the mirror of Move away (bring the display back in from the right)
    bringBack: () => svg('<path d="M15 6l-6 6 6 6"/>'),
  };

  // ── Proposed: the ONE state table. Every mode passes the same input; no mode decides what a state shows. ──
  // input: { activity: 'idle'|'hearing'|'thinking'|'speaking'|'overlap'|'dictating', mic: 'listening'|'muted'|'off',
  //          voiceOut: 'on'|'muted', field (dictation target name), error {text, bad}|null,
  //          stopped (overlap only: her audio has stopped) }
  const CHIP = {
    idle: { light: 'rest', text: () => 'Listening' },
    hearing: { light: 'hearing', text: () => 'Hearing you' },
    thinking: { light: 'thinking', text: () => 'Thinking', announce: true },
    speaking: { light: 'speaking', text: () => 'Speaking' },
    overlap: { light: 'overlap', text: () => 'Speaking · hearing you' },
    dictating: { light: 'dictating', text: (i) => 'Dictating into ' + i.field },
  };
  /** The orb state each written state shows (SPEC.md section 4.1): every written state is a sub-state of one orb state.
   *  Tim: "The orb on recognizes "listening" state ... regardless of the reason" (dictating is a sub-state of listening).
   *  Errors have no orb state yet (open): the orb stays the plain sphere. Mute and mic off change nothing (jarvis.ts:89-90).
   *  The user interrupting (overlap) is speaking until her audio stops, then listening (decided by Tim, 2026-12-03). */
  const ORB = { idle: 'listening', hearing: 'listening', dictating: 'listening', thinking: 'thinking', speaking: 'speaking', overlap: 'speaking' };
  const orbOf = (i) => i.activity === 'overlap' && i.stopped ? 'listening' : ORB[i.activity];
  function speechView(i) {
    const micOpen = i.mic === 'listening';
    let chip = null;
    if (i.error) chip = { light: 'error', text: i.error.text, announce: true };
    else if (i.activity === 'idle' || i.activity === 'hearing' || i.activity === 'dictating') {
      if (micOpen) { const c = CHIP[i.activity]; chip = { light: c.light, text: c.text(i) }; }   // mic shut: the meter's word says it
    } else { const c = CHIP[i.activity]; chip = { light: c.light, text: c.text(i), announce: !!c.announce }; }
    const speaking = i.activity === 'speaking' || i.activity === 'overlap';
    return {
      chip,
      orb: i.error ? null : orbOf(i),
      stop: speaking,   // Stop shows only while she is speaking (JARVIS StopControl: absent otherwise)
      voice: {
        hearing: i.mic === 'muted' ? 'muted' : i.mic === 'off' ? 'off' : 'listening',
        saying: i.voiceOut === 'muted' ? 'muted' : i.activity === 'overlap' && i.stopped ? 'stopped' : speaking ? 'speaking' : 'silent',
        health: i.error ? { text: i.error.text, bad: !!i.error.bad } : null,
      },
    };
  }

  // ── Proposed: StatusChip ──
  /** StatusChip: one short line naming what Denice is doing. props: chip {light, text, announce} | null.
   *  Visual only (aria-hidden); a separate polite status announces Thinking and errors once each (not Listening /
   *  Hearing / Speaking: the user is doing or hearing those already). */
  function StatusChip(props) {
    const light = h('span', { class: 'dn-p-light', 'aria-hidden': 'true', html: '<i></i><i></i><i></i>' });
    const text = h('span', { class: 'dn-p-chip-text' });
    const el = h('span', { class: 'dn-p-chip', 'aria-hidden': 'true' }, [light, text]);
    const say = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const c = { props: Object.assign({ chip: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const k = c.props.chip;
      el.hidden = !k;
      if (k) { el.dataset.light = k.light; text.textContent = k.text; el.title = k.text; }
      const next = k && k.announce ? k.text : '';
      if (say.textContent !== next) say.textContent = next;
      return c;
    };
    c.el = el; c.status = say; c.set({});
    return c;
  }

  // ── Proposed Transcript props look / density / labels: DESIGN PAGES ONLY simulation ──
  const timeText = (ms) => new Date(ms).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });   // local, 12-hour
  const sideOf = (t) => (t.who === 'denice' || t.who === 'user' ? t.who : 'note');
  /** DESIGN PAGES ONLY. components.js Transcript has no `look` prop yet, so after each Transcript.set the page marks
   *  the rendered turns the way the proposed Transcript render would: data-look and data-density on the panel,
   *  data-run (solo | first | mid | last) on each turn, and one label/time line before the first turn of each run
   *  when labels is on. Turns map 1:1 onto the rendered <p class="dn-turn"> in order. In the app this is
   *  Transcript's own render (one owner); nothing else touches the log. */
  function applyLook(transcript, turns, o) {
    const panel = transcript.el, sc = panel.querySelector('.dn-transcript-scroll');
    panel.dataset.look = o.look; panel.dataset.density = o.density;
    sc.querySelectorAll('.dn-p-meta, .dn-p-thinking').forEach((n) => n.remove());
    const ps = [...sc.children].filter((n) => n.classList.contains('dn-turn'));
    // Proposed groupGap (ms, 0 = by speaker only): a new run also starts when this long passed since the last turn.
    const joins = (a, b) => a && b && sideOf(a) === sideOf(b) && sideOf(a) !== 'note' &&
      !(o.groupGap && a.at && b.at && b.at - a.at >= o.groupGap);
    ps.forEach((p, i) => {
      const t = turns[i]; if (!t) return;
      const s = sideOf(t), prev = turns[i - 1], next = turns[i + 1];
      const joinPrev = joins(prev, t), joinNext = joins(t, next);
      p.dataset.run = joinPrev ? (joinNext ? 'mid' : 'last') : (joinNext ? 'first' : 'solo');
      if (o.look !== 'lines' && o.labels && s !== 'note' && !joinPrev) {
        // integrated (decided): the name and time sit IN the bubble's top border instead of on a line above it.
        const meta = h(o.integrated ? 'span' : 'div', { class: 'dn-p-meta' + (o.integrated ? ' dn-p-meta-in' : ''), 'data-who': s, 'aria-hidden': 'true' },
          [h('span', { text: s === 'denice' ? 'Denice' : 'You' })].concat(t.at ? [h('time', { text: timeText(t.at) })] : []));
        if (o.integrated) p.prepend(meta); else p.before(meta);
      }
    });
    if (o.actions) recordActions(ps, turns, o);
    // Proposed thinking prop: a three-dot bubble on Denice's side while she composes (not something said: aria-hidden).
    if (o.thinking && o.look !== 'lines') {
      sc.append(h('p', { class: 'dn-turn dn-p-thinking', 'data-who': 'denice', 'data-run': 'solo', 'aria-hidden': 'true', html: '<i></i><i></i><i></i>' }));
    }
    follow(sc);
  }
  // ── Proposed: recorded actions (Choices 2). Everything Denice does is a turn in the one conversation (who 'action'),
  //    so it is recorded even when it is shown small. `actions` picks how the record looks:
  //    'each'   every action is its own light-grey line; it expands to its detail;
  //    'task'   one grey summary line per task (the actions in a row with the same `task`); it expands to the steps;
  //    'border' the actions fold into the bottom border of the bubble they belong to: the turn named by the first
  //             action's `attach` (a turn id), else the Denice bubble before them; a host with no words of its own
  //             (text '') is a slim record bubble that holds only the pill;
  //    'gutter' only a thin grey mark at the log's left edge, one dot per action; it expands to the steps.
  //    expanded: drawn open. A failed action (error) is red in every look. ──
  const CHEVRON = '<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M9 6l6 6-6 6"/></svg>';
  /** Expander: a head that opens and closes a body (aria-expanded). One part for every expandable record. */
  function Expander(head, body, open, cls) {
    const btn = h('button', { type: 'button', class: 'dn-p-x-head', 'aria-expanded': String(!!open), html: CHEVRON }, head);
    const el = h('span', { class: 'dn-p-x' + (cls ? ' ' + cls : ''), 'data-open': String(!!open) }, [btn, h('span', { class: 'dn-p-x-body' }, body)]);
    btn.addEventListener('click', () => { const o = el.dataset.open !== 'true'; el.dataset.open = String(o); btn.setAttribute('aria-expanded', String(o)); });
    return el;
  }
  const stepLine = (t) => h('span', { class: 'dn-p-step' + (t.error ? ' is-error' : '') }, [h('span', { text: t.text }), h('span', { class: 'dn-p-step-detail', text: t.detail || '' })]);
  const countText = (g) => { const bad = g.filter((t) => t.error).length; return [h('span', { text: g.length + (g.length === 1 ? ' step' : ' steps') })].concat(bad ? [h('span', { class: 'is-error', text: bad + ' error' })] : []); };
  function recordActions(ps, turns, o) {
    // groups: runs of action turns in a row (same task)
    const groups = [];
    ps.forEach((p, i) => {
      const t = turns[i]; if (!t || t.who !== 'action') return;
      const last = groups[groups.length - 1];
      if (last && last.end === i - 1 && last.turns[0].task === t.task) { last.ps.push(p); last.turns.push(t); last.end = i; }
      else groups.push({ start: i, end: i, ps: [p], turns: [t] });
    });
    groups.forEach((g) => {
      const first = g.ps[0];
      const clear = (keep) => g.ps.forEach((p) => { if (p !== keep) p.remove(); });
      if (o.actions === 'each') {
        g.ps.forEach((p, k) => { const t = g.turns[k]; p.dataset.rec = 'line'; p.classList.toggle('is-error', !!t.error);
          p.replaceChildren(Expander([h('span', { text: t.text })], [h('span', { class: 'dn-p-step-detail', text: t.detail || '' })], o.expanded)); });
      } else if (o.actions === 'task') {
        first.dataset.rec = 'line'; first.classList.toggle('is-error', g.turns.some((t) => t.error));
        first.replaceChildren(Expander([h('span', { text: g.turns[0].task || g.turns[0].text })].concat(countText(g.turns)), g.turns.map(stepLine), o.expanded));
        clear(first);
      } else if (o.actions === 'border') {
        let k = g.turns[0].attach != null ? turns.findIndex((t) => t.id === g.turns[0].attach) : g.start - 1;
        if (g.turns[0].attach == null) {
          while (k >= 0 && turns[k].who !== 'denice') k--;
          if (k < 0) { k = g.end + 1; while (k < turns.length && turns[k].who !== 'denice') k++; }
        }
        const host = ps[k];
        if (host) { host.classList.add('has-rec'); host.classList.toggle('is-rec-only', !turns[k].text); // one action: the pill names it and opens to its detail; several: the pill counts them and opens to the steps
          const one = g.turns.length === 1 ? g.turns[0] : null;
          host.append(Expander(one ? [h('span', { class: one.error ? 'is-error' : '', text: one.text })] : countText(g.turns),
            one ? [h('span', { class: 'dn-p-step-detail', text: one.detail || '' })] : g.turns.map(stepLine), o.expanded, 'dn-p-x-border')); }
        clear(null);
      } else if (o.actions === 'gutter') {
        first.dataset.rec = 'gutter';
        const dots = h('span', { class: 'dn-p-dots' }, g.turns.map((t) => h('i', { class: t.error ? 'is-error' : '' })));
        first.replaceChildren(Expander([dots], g.turns.map(stepLine), o.expanded, 'dn-p-x-gutter'));
        clear(first);
      }
    });
  }

  /** The follow rule (CONVERSATION.md 2.5) as the storyboards need it: newest at the bottom; while Denice speaks the
   *  lit word is kept in view, at least 8pt below the top (JARVIS MessageList READ_TOP = 8). */
  function follow(sc) {
    sc.scrollTop = sc.scrollHeight;
    const now = sc.querySelector('.dn-word.is-now');
    if (!now) return;
    const top = now.getBoundingClientRect().top - sc.getBoundingClientRect().top + sc.scrollTop;
    if (top < sc.scrollTop + 8) sc.scrollTop = Math.max(0, top - 8);
  }

  // ── The decided SpeechRegion (closed: the 124pt live window with the voice row on its bottom border, 136pt) ──
  /** SpeechRegion. props: transcript (Transcript props), view (speechView output), open bool (the full
   *  conversation is in the display), look 'bubbles'|'lines'|'sides', messageInput bool (decided: a box in the open conversation;
   *  shown only while open), input (TextField props), following bool (false = the user scrolled back: "Jump to
   *  latest" shows), onToggle, onStop, onJump.
   *  Parts, in DOM (= focus) order: conversation part [chip, Transcript, Jump, message input] | voice row
   *  [Conversation toggle, Stop, VoiceControls]. r.convo is the conversation part: ONE element that LayoutShell moves
   *  into the display while open and back when closed (placeConversation). */
  /*  Choices-page props (proposed): messageInput false | true (open only) | 'always' (also closed: the region grows by
   *  the field and its gap, 36 + 8 = 44), names 'never' | 'open' | 'always' (the name and time line), box (closed
   *  transcript box height, px, the frame's outer height; default the 96 token), squeeze (the meter narrows so the row fits 256), loadEarlier
   *  (a "Load earlier" pill at the top of the open log), thinking (three-dot bubble), groupGap (ms; 0 = by speaker),
   *  toggleDisabled (null, or the reason the conversation button is greyed: it becomes the button's label). */
  function SpeechRegion(props) {
    const p = Object.assign({ transcript: {}, view: speechView({ activity: 'idle', mic: 'listening', voiceOut: 'on' }), open: false,
      look: 'bubbles', messageInput: false, input: {}, following: true, onToggle: null, onStop: null, onJump: null,
      names: 'open', box: 0, squeeze: false, loadEarlier: false, thinking: false, groupGap: 0, onEarlier: null, toggleDisabled: null,
      integrated: false, actions: null, expanded: false }, props);
    const transcript = Transcript(p.transcript);
    const chip = StatusChip({});
    // Jump and Load earlier are the one pill look (dn-p-jump); only their place differs.
    const jump = h('button', { type: 'button', class: 'dn-p-jump', text: 'Jump to latest ↓', onclick: () => p.onJump && p.onJump() });
    const earlier = h('button', { type: 'button', class: 'dn-p-jump dn-p-earlier', text: 'Load earlier', onclick: () => p.onEarlier && p.onEarlier() });
    const twrap = h('div', { class: 'dn-p-twrap' }, [chip, transcript, jump, earlier]);
    const input = TextField(Object.assign({ variant: 'standard', label: 'Message Denice', placeholder: 'Type a message' }, p.input));
    input.el.classList.add('dn-p-input');
    const convo = h('div', { class: 'dn-p-convo' }, [twrap, input]);
    const toggle = IconButton({ size: 'small', icon: PIcons.conversation(), pressed: false, onClick: () => p.onToggle && p.onToggle() });
    const stop = IconButton({ size: 'small', icon: PIcons.stop(), label: 'Stop speaking', onClick: () => p.onStop && p.onStop() });
    const voice = VoiceControls({});
    const row = h('div', { class: 'dn-p-row' }, [toggle, stop, voice]);
    const el = h('section', { class: 'dn-speech dn-p-speech', 'aria-label': 'Speech' }, [convo, row, chip.status]);
    const id = 'dn-p-log-' + Math.random().toString(36).slice(2, 8);
    transcript.el.querySelector('.dn-transcript-scroll').id = id;
    toggle.el.setAttribute('aria-controls', id);   // proposed IconButton prop `controls`
    const r = { el, convo, transcript, chip, input, toggle, stop, voice, props: p };
    r.set = (np) => {
      Object.assign(p, np);
      el.dataset.open = String(!!p.open); convo.dataset.open = String(!!p.open);
      if (p.box) el.style.setProperty('--dn-p-closed-box', p.box + 'px'); else el.style.removeProperty('--dn-p-closed-box');
      row.dataset.squeeze = String(!!p.squeeze);
      // integrated (decided): the voice row sits IN the conversation's bottom border, always (open and closed).
      twrap.dataset.integrated = String(!!p.integrated);
      if (p.integrated && row.parentNode !== twrap) twrap.append(row);
      if (!p.integrated && row.parentNode !== el) el.insertBefore(row, chip.status);
      transcript.set(Object.assign({}, p.transcript, { speakerMuted: p.view.voice.saying === 'muted' }));
      applyLook(transcript, transcript.props.turns, { look: p.look, density: p.open ? 'comfortable' : 'compact',
        labels: p.names === 'always' || (p.names === 'open' && !!p.open), groupGap: p.groupGap, thinking: !!p.thinking,
        integrated: !!p.integrated, actions: p.actions, expanded: !!p.expanded });
      chip.set({ chip: p.view.chip });
      voice.set(p.view.voice);
      stop.el.hidden = !p.view.stop;
      toggle.set({ pressed: !!p.open, label: p.open ? 'Hide the conversation' : 'Show the conversation', disabled: !!p.toggleDisabled });
      if (p.toggleDisabled) toggle.set({ label: p.toggleDisabled });
      input.el.hidden = !((p.open && p.messageInput) || p.messageInput === 'always');
      input.set(p.input);
      jump.hidden = !!p.following;
      earlier.hidden = !(p.open && p.loadEarlier);
      return r;
    };
    r.set({});
    return r;
  }

  // ─────────────────────────── SecurityIndicator / ProgressLine ───────────────────────────
  /** SecurityIndicator: props secure bool. Green lock (https) or red warning (http); named for screen readers. */
  function SecurityIndicator(props) {
    const el = h('span', { class: 'dn-security', role: 'img' });
    const c = make((c) => {
      el.dataset.secure = String(!!c.props.secure);
      el.setAttribute('aria-label', c.props.secure ? 'Secure connection' : 'Not secure');
      el.title = el.getAttribute('aria-label');
      el.innerHTML = c.props.secure ? Icons.lock() : Icons.warning();
    }, { secure: true }, props);
    c.el = el; c.set({});
    return c;
  }
  /** ProgressLine: props loading bool, progress 0..1. Grows while loading; at the end fills, then clears after 520 ms. */
  function ProgressLine(props) {
    const el = h('div', { class: 'dn-progress', 'aria-hidden': 'true' });
    let was = false, timer = 0;
    const c = make((c) => {
      const p = c.props;
      if (p.loading && !was) { clearTimeout(timer); el.style.transition = 'none'; el.style.width = '0'; el.getBoundingClientRect(); el.style.transition = ''; }
      if (p.loading) el.style.width = Math.max(8, Math.round(p.progress * 100)) + '%';
      else if (was) { el.style.width = '100%'; clearTimeout(timer); timer = setTimeout(() => { el.style.width = '0'; }, 520); }
      was = p.loading;
    }, { loading: false, progress: 0 }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── TextField ───────────────────────────
  /** TextField: the ONE text input every Denice text control uses.
   *  props: label (required, aria-label), value, placeholder, variant 'standard' (Denice chrome) | 'address' (browser chrome),
   *         leading (a component placed before the text: the address bar's SecurityIndicator),
   *         dictation 'idle'|'listening' , interim (words not yet final, drawn inline after the text in the one interim look),
   *         selectOnFocus, onSubmit(value), onInput(value), onFocus, onBlur.
   *  Dictation: while listening the field shows the listening mark (mic at the trailing end, accent ring) and announces
   *  "Dictating" once; interim words show muted with a dotted underline; on final they become ordinary text (value). */
  function TextField(props) {
    const input = h('input', { type: 'text', spellcheck: 'false', autocomplete: 'off' });
    const mirror = h('div', { class: 'dn-field-mirror', 'aria-hidden': 'true' });
    const box = h('div', { class: 'dn-field-box' }, [input, mirror]);
    const listen = h('span', { class: 'dn-field-listen', html: Icons.listening(), title: 'Dictating', 'aria-hidden': 'true' });
    const status = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const form = h('form', { class: 'dn-field', novalidate: true }, [box, listen, status]);
    let lead = null;
    const c = make((c) => {
      const p = c.props;
      form.dataset.variant = p.variant;
      input.setAttribute('aria-label', p.label);
      input.placeholder = p.placeholder || '';
      if (document.activeElement !== input || p.dictation === 'listening') input.value = p.value;
      if (p.leading && p.leading !== lead) { if (lead) (lead.el || lead).remove(); lead = p.leading; form.prepend(lead.el || lead); }
      const listening = p.dictation === 'listening';
      form.classList.toggle('is-listening', listening);
      const was = status.textContent;
      status.textContent = listening ? 'Dictating into ' + p.label : '';
      if (was && !listening) status.textContent = '';
      form.classList.toggle('has-interim', !!p.interim);
      mirror.innerHTML = esc(p.value) + (p.interim ? (p.value && !/\s$/.test(p.value) ? ' ' : '') + '<span class="dn-interim">' + esc(p.interim) + '</span>' : '');
      mirror.scrollLeft = mirror.scrollWidth;
    }, { label: '', value: '', placeholder: '', variant: 'standard', leading: null, dictation: 'idle', interim: '', selectOnFocus: false,
      onSubmit: null, onInput: null, onFocus: null, onBlur: null }, props);
    input.addEventListener('focus', () => { if (c.props.selectOnFocus) input.select(); if (c.props.onFocus) c.props.onFocus(); });
    input.addEventListener('blur', () => { if (c.props.onBlur) c.props.onBlur(); });
    input.addEventListener('input', () => { c.props.value = input.value; if (c.props.onInput) c.props.onInput(input.value); });
    form.addEventListener('submit', (e) => { e.preventDefault(); if (c.props.onSubmit) c.props.onSubmit(input.value.trim()); });
    c.el = form; c.input = input; c.set({});
    return c;
  }

  // ─────────────────────────── BrowserDisplay ───────────────────────────
  /** BrowserDisplay: the approved display. Panel(strong) > browser box > toolbar [IconButton back, forward, reload |
   *  TextField(address, leading SecurityIndicator) | IconButton move away] + ProgressLine + view slot.
   *  props: content 'browser' | 'empty' (the empty display Diagnostics opens), url (the shown page: decides the security
   *         indicator), draft (text being typed or dictated into the address bar, not yet submitted; null = show url),
   *         canGoBack, canGoForward,
   *         loading, progress, away (moved out past the window's right edge), awayDistance (px, from LayoutShell),
   *         pageTheme 'system'|'light'|'dark', dictation, interim (address-bar dictation),
   *         onBack, onForward, onReload, onNavigate(url), onMoveAway, onViewRect(rect) (the host draws the tab there).
   *  Parts: .view (the slot the host draws the active tab into), .empty (the slot the Diagnostics view goes in while
   *  content is 'empty'; proposed, diagnostics.html), .address (TextField). */
  function BrowserDisplay(props) {
    const frame = Panel({ emphasis: 'strong', label: 'Display' });
    frame.el.classList.add('dn-display');
    const call = (name) => (e) => { const f = c.props[name]; if (f) f(e); };
    const back = IconButton({ size: 'toolbar', tone: 'plain', label: 'Back', icon: Icons.back(), onClick: call('onBack') });
    const fwd = IconButton({ size: 'toolbar', tone: 'plain', label: 'Forward', icon: Icons.forward(), onClick: call('onForward') });
    const reload = IconButton({ size: 'toolbar', tone: 'plain', label: 'Reload', icon: Icons.reload(), onClick: call('onReload') });
    const hide = IconButton({ size: 'toolbar', tone: 'plain', label: 'Move the display away', icon: Icons.moveAway(), onClick: call('onMoveAway') });
    const security = SecurityIndicator({});
    const address = TextField({ variant: 'address', label: 'Address', leading: security, selectOnFocus: true,
      onSubmit: (v) => { if (!v) return; if (!/^https?:\/\//.test(v)) v = 'https://' + v; address.input.blur(); if (c.props.onNavigate) c.props.onNavigate(v); } });
    const progress = ProgressLine({});
    const view = h('div', { class: 'dn-display-view' }, [progress]);
    const toolbar = h('div', { class: 'dn-toolbar', role: 'toolbar', 'aria-label': 'Browser' }, [back, fwd, reload, address, hide]);
    const browser = h('div', { class: 'dn-browser' }, [toolbar, view]);
    const empty = h('div', { class: 'dn-display-empty' });
    let lastRect = '';
    const c = make((c) => {
      const p = c.props;
      frame.el.classList.toggle('is-away', !!p.away);
      frame.el.style.setProperty('--dn-away-x', p.awayDistance ? p.awayDistance + 'px' : '130%');
      frame.el.setAttribute('aria-hidden', p.away ? 'true' : 'false');
      if ('inert' in frame.el) frame.el.inert = !!p.away;
      const want = p.content === 'empty' ? empty : browser;
      if (frame.el.firstChild !== want) { frame.el.innerHTML = ''; frame.el.append(want); }
      browser.dataset.pageTheme = p.pageTheme;
      back.set({ disabled: !p.canGoBack }); fwd.set({ disabled: !p.canGoForward });
      security.set({ secure: (p.url || '').startsWith('https:') });
      address.set({ value: p.draft !== null ? p.draft : (p.url || ''), dictation: p.dictation, interim: p.interim });
      progress.set({ loading: p.loading, progress: p.progress });
    }, { content: 'browser', url: '', draft: null, canGoBack: false, canGoForward: false, loading: false, progress: 0, away: false, awayDistance: 0,
      pageTheme: 'system', dictation: 'idle', interim: '', onBack: null, onForward: null, onReload: null, onNavigate: null, onMoveAway: null, onViewRect: null }, props);
    (function report() {
      if (c.props.onViewRect && view.isConnected) {
        const r = view.getBoundingClientRect(), k = [r.left, r.top, r.width, r.height].map(Math.round).join(',');
        if (k !== lastRect) { lastRect = k; c.props.onViewRect({ x: r.left, y: r.top, width: r.width, height: r.height }); }
      }
      requestAnimationFrame(report);
    })();
    c.el = frame.el; c.view = view; c.empty = empty; c.address = address; c.parts = { back, fwd, reload, hide, security, progress };
    c.set({});
    return c;
  }

  // ─────────────────────────── LayoutShell ───────────────────────────
  /** LayoutShell.mount(host, props): builds the one window. Each component is created ONCE and moved between modes,
   *  never copied. props: mode, width, height, display (BrowserDisplay props), speech (SpeechRegion props),
   *  displayOpen bool (false = the display is moved away), labels bool, onDiagnostics.
   *  Made once at mount: speech false = the window has no speech region (compute's speech option; parts.speech is null);
   *  hostDrawn true = the host draws the scene and the orb under the page (the app): no scene stand-in, the Orb draws
   *  nothing and the shell is transparent.
   *  Returns { el, set(props), geometry, parts: { orb, speech, diagnostics, display, rightBar } }. */
  function mountShell(host, props) {
    const p = Object.assign({ mode: 'none', width: 1280, height: 800, display: {}, speech: {}, labels: false, onDiagnostics: null, hostDrawn: false }, props);
    const hasSpeech = p.speech !== false;
    const el = h('div', { class: 'dn-shell dn-theme' + (p.hostDrawn ? ' is-host-drawn' : '') });
    const scene = p.hostDrawn ? null : h('canvas', { class: 'dn-shell-scene', 'aria-hidden': 'true' });
    const orb = Orb({ draw: !p.hostDrawn });
    const speech = hasSpeech ? SpeechRegion(p.speech) : null;
    const diagnostics = IconButton({ size: 'control', label: 'Diagnostics', icon: Icons.diagnostics(), pressed: false,
      onClick: () => { diagnostics.set({ pressed: !diagnostics.props.pressed }); if (shell.props.onDiagnostics) shell.props.onDiagnostics(diagnostics.props.pressed); } });
    const display = BrowserDisplay(p.display);
    const rightBar = Panel({ emphasis: 'soft', label: 'Right bar' });
    rightBar.el.append(h('div', { class: 'dn-rightbar-note', text: 'Right bar. Empty in the app; what goes in each pane: SPEC.md section 10.' }));
    const wrap = (name, comp) => h('div', { class: 'dn-region', 'data-region': name }, [comp]);
    const regions = {
      orb: wrap('orb', orb), speech: speech ? wrap('speech', speech) : null, controls: h('div', { class: 'dn-region dn-controls', 'data-region': 'controls' }, [diagnostics]),
      display: wrap('display', display), rightBar: wrap('rightBar', rightBar),
    };
    const labels = {};
    for (const k of ['orb', 'speech', 'controls', 'display', 'rightBar', 'leftBar']) labels[k] = h('span', { class: 'dn-region-label' });
    // Reading and focus order = DOM order: controls, orb, display, right bar, speech (SPEC 8.1).
    el.append(...[scene, regions.controls, regions.orb, regions.display, regions.rightBar, regions.speech].filter(Boolean), ...Object.values(labels));
    host.append(el);
    const shell = { el, props: p, parts: { orb, speech, diagnostics, display, rightBar }, geometry: null };
    const place = (node, r) => { node.style.left = r.x + 'px'; node.style.top = r.y + 'px'; node.style.width = r.width + 'px'; node.style.height = r.height + 'px'; };
    const label = (k, r, text) => { const n = labels[k]; n.hidden = !r; if (r) { n.style.left = (r.x + 4) + 'px'; n.style.top = (r.y + 4) + 'px'; n.textContent = text; } };
    let first = true, lastDisplay = null;
    shell.set = (np) => {
      if (np.display) np = Object.assign({}, np, { display: Object.assign({}, p.display, np.display) });
      Object.assign(p, np);
      const g = layout.compute(p.mode, p.width, p.height, { speech: hasSpeech }); shell.geometry = g;
      el.classList.toggle('is-animated', !first && !np.width && !np.height);
      el.classList.toggle('dn-show-labels', !!p.labels);
      el.style.width = p.width + 'px'; el.style.height = p.height + 'px';
      place(regions.orb, { x: g.orb.x, y: g.orb.y, width: g.orb.size, height: g.orb.size }); orb.set({ size: g.orb.size });
      if (speech) place(regions.speech, g.speech);
      place(regions.controls, g.controls);
      // The display region: when a mode has none, the display keeps its last rect and moves away past the right edge.
      const dRect = g.display || lastDisplay || { x: p.width, y: g.t.TOP, width: Math.max(g.t.DMIN, p.width / 3), height: p.height - g.t.TOP - g.t.M };
      if (g.display) lastDisplay = g.display;
      place(regions.display, dRect);
      const open = !!g.display && p.displayOpen !== false;
      display.set(Object.assign({}, p.display, { away: !open, awayDistance: p.width - dRect.x + 24 }));
      // The region wrapper stays where the display was so it can slide back; when the display is away the region is
      // not on screen, so its outline and label must not show (region labels mark only what is on screen).
      regions.display.classList.toggle('is-away', !open);
      regions.rightBar.classList.toggle('is-closed', !g.rightBar);
      place(regions.rightBar, g.rightBar || { x: p.width + 24, y: g.t.TOP, width: 160, height: p.height - g.t.TOP - g.t.M });
      if (speech && np.speech) speech.set(np.speech);
      label('orb', { x: g.orb.x, y: g.orb.y, width: 0, height: 0 }, 'Orb ' + g.orb.size + ' × ' + g.orb.size);
      label('speech', g.speech ? { x: g.speech.x, y: g.speech.y - 24 } : null, g.speech ? 'Speech ' + g.speech.width + ' × ' + g.speech.height + (g.speechPlacement === 'under-orb' ? ' · under the orb' : ' · bottom of main column') : '');
      label('controls', { x: g.controls.x - 104, y: g.controls.y + 6 }, 'Controls row');
      label('display', open ? g.display : null, open ? 'Display ' + g.display.width + ' × ' + g.display.height : '');
      label('rightBar', g.rightBar ? { x: g.rightBar.x, y: g.rightBar.y + 24 } : null, g.rightBar ? 'Right bar ' + g.rightBar.width + ' × ' + g.rightBar.height : '');
      label('leftBar', g.leftBar && p.mode !== 'none' ? { x: g.leftBar.x, y: g.leftBar.y + g.leftBar.height - 24 } : null,
        g.leftBar ? 'Left column ' + g.leftBar.width + ' wide' : '');
      first = false;
      return shell;
    };
    // Scene placeholder for the design pages: a dark field (the host draws the real GPU scene).
    const sctx = scene && scene.getContext('2d');
    if (scene) (function paint() {
      const d = devicePixelRatio || 1, w = Math.round(p.width * d), hh = Math.round(p.height * d);
      if (scene.width !== w || scene.height !== hh) {
        scene.width = w; scene.height = hh;
        const g = sctx.createLinearGradient(0, 0, w, hh); g.addColorStop(0, '#050812'); g.addColorStop(1, '#0c0a1e');
        sctx.fillStyle = g; sctx.fillRect(0, 0, w, hh);
      }
      requestAnimationFrame(paint);
    })();
    shell.set({});
    return shell;
  }

  const LayoutShell = { MODES: layout.MODES, compute: layout.compute, orbIn: layout.orbIn, mount: mountShell };

  // ─────────────────────────── word clock (design pages only) ───────────────────────────
  /** SpeakingClock: drives Transcript.spoken for the design pages at a fixed rate (170 words a minute, inside the
   *  BBC 160-180 range). In the app the word index comes from the speech engine's word timings, not a clock. */
  function SpeakingClock(text, onWord, onDone, wpm) {
    const words = text.split(/\s+/).filter(Boolean), ms = 60000 / (wpm || 170);
    let i = 0, timer = 0;
    const tick = () => { if (i < words.length) { onWord(i++); timer = setTimeout(tick, ms); } else { onWord(null); if (onDone) onDone(); } };
    tick();
    return { stop() { clearTimeout(timer); } };
  }

  /** applyTheme(el, 'dark'|'light'|'system'): sets data-dn-theme; 'system' follows prefers-color-scheme live. */
  const themeWatch = new WeakMap();
  function applyTheme(el, choice) {
    const prev = themeWatch.get(el); if (prev) prev.mq.removeEventListener('change', prev.apply);
    const mq = matchMedia('(prefers-color-scheme: light)');
    const apply = () => { el.dataset.dnTheme = choice === 'system' ? (mq.matches ? 'light' : 'dark') : choice; };
    if (choice === 'system') { mq.addEventListener('change', apply); themeWatch.set(el, { mq, apply }); } else themeWatch.delete(el);
    apply();
  }

  window.DeniceUI = { ORB_STATES, applyTheme, h, esc, token, Icons, IconButton, Panel, Orb, Transcript, VoiceControls, SpeechRegion, PIcons, speechView, StatusChip, applyLook, Expander, follow, SecurityIndicator,
    ProgressLine, TextField, BrowserDisplay, LayoutShell, SpeakingClock, reducedMotion };
})();
