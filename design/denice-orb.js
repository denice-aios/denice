/* DeniceOrb: the one orb model, proposed (orb-startup.html). Tim: "THERE is always a spehre (always) and it may be ligher or
 * heavior there may be activty going on inside of it (the core) and there is the core filiments reaching out going in
 * direcitons powering it.  THE filments is the gass for the orb it's it's material."
 *
 * Three parts, drawn every frame on a 2D canvas with additive light (as JARVIS's orb: orb.ts, brain-orb-review):
 *  - the sphere: a shell of particles joined to their nearest neighbours. Always drawn; only its density changes.
 *  - the core: the activity inside. Its "core mode" decides its shape: 'nexus' (JARVIS's living core: a moving cloud of
 *    points re-linked to near neighbours, brain-orb-review/source/living-core.ts) or 'mark' (the points form a traced
 *    mark, such as the AAIE logo). morph (0..1) moves between them.
 *  - the filaments: curves from the core to the sphere's surface with light flowing outward along them, the sphere's gas.
 *
 * DeniceOrb.create(canvas) -> { draw(look, seconds) }. The canvas is square; the orb and its light stay inside it.
 * look: { radius 0..1 (of the slot), density 0..1 (sphere: lighter..heavier), core 0..1 (core size, of the sphere),
 *         filaments 0..1 (their light), morph 0..1 (nexus..mark), mark [{x, y, c}] (x, y in -1..1; c a CSS rgb triple),
 *         jitter 0..1 (an abrupt internal shake and flicker), fade 0..1 (overall light), still bool (no drift: reduced motion) }.
 */
(function () {
  'use strict';
  const NS = 1500, NF = 28, FS = 26, NC = 2400, BLUE = [76, 168, 232], CORE = [216, 243, 255];

  function fib(n, i) {
    const y = 1 - (i + 0.5) / n * 2, r = Math.sqrt(1 - y * y), th = i * 2.399963;
    return [Math.cos(th) * r, y, Math.sin(th) * r];
  }
  /** A seeded random, so every orb is the same orb. */
  function rng(seed) { let s = seed >>> 0; return () => ((s = (s * 1664525 + 1013904223) >>> 0) / 4294967296); }

  function create(canvas) {
    const ctx = canvas.getContext('2d'), rand = rng(11);
    // The sphere: a shell with a little depth; each point linked to its two nearest neighbours (made once).
    const shell = [], links = [];
    for (let i = 0; i < NS; i++) { const p = fib(NS, i), k = 0.94 + rand() * 0.06; shell.push([p[0] * k, p[1] * k, p[2] * k]); }
    for (let i = 0; i < NS; i += 2) {
      let a = -1, b = -1, da = 9, db = 9;
      for (let j = 0; j < NS; j++) {
        if (j === i) continue;
        const d = (shell[i][0] - shell[j][0]) ** 2 + (shell[i][1] - shell[j][1]) ** 2 + (shell[i][2] - shell[j][2]) ** 2;
        if (d < da) { db = da; b = a; da = d; a = j; } else if (d < db) { db = d; b = j; }
      }
      links.push([i, a], [i, b]);
    }
    // The filaments: from the core out to the surface, bending on the way (as the review's core-to-surface branches).
    const fils = [];
    for (let i = 0; i < NF; i++) {
      const end = fib(NF, i), side = [end[1] * 0.35, -end[0] * 0.35, end[2] * 0.2];
      fils.push({ end, side, speed: 0.35 + rand() * 0.35, phase: rand() });
    }
    // The core's points: each has a place in the nexus and a stagger for the morph.
    const core = [];
    for (let i = 0; i < NC; i++) core.push({ stagger: rand() * 0.35, j: [rand() - 0.5, rand() - 0.5, rand() - 0.5] });
    const P = new Float32Array(NC * 3), S = new Float32Array(NS * 3);

    function draw(look, seconds) {
      const W = canvas.width, c = W / 2, L = Object.assign({ radius: 1, density: 0.4, core: 0.2, filaments: 1, morph: 0, mark: null, jitter: 0, fade: 1, still: false }, look);
      const t = L.still ? 0 : seconds, J = L.jitter;
      // Jitter: the whole orb is knocked about and its light flickers, frame by frame, as power switching on.
      const flick = J > 0.05 ? (Math.random() < 0.35 * J ? 0.25 : 1) * (1 + (Math.random() - 0.5) * 0.6 * J) : 1;
      const R = W * 0.46 * L.radius * (1 + (Math.random() - 0.5) * 0.14 * J);
      const ox = c + (Math.random() - 0.5) * W * 0.05 * J, oy = c + (Math.random() - 0.5) * W * 0.05 * J;
      const shake = () => (Math.random() - 0.5) * R * 0.16 * J;
      const light = Math.max(0, Math.min(1, L.fade)) * flick;
      ctx.clearRect(0, 0, W, W);
      if (light <= 0.001) return;
      ctx.globalCompositeOperation = 'lighter';
      const rgba = (c3, a) => 'rgba(' + c3[0] + ',' + c3[1] + ',' + c3[2] + ',' + Math.max(0, Math.min(1, a)).toFixed(3) + ')';
      const ay = t * 0.12, ax = 0.35, cy = Math.cos(ay), sy = Math.sin(ay), cxr = Math.cos(ax), sxr = Math.sin(ax);
      const rot = (x, y, z) => { const x1 = x * cy + z * sy, z1 = -x * sy + z * cy; return [x1, y * cxr - z1 * sxr, y * sxr + z1 * cxr]; };
      const proj = (p, r) => { const k = 1 / (1 - p[2] * 0.18); return [ox + p[0] * r * k, oy + p[1] * r * k, p[2]]; };

      // 1. The sphere: always there. Denser = more light in each point and in the links.
      const dens = 0.15 + 0.85 * L.density;
      ctx.strokeStyle = rgba(BLUE, 0.1 * dens * light); ctx.lineWidth = Math.max(1, W / 900);
      for (let i = 0; i < NS; i++) {
        const q = proj(rot(shell[i][0], shell[i][1], shell[i][2]), R);
        S[i * 3] = q[0] + (J ? shake() * 0.4 : 0); S[i * 3 + 1] = q[1] + (J ? shake() * 0.4 : 0); S[i * 3 + 2] = q[2];
      }
      ctx.beginPath();
      for (const [a, b] of links) { ctx.moveTo(S[a * 3], S[a * 3 + 1]); ctx.lineTo(S[b * 3], S[b * 3 + 1]); }
      ctx.stroke();
      const ps = W / 420 * (0.6 + 0.6 * L.density);
      for (let i = 0; i < NS; i++) {
        const z = S[i * 3 + 2], a = (0.25 + 0.6 * dens) * (0.45 + 0.55 * (z + 1) / 2) * light;
        ctx.fillStyle = rgba(BLUE, a); ctx.fillRect(S[i * 3] - ps / 2, S[i * 3 + 1] - ps / 2, ps, ps);
      }

      // 2. The filaments: the sphere's gas, flowing out from the core.
      const fl = L.filaments * light;
      if (fl > 0.01) {
        for (const f of fils) {
          const pts = [];
          for (let k = 0; k <= FS; k++) {
            const u = k / FS, b = 3 * u * (1 - u);   // a gentle bend in the middle of each filament
            const x = f.end[0] * u + f.side[0] * b * 0.5, y = f.end[1] * u + f.side[1] * b * 0.5, z = f.end[2] * u + f.side[2] * b * 0.5;
            const q = proj(rot(x, y, z), R * 0.95); pts.push([q[0] + (J ? shake() * 0.5 : 0), q[1] + (J ? shake() * 0.5 : 0), u]);
          }
          ctx.strokeStyle = rgba(BLUE, 0.22 * fl); ctx.lineWidth = Math.max(1, W / 700);
          ctx.beginPath(); pts.forEach((p, k) => (k ? ctx.lineTo(p[0], p[1]) : ctx.moveTo(p[0], p[1]))); ctx.stroke();
          // Light moving outward along it.
          const head = ((L.still ? 0.5 : t * f.speed) + f.phase) % 1;
          for (const p of pts) {
            const d = Math.abs(p[2] - head), a = Math.max(0, 1 - d * 7) * 0.8 * fl;
            if (a > 0.02) { const s = W / 300; ctx.fillStyle = rgba(CORE, a); ctx.fillRect(p[0] - s / 2, p[1] - s / 2, s, s); }
          }
        }
      }

      // 3. The core: the nexus, or the mark, or on the way between.
      const cr = R * L.core, mark = L.mark, ms = R * 0.86;
      for (let i = 0; i < NC; i++) {
        const ph = i * 2.39996 + t * (0.6 + 0.18 * Math.sin(i)), u = (i + 0.5) / NC, zz = 2 * u - 1, rr = Math.sqrt(1 - zz * zz);
        const r = 0.25 + 0.75 * (0.5 + 0.5 * Math.sin(i * 1.7 + t * 0.9));
        const n = rot(r * rr * Math.cos(ph) + 0.08 * Math.sin(t * 2.1 + i * 0.13), r * rr * Math.sin(ph) + 0.08 * Math.cos(t * 1.7 + i * 0.17), r * zz);
        let x = ox + n[0] * cr, y = oy + n[1] * cr;
        let m = 0;
        if (mark && L.morph > 0) {
          const g = mark[i % mark.length];
          m = Math.max(0, Math.min(1, (L.morph - core[i].stagger) / (1 - 0.35)));
          m = m * m * (3 - 2 * m);
          x += (ox + g.x * ms - x) * m; y += (oy + g.y * ms - y) * m;
        }
        if (J) { x += shake(); y += shake(); }
        P[i * 3] = x; P[i * 3 + 1] = y; P[i * 3 + 2] = m;
      }
      // Near links inside the nexus (living-core.ts: re-formed every frame), fading out as the mark forms.
      ctx.strokeStyle = rgba([205, 238, 255], 0.22 * light * (1 - L.morph)); ctx.lineWidth = Math.max(1, W / 1000);
      ctx.beginPath();
      for (let i = 0; i < 600; i += 2) {
        let best = -1, bd = (cr * 0.25) ** 2;
        for (let j = i + 1; j < Math.min(600, i + 22); j++) { const d = (P[i * 3] - P[j * 3]) ** 2 + (P[i * 3 + 1] - P[j * 3 + 1]) ** 2; if (d < bd) { bd = d; best = j; } }
        if (best >= 0) { ctx.moveTo(P[i * 3], P[i * 3 + 1]); ctx.lineTo(P[best * 3], P[best * 3 + 1]); }
      }
      ctx.stroke();
      const cs = W / 340;
      for (let i = 0; i < NC; i++) {
        const m = P[i * 3 + 2], g = mark ? mark[i % mark.length] : null;
        const col = g && m > 0 ? [0, 1, 2].map((k) => Math.round(CORE[k] + (g.c[k] - CORE[k]) * m)) : CORE;
        const pulse = 0.45 + 0.55 * Math.pow(0.5 + 0.5 * Math.sin(t * 3 - i * 0.3), 2);
        const a = (0.45 * (1 - m) * pulse + 0.85 * m) * light;
        const s = cs * (1 + m * 0.5);
        ctx.fillStyle = rgba(col, a); ctx.fillRect(P[i * 3] - s / 2, P[i * 3 + 1] - s / 2, s, s);
      }
      // The core's centre light (JARVIS: radius 1.2 of 30, #d8f3ff, halo 2.2x at .25), dimmed while the mark shows.
      const cl = (1 - L.morph * 0.85) * light, c0 = R * 0.045;
      ctx.fillStyle = rgba(CORE, 0.25 * cl); ctx.beginPath(); ctx.arc(ox, oy, c0 * 2.2, 0, Math.PI * 2); ctx.fill();
      ctx.fillStyle = rgba(CORE, cl); ctx.beginPath(); ctx.arc(ox, oy, c0, 0, Math.PI * 2); ctx.fill();
      ctx.globalCompositeOperation = 'source-over';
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
    // Shuffle (seeded) so every part of the mark draws from every part of the core.
    const r = rng(3);
    for (let i = out.length - 1; i > 0; i--) { const j = Math.floor(r() * (i + 1)); [out[i], out[j]] = [out[j], out[i]]; }
    return out;
  }

  window.DeniceOrb = { create, readMark };
})();
