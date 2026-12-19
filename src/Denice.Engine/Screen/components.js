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
    // Diagnostics: the credits button's "i" in a circle, and the plain display mark that stands in for a logo whose
    // maker opted out
    credits: () => svg('<circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/>'),
    display: () => svg('<rect x="3" y="4" width="18" height="12" rx="2"/><path d="M8 20h8M12 16v4"/>'),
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
  /** Orb: a square slot the host draws the orb in. props: size, area (the layout's orbArea the slot sits in, set by
   *  LayoutShell), onRect({x, y, size}, area), state, level, draw. onRect is called whenever the slot's window rect or its
   *  area changes.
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
    }, { size: 0, area: null, onRect: null, state: null, level: 0, draw: true }, props);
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
        const a = c.props.area;
        const key = [r.left, r.top, r.width].map(Math.round).concat(a ? [a.x, a.y, a.width, a.height] : []).join(',');
        if (key !== last && a) { last = key; if (c.props.onRect) c.props.onRect({ x: r.left, y: r.top, size: r.width }, a); }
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

  // ─────────────────────────── SpeechRegion ───────────────────────────
  /** SpeechRegion: Transcript above, VoiceControls below (right-aligned). Fixed height 128px (96 + 8 + 24).
   *  props: transcript (Transcript props), voice (VoiceControls props). Parts: .transcript, .voice. */
  function SpeechRegion(props) {
    const p0 = Object.assign({ transcript: {}, voice: {} }, props);
    const transcript = Transcript(p0.transcript), voice = VoiceControls(p0.voice);
    const el = h('section', { class: 'dn-speech', 'aria-label': 'Speech' }, [transcript, voice]);
    return { el, transcript, voice, props: p0,
      set(p) { if (p.transcript) transcript.set(p.transcript); if (p.voice) voice.set(p.voice); return this; } };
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
   *  Parts: .view (the slot the host draws the active tab into), .empty (the slot the Diagnostics view fills while
   *  content is 'empty'), .address (TextField). */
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
    let first = true, lastDisplay = null, warm = null;
    shell.set = (np) => {
      if (warm) warm.stop();
      if (np.display) np = Object.assign({}, np, { display: Object.assign({}, p.display, np.display) });
      Object.assign(p, np);
      const g = layout.compute(p.mode, p.width, p.height, { speech: hasSpeech }); shell.geometry = g;
      el.classList.toggle('is-animated', !first && !np.width && !np.height);
      el.classList.toggle('dn-show-labels', !!p.labels);
      el.style.width = p.width + 'px'; el.style.height = p.height + 'px';
      place(regions.orb, { x: g.orb.x, y: g.orb.y, width: g.orb.size, height: g.orb.size }); orb.set({ size: g.orb.size, area: g.orbArea });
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
    /** warmDisplay(mode): runs the display's real open-and-close slide once, where it opens in `mode`, inside a region
     *  at an opacity no pixel shows, so the browser prepares everything the slide draws before the first press and the
     *  first press slides like every other. The orb does not move and the display stays hidden from reading and focus.
     *  Under reduced motion nothing slides, so it waits until motion is allowed. Any set() ends it at once. Progress is
     *  on the shell element as data-warm: waiting, running, done. */
    shell.warmDisplay = (mode) => {
      const g = layout.compute(mode, p.width, p.height, { speech: hasSpeech });
      if (!g.display) return shell;
      const region = regions.display, motion = matchMedia('(prefers-reduced-motion: reduce)');
      const move = (away) => display.set(Object.assign({}, p.display, { away, awayDistance: p.width - g.display.x + 24 }));
      // Each step waits for the display's own slide to finish (its transform transition ends). A slide cancelled for any
      // reason ends the warm-up there, so a cancelled slide is never taken for a finished one, and the warm-up can never
      // stay running: the first open waits for it.
      const slid = (next) => {
        const end = (e) => {
          if (e.target !== display.el || e.propertyName !== 'transform') return;
          display.el.removeEventListener('transitionend', end); display.el.removeEventListener('transitioncancel', end);
          if (e.type === 'transitioncancel') { if (warm) finish(); return; }
          next();
        };
        display.el.addEventListener('transitionend', end);
        display.el.addEventListener('transitioncancel', end);
      };
      const finish = () => {
        warm = null; motion.removeEventListener('change', start);
        region.classList.remove('is-warming'); region.inert = false; region.removeAttribute('aria-hidden');
        el.dataset.warm = 'done';
      };
      const start = () => {
        if (!warm || motion.matches || reducedMotion(el)) return;
        motion.removeEventListener('change', start);
        el.dataset.warm = 'running';
        // The region moves to where the display opens while the display stays away: placed, not slid, so the warm-up's
        // first slide is the open.
        lastDisplay = g.display; first = true; warm = null;
        display.el.style.transition = 'none'; shell.set({}); void display.el.offsetWidth; display.el.style.transition = '';
        warm = { stop: finish };
        region.classList.add('is-warming'); region.inert = true; region.setAttribute('aria-hidden', 'true');
        // One frame drawn away first, so the open is a slide and not a jump.
        requestAnimationFrame(() => { if (!warm) return; move(false); slid(() => { if (!warm) return; move(true); slid(() => { if (warm) finish(); }); }); });
      };
      warm = { stop: finish };
      el.dataset.warm = 'waiting';
      motion.addEventListener('change', start);
      start();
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

  // ─────────────────────────── Diagnostics ───────────────────────────
  // The Diagnostics display draws only what the core sends over the screen channel (Diagnostics/DiagnosticsMessages.cs):
  // the cards' facts, which cards are shown, and the run's snapshots. The run's rules live in the core.

  /** A fact with no value reads "Unknown", with the reason in its tooltip and in the card's accessible name. */
  const UNKNOWN = 'Unknown';
  const ICON_PATH = '/screen/icons/';
  /** Every logo a card can show, keyed by its wire name (Diagnostics/LogoBrand.cs): the maker's own file, its caption
   *  (the logo's accessible name and hover text; a logo never draws without one), the maker, and the maker's trademark
   *  line in the form it publishes, or the artist's attribution. */
  const BRANDS = Object.freeze({
    apple: { src: ICON_PATH + 'os/apple.svg', caption: 'Apple', maker: 'Apple Inc.',
      notice: 'Apple, the Apple logo and macOS are trademarks of Apple Inc., registered in the U.S. and other countries and regions.' },
    windows: { src: ICON_PATH + 'os/windows.svg', caption: 'Windows', maker: 'Microsoft',
      notice: 'Microsoft, Windows and Windows Server are trademarks of the Microsoft group of companies.' },
    ubuntu: { src: ICON_PATH + 'os/ubuntu-tag.svg', caption: 'Ubuntu', maker: 'Canonical Ltd.',
      notice: 'Ubuntu and Canonical are registered trademarks of Canonical Ltd.' },
    tux: { src: ICON_PATH + 'os/tux.svg', caption: 'Linux', maker: 'Larry Ewing',
      notice: 'Tux was created by Larry Ewing. The vector version was re-illustrated by Garrett LeSage and refined and cleaned up by IFo Hancroft.' },
    intel: { src: ICON_PATH + 'cpu/intel.svg', caption: 'Intel', maker: 'Intel Corporation',
      notice: 'Intel, the Intel logo and Intel Core are trademarks of Intel Corporation or its subsidiaries.' },
    amd: { src: ICON_PATH + 'cpu/amd.svg', caption: 'AMD', maker: 'Advanced Micro Devices, Inc.',
      notice: 'AMD, the AMD Arrow logo and AMD EPYC are trademarks of Advanced Micro Devices, Inc.' },
    qualcomm: { src: ICON_PATH + 'cpu/qualcomm.svg', caption: 'Qualcomm', maker: 'Qualcomm Technologies, Inc.',
      notice: 'Snapdragon and Qualcomm branded products are products of Qualcomm Technologies, Inc. and/or its subsidiaries.' },
    arm: { src: ICON_PATH + 'cpu/arm.svg', caption: 'Arm', maker: 'Arm Limited',
      notice: 'Arm is a trademark or registered trademark of Arm Limited (or its subsidiaries or affiliates) in the US and/or elsewhere.' },
  });
  /** The makers who asked not to be shown: their cards show the plain display mark with the name, and they leave the
   *  credits. Policy (Tim): "start with Attribution and let them chose to have their logo not indicated as being
   *  supported for our product". No maker has asked. */
  const OPTED_OUT = Object.freeze([]);
  /** The logo of a brand, { src, caption }, or null for none or a maker who opted out. */
  const logoFor = (key) => (key && Object.prototype.hasOwnProperty.call(BRANDS, key) && !OPTED_OUT.includes(key)
    ? { src: BRANDS[key].src, caption: BRANDS[key].caption } : null);

  /** One piece of a card line from a fact ({ value } or { unknown: reason }): its text, or { text, reason } when it is
   *  unknown; null when the fact doesn't apply (not sent). label names the fact in the reason; say words the value. */
  function piece(fact, label, say) {
    if (!fact) return null;
    const words = say || ((v) => v);
    return fact.unknown !== undefined ? { text: words(UNKNOWN), reason: label + ': ' + fact.unknown } : words(fact.value);
  }
  const pieces = (...xs) => xs.filter((x) => x !== null && x !== undefined);

  /** The OS card's head, from the core's OS facts (Diagnostics/OsFacts.cs). Line 1 the OS and its version with the
   *  release name as its subscript; line 2 the full version (the update revision only when it is Unknown); Golden's
   *  line 3 the kernel, also in line 2's tooltip. */
  function osHead(os) {
    const version = piece(os.version, 'Version'), kernel = piece(os.kernel, 'Kernel');
    const revision = os.updateRevision && os.updateRevision.unknown !== undefined ? piece(os.updateRevision, 'UBR', (v) => 'UBR ' + v) : null;
    return { logo: logoFor(os.brand), title: piece(os.name, 'OS'), sub: piece(os.release, 'Release'),
      line2: pieces(version, revision),
      line2Title: typeof version === 'string' && typeof kernel === 'string' ? version + ' · kernel ' + kernel : null,
      line3: pieces(kernel) };
  }
  /** The CPU card's head, from the core's CPU facts (Diagnostics/CpuFacts.cs). Line 1 the chip, with the maker as its
   *  subscript only when no logo carries it; line 2 the cores and threads; Golden's line 3 the architecture. */
  function cpuHead(cpu) {
    const logo = logoFor(cpu.brand), model = piece(cpu.model, 'Model');
    return { logo, title: piece(cpu.chip, 'Chip'), sub: logo ? null : piece(cpu.maker, 'Maker'),
      line2: pieces(piece(cpu.cores, 'Cores', (v) => v + ' cores'), piece(cpu.threads, 'Threads', (v) => v + ' threads')),
      line2Title: typeof model === 'string' ? model : null, line3: pieces(piece(cpu.architecture, 'Architecture')) };
  }
  /** Each card's head from the facts, by card (Denice.Abstractions/Contracts/DiagnosticsCard.cs gives the wire names, in camelCase). */
  const HEADS = Object.freeze({ os: (facts) => osHead(facts.os), cpu: (facts) => cpuHead(facts.cpu) });

  /** A piece as it is read aloud: its text, and an unknown one's reason after it. */
  const said = (x) => (typeof x === 'string' ? x : x.text + ' (' + x.reason + ')');
  /** A piece as it is drawn: plain text, or an unknown one in its own span with its reason as the tooltip. */
  const drawn = (x) => (typeof x === 'string' ? x : h('span', { class: 'dn-dg-unknown', title: x.reason, text: x.text }));
  const joined = (xs) => xs.flatMap((x, i) => (i ? [' · ', drawn(x)] : [drawn(x)]));

  // ─────────────────────────── HeadCard ───────────────────────────
  /** HeadCard: one card naming one part of the machine (the OS card, the CPU card): the maker's logo at the left, then
   *  line 1 (a name with a qualifier as its subscript) and line 2; Golden adds line 3.
   *  props: density 'compact' | 'golden', head { logo { src, caption } | null, title, sub, line2 [], line2Title, line3 [] }.
   *  title, sub and the lines' items are pieces: a string, or { text, reason } for a fact that is Unknown.
   *  compact: 80 tall, radius 16, padding 8; logo 40, gap 8; line 1 24, line 2 20, centred beside the logo, so every line
   *    fits the right bar at 256.
   *  golden: 112 tall, padding 16; logo 80, gap 16; line 1 32, lines 2 and 3 24.
   *  A logo needs its caption: it is the logo's accessible name and hover text, and the card is read as the caption,
   *  then the lines ("Intel, Core i9-9980HK, 8 cores, 16 threads"). No logo: the plain display mark stands in. */
  function HeadCard(props) {
    const el = h('section', { class: 'dn-dg-head', role: 'group' });
    const c = make((c) => {
      const { density, head: d } = c.props;
      el.dataset.density = density;
      if (!d) { el.replaceChildren(); el.removeAttribute('aria-label'); return; }
      if (d.logo && !d.logo.caption) throw new Error('HeadCard: a logo needs its caption');
      const golden = density === 'golden';
      const name = pieces(d.title, d.sub).map(said).join(' ');
      el.setAttribute('aria-label', pieces(d.logo ? d.logo.caption : null, name || null).concat(d.line2.map(said), golden ? d.line3.map(said) : []).join(', '));
      const logo = d.logo ? h('img', { src: d.logo.src, alt: d.logo.caption, title: d.logo.caption }) : null;
      const lines = [h('b', {}, pieces(d.title ? drawn(d.title) : null, d.sub ? ' ' : null, d.sub ? h('sub', {}, [drawn(d.sub)]) : null)),
        h('span', { title: d.line2Title || null }, joined(d.line2))];
      if (golden && d.line3.length) lines.push(h('span', {}, joined(d.line3)));
      el.replaceChildren(
        h('span', { class: 'dn-dg-head-logo', 'aria-hidden': 'true', html: logo ? null : Icons.display() }, [logo]),
        h('span', { class: 'dn-dg-head-text', 'aria-hidden': 'true' }, lines));
    }, { density: 'compact', head: null }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── MessageCard ───────────────────────────
  /** MessageCard: the card diagnostics.show { card: message, message: "..." } shows (Tim, 2026-12-06; approved on the design
   *  site's diagnostics-message page). The OS card's Golden frame and size: 1px divider, radius 16, padding 16, 112 tall.
   *  Its only content is the message, exactly as the script wrote it, centred, weight 600, drawn at the largest size that
   *  fits inside the padding, from 48 down to 18, wrapping between words. No logo, no title, no other field.
   *  props: message. */
  const MESSAGE_LARGEST = 48, MESSAGE_SMALLEST = 18;
  function MessageCard(props) {
    const text = h('p', { class: 'dn-dg-msg-text' });
    const el = h('section', { class: 'dn-dg-msg', role: 'group', 'aria-label': 'Message' }, [text]);
    const fit = () => {
      let size = MESSAGE_LARGEST;
      text.style.fontSize = size + 'px';
      while (size > MESSAGE_SMALLEST && (text.scrollHeight > text.clientHeight || text.scrollWidth > text.clientWidth)) {
        size -= 1;
        text.style.fontSize = size + 'px';
      }
    };
    const c = make((c) => { text.textContent = c.props.message; fit(); }, { message: '' }, props);
    new ResizeObserver(fit).observe(el);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── CardsView ───────────────────────────
  /** CardsView: the cards in the place the window gives Diagnostics, in the order they were shown; once shown, a card
   *  stays (Tim: "AS there is no remove once shown they STAY"). Compact and Golden: one column; Full: side by side.
   *  props: density 'compact' | 'golden' | 'full', cards [{ key, head } | { key, message }] (a HeadCard's head, or a
   *  MessageCard's message), footer (an element pinned under the cards: the runner) | null, enter (a card new in this set
   *  comes in with the entrance: from the right, fading in; under reduced motion it only fades), onShown(key) (its
   *  entrance ended). */
  function CardsView(props) {
    const el = h('div', { class: 'dn-dg-view', role: 'region', 'aria-label': 'Diagnostics' });
    const made = new Map();
    const c = make((c) => {
      const q = c.props;
      el.dataset.density = q.density;
      const density = q.density === 'compact' ? 'compact' : 'golden';
      for (const shown of q.cards) {
        const { key } = shown;
        let card = made.get(key);
        if (!card) {
          card = shown.message === undefined ? HeadCard({}) : MessageCard({});
          made.set(key, card);
          if (q.enter) {
            const entering = card.el;
            entering.dataset.enter = 'true';
            entering.addEventListener('animationend', () => { delete entering.dataset.enter; if (c.props.onShown) c.props.onShown(key); }, { once: true });
          }
        }
        card.set(shown.message === undefined ? { density, head: shown.head } : { message: shown.message });
      }
      el.replaceChildren(...q.cards.map(({ key }) => made.get(key).el).concat(q.footer ? [q.footer] : []));
    }, { density: 'golden', cards: [], footer: null, enter: false, onShown: null }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── RunnerPanel ───────────────────────────
  /** The words each state is written in (Denice.Abstractions/Contracts/StepState.cs gives the wire names, in camelCase). */
  const STATE_WORDS = Object.freeze({ waiting: 'Waiting', running: 'Running', passed: 'Passed', failed: 'Failed', stopped: 'Stopped', skipped: 'Skipped' });
  /** A state, written in its colour: one look everywhere a state shows. */
  const stateWord = (state) => h('b', { class: 'dn-dg-st', 'data-state': state, text: STATE_WORDS[state] });

  /** RunnerPanel: the run, in the bottom half of the Diagnostics display: the script with a live cursor. A heading line
   *  ("Diagnostics run" and the run's state), then each step: its script line, its command and its state; the running
   *  step is lit and carries its stage under it, and a step that failed or stopped carries its reason. When no step is
   *  running, the run's stage shows under the list. A polite status says each new stage.
   *  props: run, the core's snapshot (Diagnostics/DiagnosticsRun.cs) { run { state, stage }, steps [{ line, command,
   *  state, stage, reason? }] }, or null (the panel is empty). */
  function RunnerPanel(props) {
    const el = h('section', { class: 'dn-dg-runner', 'aria-label': 'Diagnostics run' });
    const say = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const c = make((c) => {
      const snap = c.props.run;
      if (!snap) { el.replaceChildren(say); say.textContent = ''; return; }
      const current = snap.steps.find((x) => x.state === 'running') || null;
      const stage = current ? current.stage : snap.run.stage;
      const list = h('ol', { class: 'dn-dg-list' }, snap.steps.map((x) => {
        const under = x === current ? x.stage : x.reason || null;
        return h('li', { 'data-state': x.state, 'aria-current': x === current ? 'step' : null }, [
          h('span', { class: 'dn-dg-list-n', text: String(x.line) }), h('span', { class: 'dn-dg-list-cmd', text: x.command }), stateWord(x.state)]
          .concat(under ? [h('span', { class: 'dn-dg-list-stage', text: under })] : []));
      }));
      el.replaceChildren(h('header', { class: 'dn-dg-runner-head' }, [h('b', { text: 'Diagnostics run' }), stateWord(snap.run.state)]),
        list, ...(current ? [] : [h('p', { class: 'dn-dg-runstage', text: snap.run.stage })]), say);
      if (say.textContent !== stage) say.textContent = stage;
    }, { run: null }, props);
    c.el = el; c.set({});
    return c;
  }

  // ─────────────────────────── Credits ───────────────────────────
  let creditsMade = 0;
  /** Credits: a small button at the bottom left of Denice's window, 8 from both edges, in every view, opens a panel that
   *  slides up from the bottom edge (at most half the window, scrolling past that; under reduced motion it appears). It
   *  says Denice is open source and that the logos imply no endorsement, then one line per logo Denice can show: the
   *  logo with its caption, the maker, and the maker's trademark line or the artist's attribution. A maker on the
   *  opt-out list is left out. The button or Escape closes it, and Escape returns focus to the button.
   *  props: open, onToggle(open). */
  function Credits(props) {
    const panel = Panel({ emphasis: 'soft', label: 'Credits' });
    panel.el.classList.add('dn-dg-credits');
    panel.el.id = 'dn-dg-credits-' + (++creditsMade);
    const list = h('ul', { class: 'dn-dg-credits-list' }, Object.keys(BRANDS).filter((k) => !OPTED_OUT.includes(k)).map((k) => {
      const b = BRANDS[k];
      return h('li', {}, [h('span', { class: 'dn-dg-credits-logo' }, [h('img', { src: b.src, alt: b.caption, title: b.caption })]),
        h('span', {}, [h('b', { text: b.maker }), h('span', { text: b.notice })])]);
    }));
    panel.el.append(h('h2', { class: 'dn-dg-credits-title', text: 'Credits' }),
      h('p', { class: 'dn-dg-credits-oss', text: 'Denice is open source. These logos identify the systems and hardware Denice reads on this machine. No maker endorses or supports Denice, and none is implied.' }), list);
    const toggle = (open) => { c.set({ open }); if (c.props.onToggle) c.props.onToggle(open); };
    const button = IconButton({ size: 'small', icon: Icons.credits(), label: 'Credits', onClick: () => toggle(!c.props.open) });
    button.el.classList.add('dn-dg-credits-button');
    button.el.setAttribute('aria-controls', panel.el.id);
    const el = h('div', { class: 'dn-dg-credits-host' }, [panel.el, button.el]);
    el.addEventListener('keydown', (e) => { if (e.key === 'Escape' && c.props.open) { toggle(false); button.el.focus(); } });
    const c = make((c) => {
      panel.el.dataset.open = String(!!c.props.open);
      panel.el.inert = !c.props.open;
      button.el.setAttribute('aria-expanded', String(!!c.props.open));
    }, { open: false, onToggle: null }, props);
    c.el = el; c.set({});
    return c;
  }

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

  window.DeniceUI = { ORB_STATES, applyTheme, h, esc, token, Icons, IconButton, Panel, Orb, Transcript, VoiceControls, SpeechRegion, SecurityIndicator,
    ProgressLine, TextField, BrowserDisplay, LayoutShell, SpeakingClock, reducedMotion,
    UNKNOWN, BRANDS, OPTED_OUT, logoFor, osHead, cpuHead, HEADS, HeadCard, MessageCard, CardsView, RunnerPanel, Credits };
})();
