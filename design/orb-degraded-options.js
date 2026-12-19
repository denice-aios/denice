/* Orb: a stronger Degraded. The decided idle orb (orb-planet.js) is drawn into a hidden WebGL canvas; each frame this page
 * copies it into the visible canvas and applies Degraded the way Denice does (OrbJerk.cs, OrbAmber.cs): the picture is cut
 * into straight slices across a random angle, some slices are shoved along that angle, and lines break where they cross a
 * slice edge. Today's numbers: slices 1.8 to 8 orb units thick, 40% of slices shoved, shove 0.35 x 3 = 1.05 units (55% to
 * 100% of it, either way), the crust's radius 25.5 units. 4 shoves a second, each held its whole 0.25 s, back to back.
 * Amber: 72 of every 100 points blend to amber and brighten (approximated here by an amber-filtered copy over the blue). */
(function () {
  'use strict';
  const { h } = DeniceUI;
  const SPHERE_MAX = 30.5, FILL = 0.95;
  const NORMAL = 1.0, FADE = 1 / 3, HELD = 3 - (2 / 3), LOOP = NORMAL + FADE + HELD + FADE;
  const SLOT = 0.25;

  const OPTIONS = {
    today: { label: 'Today', share: 0.4, thin: 1.8, thick: 8, drop: false, split: false,
      text: 'What Denice draws now: 40% of the slices shoved, slices 1.8 to 8 units thick (the orb is 51 across).' },
    more: { label: '1. More slices move', share: 0.8, thin: 1.8, thick: 8, drop: false, split: false,
      text: '80% of the slices shoved instead of 40%. Same slices, same distance: more of the orb is torn at once.' },
    thicker: { label: '2. Thicker slices', share: 0.4, thin: 6, thick: 14, drop: false, split: false,
      text: 'Slices 6 to 14 units thick instead of 1.8 to 8: fewer, wider bands, so each tear moves a bigger chunk.' },
    both: { label: '1 + 2', share: 0.8, thin: 6, thick: 14, drop: false, split: false,
      text: 'Both: 80% of the slices shoved, and slices 6 to 14 units thick.' },
    drop: { label: '3. Drop-outs', share: 0.4, thin: 1.8, thick: 8, drop: true, split: false,
      text: 'Today, plus one or two of the shoved slices go dark for their shove, like a bad signal.' },
    split: { label: '4. Colour split', share: 0.4, thin: 1.8, thick: 8, drop: false, split: true,
      text: 'Today, plus each shoved slice leaves a faint blue copy behind where it was, offset from the amber one, like a glitching screen.' },
  };
  const SIZES = { '0.35': 0.35, '0.7': 0.7, '1.0': 1.0 };

  let option = OPTIONS.today, size = 0.35;

  // Seeded noise, the same for a given shove, so a shove holds still for its whole slot.
  function unit(x) { const s = Math.sin(x * 12.9898) * 43758.5453; return s - Math.floor(s); }

  const hidden = document.getElementById('orb'), view = document.getElementById('view');
  const orb = DeniceOrbPlanet.create(hidden);
  orb.set('decided');
  const ctx = view.getContext('2d');
  const amber = document.createElement('canvas'), actx = amber.getContext('2d');
  const start = performance.now();

  function phase(t) {
    const u = t % LOOP;
    if (u < NORMAL) return { amber: 0, on: false, since: 0, name: 'Normal' };
    const d = u - NORMAL;
    const e = (x) => 0.5 - 0.5 * Math.cos(Math.PI * Math.min(1, Math.max(0, x)));
    if (d < FADE) return { amber: e(d / FADE), on: true, since: d, name: 'Degraded: going in' };
    if (d < FADE + HELD) return { amber: 1, on: true, since: d, name: 'Degraded: held' };
    return { amber: 1 - e((d - FADE - HELD) / FADE), on: d < FADE + HELD + FADE - 0.001, since: d, name: 'Degraded: coming out' };
  }

  function paint(source, k, w) {
    // One copy of the orb with its slices shoved: per slice, clip the band and draw the source moved along the angle.
    const p = phase((performance.now() - start) / 1000);
    ctx.save();
    ctx.globalCompositeOperation = 'source-over';
    if (!p.on) { ctx.drawImage(source, 0, 0); ctx.restore(); return p; }
    const shove = Math.floor(p.since / SLOT) + Math.floor((performance.now() - start) / 1000 / LOOP) * 97;
    const deg = (25 + 40 * unit(shove + 0.53)) * (unit(shove + 0.91) < 0.5 ? -1 : 1), a = deg * Math.PI / 180;
    const thickness = (option.thin + (option.thick - option.thin) * unit(shove + 0.71)) * k;
    const offset = unit(shove * 31.7 + 0.19) * thickness, cx = w / 2, cy = w / 2, reach = w;
    const darkA = Math.floor(unit(shove + 0.37) * 1000), darkB = Math.floor(unit(shove + 0.43) * 1000);
    let shovedIndex = 0;
    for (let s = -Math.ceil(reach / thickness) - 1; s <= Math.ceil(reach / thickness) + 1; s++) {
      const from = s * thickness - offset;
      const moved = unit(s * 3.17 + shove * 31.7) < option.share;
      const r = unit(s * 5.91 + shove * 31.7 + 0.3) * 2 - 1;
      const by = moved ? size * 3 * k * (r < 0 ? -1 : 1) * (0.55 + 0.45 * Math.abs(r)) : 0;
      ctx.save();
      ctx.translate(cx, cy); ctx.rotate(a);
      ctx.beginPath(); ctx.rect(-reach, from, reach * 2, thickness); ctx.clip();
      if (moved && option.split) {
        ctx.save(); ctx.globalAlpha = 0.45; ctx.filter = 'hue-rotate(160deg) saturate(1.6)';
        ctx.translate(-by * 0.6, 0); ctx.rotate(-a); ctx.translate(-cx, -cy); ctx.drawImage(source, 0, 0); ctx.restore();
      }
      const dark = moved && option.drop && (shovedIndex % 997 === darkA % 7 || shovedIndex % 997 === darkB % 9);
      if (moved) shovedIndex++;
      if (!dark) { ctx.translate(by, 0); ctx.rotate(-a); ctx.translate(-cx, -cy); ctx.drawImage(source, 0, 0); }
      ctx.restore();
    }
    ctx.restore();
    return p;
  }

  function tick() {
    if (hidden.style.width !== view.clientWidth + 'px') { hidden.style.width = view.clientWidth + 'px'; hidden.style.height = view.clientWidth + 'px'; }
    const w = hidden.width;
    if (w > 0) {
      if (view.width !== w) { view.width = w; view.height = w; amber.width = w; amber.height = w; }
      const k = (w / 2) * FILL / SPHERE_MAX;   // pixels per orb unit
      const p0 = phase((performance.now() - start) / 1000);
      // The amber copy: the orb filtered toward amber and brightened, laid over 72% (OrbAmber's share).
      actx.clearRect(0, 0, w, w);
      actx.filter = 'none'; actx.globalAlpha = 1; actx.drawImage(hidden, 0, 0);
      if (p0.amber > 0) {
        actx.globalAlpha = 0.72 * p0.amber;
        actx.filter = 'sepia(1) saturate(2.2) hue-rotate(-8deg) brightness(1.35)';
        actx.drawImage(hidden, 0, 0);
        actx.filter = 'none'; actx.globalAlpha = 1;
      }
      ctx.fillStyle = 'rgb(5,8,18)'; ctx.fillRect(0, 0, w, w);
      const p = paint(amber, k, w);
      document.getElementById('state').textContent = p.name;
    }
    requestAnimationFrame(tick);
  }
  requestAnimationFrame(tick);

  const what = document.getElementById('what');
  function describe() {
    what.replaceChildren(
      h('p', { text: option.text }),
      h('p', { class: 'pg-soft', text: 'Size ' + size + ' (today 0.35): each shoved slice moves ' + (size * 3).toFixed(2) + ' units, about ' + Math.round(size * 3 / 25.5 * 100) + '% of the crust\'s radius, either way.' }));
  }
  DesignPages.Picker(document.getElementById('options'), Object.entries(OPTIONS).map(([key, o]) => [key, o.label]), 'today', (v) => { option = OPTIONS[v]; describe(); }, 'Option');
  DesignPages.Picker(document.getElementById('sizes'), Object.keys(SIZES).map((s) => [s, 'Size ' + s]), '0.35', (v) => { size = SIZES[v]; describe(); }, 'Size');
  describe();
})();
