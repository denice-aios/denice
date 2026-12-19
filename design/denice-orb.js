/* DeniceOrb: the one orb model, proposed (orb-startup.html). Tim: "THERE is always a spehre (always) and it may be ligher or
 * heavior there may be activty going on inside of it (the core) and there is the core filiments reaching out going in
 * direcitons powering it.  THE filments is the gass for the orb it's it's material."
 *
 * Ported from JARVIS's main orb (jarvis/frontend/src/orb.ts, createOrb with core on), with its numbers, so it looks the same:
 *  - the sphere: 2000 particles in a ball (r = sqrt(random) x 25), drifting and held inside the state's radius (idle 28 of
 *    R_MAX 30); square dots of size 0.35 world units, sized by distance; #4ca8e8; opacity 0.5; additive light; no depth
 *    shading; fitted by the same camera (fov 45, FILL .95, Z_NEAREST 10). Always drawn; density sets its opacity and dot size.
 *  - the filaments: JARVIS's connection lines, every 3rd particle joined to others nearer than 8, opacity x .12, the state's
 *    colour. They are the sphere's material; `filaments` is JARVIS's line amount (idle .15).
 *  - the core: JARVIS's core, radius 1.2, #d8f3ff, with its halo (2.2x at .25). Its activity is the core mode: 'nexus'
 *    (the living core of brain-orb-review/source/living-core.ts, shown by `core` > 0) or a traced mark (`morph` 0..1).
 *  - the crust (Tim: "more content to form the crust"): 2,600 more particles on a thin shell where JARVIS's cloud visibly ends (r 25.5), each
 *    joined to its two nearest neighbours, brighter toward the rim (brain-orb-review's contour light, (1 - |facing|)^3), so
 *    the sphere reads as a solid surface.
 * A clear core shift, as JARVIS's clearest one (brain-orb-review's number window: a dark screen behind, strands packed
 * close, drawn opaque, not added): while the mark forms, a dark disc dims what is behind it, and the mark's 6,000 points
 * (edges first) are drawn over it at full light.
 * The design site's components.js particleOrb is the same port; when this is approved, Orb() draws with this and that
 * copy goes.
 *
 * DeniceOrb.create(canvas) -> { draw(look, seconds) }. look: { radius 0..1 (of idle's 28), density 0..1 (.5 = idle),
 *   filaments 0..1 (line amount), core 0..1 (nexus activity), morph 0..1, mark [{x, y, c}], jitter 0..1, fade 0..1,
 *   still bool (reduced motion: nothing drifts) }.
 */
(function () {
  'use strict';
  const N = 2000, R_MAX = 30, Z_NEAREST = 10, FILL = 0.95, MARGIN = 0.5, FOV = 45 * Math.PI / 180, IDLE_R = 28;
  const BLUE = [76, 168, 232], CORE = [216, 243, 255], NC = 6000, NEXUS = 2400, NK = 2600, LINE_PATHS = 64, CRUST_R = 25.5;   // the crust sits where JARVIS's cloud visibly ends (measured: r 25 of 30)
  /** A seeded random, so every orb is the same orb. */
  function rng(seed) {   // mulberry32: no pattern between successive draws
    let a = seed >>> 0;
    return () => { a = (a + 0x6D2B79F5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  }

  function create(canvas) {
    const ctx = canvas.getContext('2d'), rand = rng(11);
    const pos = new Float32Array(N * 3), vel = new Float32Array(N * 3), phase = new Float32Array(N);
    for (let i = 0; i < N; i++) {   // orb.ts: the starting ball
      const th = rand() * Math.PI * 2, ph = Math.acos(2 * rand() - 1), r = Math.pow(rand(), 0.5) * 25;
      pos[i * 3] = r * Math.sin(ph) * Math.cos(th); pos[i * 3 + 1] = r * Math.sin(ph) * Math.sin(th); pos[i * 3 + 2] = r * Math.cos(ph);
      phase[i] = rand() * 1000;
    }
    // The crust: a thin shell (fibonacci lattice) and each point's two nearest neighbours, found once.
    const crust = new Float32Array(NK * 3), links = [];
    for (let i = 0; i < NK; i++) {
      const y = 1 - (i + 0.5) / NK * 2, r = Math.sqrt(1 - y * y), th = i * 2.399963, k = CRUST_R * (0.97 + rand() * 0.03);
      crust[i * 3] = Math.cos(th) * r * k; crust[i * 3 + 1] = y * k; crust[i * 3 + 2] = Math.sin(th) * r * k;
    }
    for (let i = 0; i < NK; i += 2) {
      let a = -1, b = -1, da = 1e9, db = 1e9;
      for (let j = 0; j < NK; j++) {
        if (j === i) continue;
        const d = (crust[i * 3] - crust[j * 3]) ** 2 + (crust[i * 3 + 1] - crust[j * 3 + 1]) ** 2 + (crust[i * 3 + 2] - crust[j * 3 + 2]) ** 2;
        if (d < da) { db = da; b = a; da = d; a = j; } else if (d < db) { db = d; b = j; }
      }
      links.push(i, a, i, b);
    }
    const SEG = new Uint16Array(8000 * 2);   // orb.ts MAX_LINES
    const kx = new Float32Array(NK), ky = new Float32Array(NK), kr = new Float32Array(NK);
    const fitSin = Math.sin(Math.atan(FILL * Math.tan(FOV / 2))), camZ = Z_NEAREST + (R_MAX + MARGIN) / fitSin;
    const o = { z: 0, zv: 0, sx: 0, sy: 0, sz: 0, energy: 0, last: 0, jittered: false };
    const sx = new Float32Array(N), sy = new Float32Array(N), sd = new Float32Array(N), C = new Float32Array(NC * 3);
    const order = Array.from({ length: NC }, () => rand() * 0.35);   // each core point's stagger in the morph

    /** Squares grouped by an integer key, so each style is built and set once a frame: batch(style(key)).add(key, x, y, size);
     *  .draw(blend). */
    function batch(style) {
      const m = new Map();
      return {
        add(key, x, y, s) { let l = m.get(key); if (!l) m.set(key, (l = [])); l.push(x, y, s); },
        draw(blend) { ctx.globalCompositeOperation = blend; for (const [key, l] of m) { ctx.fillStyle = style(key); for (let k = 0; k < l.length; k += 3) ctx.fillRect(l[k], l[k + 1], l[k + 2], l[k + 2]); } },
      };
    }

    const MARK_COLS = [];
    const colIndex = (c) => { let k = MARK_COLS.indexOf(c); if (k < 0) { MARK_COLS.push(c); k = MARK_COLS.length - 1; } return k + 1; };

    function draw(look, seconds) {
      const L = Object.assign({ radius: 1, density: 0.5, filaments: 0.15, core: 0, morph: 0, mark: null, jitter: 0, fade: 1, still: false }, look);
      const W = canvas.width, half = W / 2, f = half / Math.tan(FOV / 2), J = L.jitter, t = seconds;
      const dt = L.still ? 0 : 1;
      // A change of look starts JARVIS's transition tumble (orb.ts: energy 1, x .985 a frame); the jitter is one.
      if (J > 0.5 && !o.jittered) { o.energy = 1; o.jittered = true; } else if (J === 0) o.jittered = false;
      if (dt) {
        o.energy *= 0.985;
        if (o.energy > 0.05) { o.sx += o.energy * 0.012 * Math.sin(t * 1.7); o.sy += o.energy * 0.015; o.sz += o.energy * 0.008 * Math.cos(t * 1.3); }
        const zT = Math.sin(t * 0.12) * 2;   // idle: a slow breath
        o.zv += (zT - o.z) * 0.008; o.zv *= 0.94; o.z += o.zv;
        // orb.ts drift at idle speed (.05), pulled inside idle's radius and held inside the fitted radius.
        const cs = 0.05, maxR = Math.min(R_MAX, (camZ - o.z) * fitSin - MARGIN);
        for (let i = 0; i < N; i++) {
          const i3 = i * 3, x = pos[i3], y = pos[i3 + 1], z = pos[i3 + 2], px = phase[i];
          vel[i3] += Math.sin(t * 0.05 + px) * 0.001 * cs; vel[i3 + 1] += Math.cos(t * 0.06 + px * 1.3) * 0.001 * cs; vel[i3 + 2] += Math.sin(t * 0.055 + px * 0.7) * 0.001 * cs;
          vel[i3] += Math.sin(t * 0.02 + px * 2.1 + y * 0.1) * 0.0008 * cs; vel[i3 + 1] += Math.cos(t * 0.025 + px * 1.7 + z * 0.1) * 0.0008 * cs; vel[i3 + 2] += Math.sin(t * 0.022 + px * 0.9 + x * 0.1) * 0.0008 * cs;
          const d = Math.sqrt(x * x + y * y + z * z) || 0.01, pull = Math.max(0, d - IDLE_R) * 0.002 + 0.001 * cs;
          vel[i3] -= x / d * pull; vel[i3 + 1] -= y / d * pull; vel[i3 + 2] -= z / d * pull;
          vel[i3] *= 0.992; vel[i3 + 1] *= 0.992; vel[i3 + 2] *= 0.992;
          pos[i3] += vel[i3]; pos[i3 + 1] += vel[i3 + 1]; pos[i3 + 2] += vel[i3 + 2];
          const r = Math.hypot(pos[i3], pos[i3 + 1], pos[i3 + 2]);
          if (r > maxR) { const k = maxR / r; pos[i3] *= k; pos[i3 + 1] *= k; pos[i3 + 2] *= k; }
        }
      }
      // Jitter: the whole orb knocked about and its light flickering, frame by frame, as power switching on.
      const flick = J > 0.05 ? (Math.random() < 0.35 * J ? 0.25 : 1) * (1 + (Math.random() - 0.5) * 0.6 * J) : 1;
      const S = L.radius * (1 + (Math.random() - 0.5) * 0.14 * J), shake = () => (Math.random() - 0.5) * 4 * J;
      const dx = (Math.random() - 0.5) * W * 0.05 * J, dy = (Math.random() - 0.5) * W * 0.05 * J;
      const light = Math.max(0, Math.min(1, L.fade)) * flick;
      ctx.clearRect(0, 0, W, W);
      if (light <= 0.001) return;
      // Projection (three.js Euler XYZ, perspective camera at camZ; points sized as sizeAttenuation: size x (H/2) / depth).
      const [cx, sxn] = [Math.cos(o.sx), Math.sin(o.sx)], [cy, syn] = [Math.cos(o.sy), Math.sin(o.sy)], [cz, szn] = [Math.cos(o.sz), Math.sin(o.sz)];
      const proj = (x, y, z, spin) => {
        if (spin) { const x1 = x * cz - y * szn, y1 = x * szn + y * cz; const x2 = x1 * cy + z * syn, z2 = -x1 * syn + z * cy; const y3 = y1 * cx - z2 * sxn, z3 = y1 * sxn + z2 * cx; x = x2; y = y3; z = z3; }
        const depth = camZ - (z + o.z);
        return [half + dx + f * x / depth, half + dy - f * y / depth, depth];
      };
      for (let i = 0; i < N; i++) {
        const p = proj(pos[i * 3] * S + (J ? shake() : 0), pos[i * 3 + 1] * S + (J ? shake() : 0), pos[i * 3 + 2] * S, true);
        sx[i] = p[0]; sy[i] = p[1]; sd[i] = p[2];
      }
      ctx.globalCompositeOperation = 'lighter';
      const rgba = (c3, a) => 'rgba(' + c3[0] + ',' + c3[1] + ',' + c3[2] + ',' + Math.max(0, Math.min(1, a)).toFixed(3) + ')';
      // The filaments: JARVIS's connection lines (each stroked alone, so overlaps add up as in WebGL: this is what lights JARVIS's centre).
      if (L.filaments > 0.01) {
        const md2 = (8 * S) ** 2;
        ctx.strokeStyle = rgba(BLUE, L.filaments * 0.12 * light); ctx.lineWidth = Math.max(1, W / 640);
        // Segments are dealt round-robin into LINE_PATHS paths, one stroke each: overlaps add up between paths (as additive
        // WebGL adds them all) at a cost a frame can afford.
        let n = 0;
        for (let i = 0; i < N; i += 3) for (let j = i + 3; j < N && n < SEG.length; j += 3) {
          const ex = (pos[j * 3] - pos[i * 3]) * S, ey = (pos[j * 3 + 1] - pos[i * 3 + 1]) * S, ez = (pos[j * 3 + 2] - pos[i * 3 + 2]) * S;
          if (ex * ex + ey * ey + ez * ez < md2) { SEG[n++] = i; SEG[n++] = j; }
        }
        for (let g = 0; g < LINE_PATHS; g++) {
          ctx.beginPath();
          for (let k = g * 2; k < n; k += LINE_PATHS * 2) { ctx.moveTo(sx[SEG[k]], sy[SEG[k]]); ctx.lineTo(sx[SEG[k + 1]], sy[SEG[k + 1]]); }
          ctx.stroke();
        }
      }
      // The sphere: JARVIS's dots. density .5 = idle (opacity .5, size .35); 1 = heavy (opacity .75, size .45).
      ctx.fillStyle = rgba(BLUE, (0.25 + 0.5 * L.density) * light);
      const ps = (0.25 + 0.2 * L.density) * half;
      // WebGL draws a point at least one pixel across.
      for (let i = 0; i < N; i++) { const s = Math.max(1, ps / sd[i]); ctx.fillRect(sx[i] - s / 2, sy[i] - s / 2, s, s); }

      // The crust: the sphere's surface, its links (filament matter) and points, lighter at the centre, brighter at the rim.
      for (let i = 0; i < NK; i++) {
        const p = proj(crust[i * 3] * S + (J ? shake() : 0), crust[i * 3 + 1] * S + (J ? shake() : 0), crust[i * 3 + 2] * S, true);
        kx[i] = p[0]; ky[i] = p[1];
        const dxs = p[0] - half - dx, dys = p[1] - half - dy, rs = CRUST_R * S * f / p[2];
        kr[i] = Math.pow(Math.min(1, Math.hypot(dxs, dys) / rs), 3);   // (1 - |facing|)^3 at the rim
      }
      ctx.strokeStyle = rgba(BLUE, (0.03 + 0.06 * L.density) * light); ctx.lineWidth = Math.max(1, W / 640);
      ctx.beginPath();
      for (let k = 0; k < links.length; k += 2) { const a = links[k], b = links[k + 1]; ctx.moveTo(kx[a], ky[a]); ctx.lineTo(kx[b], ky[b]); }
      ctx.stroke();
      const ks = (0.2 + 0.15 * L.density) * half / camZ;
      const kb = batch((q) => rgba(BLUE, q / 40));
      for (let i = 0; i < NK; i++) kb.add(Math.round((0.06 + 0.12 * L.density + 0.4 * kr[i]) * light * 40), kx[i] - ks / 2, ky[i] - ks / 2, ks);
      kb.draw('lighter');

      // The core's activity: the nexus (living-core.ts) and the mark, made of the same points.
      if (L.core > 0.01 || L.morph > 0.001) {
        const cr = IDLE_R * S * 0.45, ms = IDLE_R * S * 0.86, mark = L.mark;
        for (let i = 0; i < NC; i++) {
          const ph = i * 2.39996 + t * (0.6 + 0.18 * Math.sin(i)), u = (i + 0.5) / NC, zz = 2 * u - 1, rr = Math.sqrt(1 - zz * zz);
          const r = (0.65 + 1.9 * (0.5 + 0.5 * Math.sin(i * 1.7 + t * 0.9))) / 2.55;
          let x = r * rr * Math.cos(ph) * cr, y = r * rr * Math.sin(ph) * cr, z = r * zz * cr, m = 0;
          if (mark && L.morph > 0) {
            const g = mark[i % mark.length];
            m = Math.max(0, Math.min(1, (L.morph - order[i]) / 0.65)); m = m * m * (3 - 2 * m);
            x += (g.x * ms - x) * m; y += (-g.y * ms - y) * m; z += (0 - z) * m;
          }
          const p = proj(x + (J ? shake() : 0), y + (J ? shake() : 0), z, false);
          C[i * 3] = p[0]; C[i * 3 + 1] = p[1]; C[i * 3 + 2] = m;
        }
        const cs = 0.22 * f / camZ * 1.4, M = L.morph;
        // The screen behind the shift: a dark disc that dims the sphere where the mark forms.
        if (M > 0.01) {
          const c0 = proj(0, 0, 0, false), rr = ms * f / c0[2] * 1.05, g = ctx.createRadialGradient(c0[0], c0[1], rr * 0.2, c0[0], c0[1], rr);
          g.addColorStop(0, 'rgba(5,5,8,' + (0.88 * M) + ')'); g.addColorStop(0.8, 'rgba(5,5,8,' + (0.7 * M) + ')'); g.addColorStop(1, 'rgba(5,5,8,0)');
          ctx.globalCompositeOperation = 'source-over'; ctx.fillStyle = g; ctx.beginPath(); ctx.arc(c0[0], c0[1], rr, 0, Math.PI * 2); ctx.fill();
          ctx.globalCompositeOperation = 'lighter';
        }
        // key = (colour x 17 + morph step) x 33 + alpha step; colour 0 is the core's, 1.. the mark's colours.
        const style = (key) => {
          const aq = key % 33, mq = Math.floor(key / 33) % 17, ci = Math.floor(key / 561), c = ci ? MARK_COLS[ci - 1] : CORE, m = mq / 16;
          return rgba([0, 1, 2].map((k) => Math.round(CORE[k] + (c[k] - CORE[k]) * m)), aq / 32);
        };
        const add = batch(style), over = batch(style);
        for (let i = 0; i < NC; i++) {
          const mq = Math.round(C[i * 3 + 2] * 16), m = mq / 16, g = mark ? mark[i % mark.length] : null;
          const nexus = i < NEXUS ? 0.4 * L.core : 0;   // the nexus is the first 2,400; the rest join only for the mark
          const a = (nexus * (1 - m) + m) * light, s = cs * (1 + m * 0.25), aq = Math.min(32, Math.round(a * 32));
          if (aq < 1) continue;
          const ci = g && m > 0 ? colIndex(g.c) : 0;
          // The formed mark is drawn opaque (source-over), as the review draws its strands; on the way it is added light.
          (m > 0.9 ? over : add).add((ci * 17 + mq) * 33 + aq, C[i * 3] - s / 2, C[i * 3 + 1] - s / 2, s);
        }
        add.draw('lighter'); over.draw('source-over'); ctx.globalCompositeOperation = 'lighter';
      }
      // JARVIS's core: the halo added, then the solid core drawn over it; dimmed while the mark shows.
      const c0 = proj(0, 0, 0, false), cr0 = 1.2 * S * f / c0[2], cl = (1 - L.morph * 0.85) * light;
      ctx.fillStyle = rgba(CORE, 0.25 * cl); ctx.beginPath(); ctx.arc(c0[0], c0[1], cr0 * 2.2, 0, Math.PI * 2); ctx.fill();
      ctx.globalCompositeOperation = 'source-over';
      ctx.fillStyle = rgba(CORE, cl); ctx.beginPath(); ctx.arc(c0[0], c0[1], cr0, 0, Math.PI * 2); ctx.fill();
    }
    return { draw };
  }

  /** Reads a traced mark: 'n|t|w' + x + y (0..999) per point, as brand/aaie-logo-02-points.js stores it, in the orb's own light:
   *  each colour of the mark keeps its hue, lifted to the orb's brightness. */
  function readMark(enc, colours) {
    const out = [];
    for (let i = 0; i + 7 <= enc.length; i += 7) {
      out.push({ c: colours[enc[i]], x: (+enc.substr(i + 1, 3) - 500) / 499, y: (+enc.substr(i + 4, 3) - 500) / 499 });
    }
    const r = rng(3);   // shuffled, so every part of the mark draws from every part of the core
    for (let i = out.length - 1; i > 0; i--) { const j = Math.floor(r() * (i + 1)); [out[i], out[j]] = [out[j], out[i]]; }
    return out;
  }

  window.DeniceOrb = { create, readMark };
})();
