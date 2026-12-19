/* The orb's shell as a planet (orb-planet.html): Denice's idle orb, ported from its C# renderer
 * (src/Denice.Desktop/Frames: OrbParticles, OrbScene, OrbBody, OrbRig, OrbSkin, OrbMotionBake, BootShow), drawn with WebGL,
 * and the planet versions of its shell. Only the shell changes; the core is drawn exactly as Denice draws it.
 *
 * Denice's numbers, as the C# has them:
 *  - sphere 4,000 particles (radius sqrt(u) x 25, seed 11), each with its life wave; crust 5,200 points on a fibonacci
 *    shell at 25.5 x (0.97..1), every second one linked to its two nearest; filaments: every third particle's stored pairs,
 *    drawn while nearer than 8, at most 8,000.
 *  - the shell rig: 64 primaries (fibonacci shells of 8, 20, 36 at radius 8, 17, 25.5), 2 secondaries each, keyframes 10
 *    frames apart on the idle ring of 10, 100 routes per step, each point tied to its 4 nearest control points. Baked here
 *    exactly as OrbMotionBake bakes it (seed 31, routes seed 48), so it is the motion in orb-motion.bin.
 *  - the walk: a new step every 10 frames, each with a route drawn at random (seed 23).
 *  - the shell turns once in 90 s; the breath moves the orb toward the camera and away (sin(t x 0.12) x 2).
 *  - camera: fov 45, fill .95, nearest z 10, sphere max 30; idle look: density .5, filaments .15, core 0.
 *
 * DeniceOrbPlanet.create(canvas) -> { set(look), look() } where look is one of LOOKS' keys. */
(function () {
  'use strict';
  // ── Denice's constants (OrbScene, OrbParticles, OrbBody, OrbRig, OrbMotionBake, OrbGraph) ──
  const SPHERE = 4000, CRUST = 5200, CRUST_R = 25.5, SEED = 11;
  const SPHERE_MAX = 30, MARGIN = 0.5, NEAREST_Z = 10, FILL = 0.95, FOV = 45 * Math.PI / 180;
  const FIT_SINE = Math.sin(Math.atan(FILL * Math.tan(FOV / 2))), CAMERA_Z = NEAREST_Z + (SPHERE_MAX + MARGIN) / FIT_SINE;
  const MAX_FILAMENTS = 8000, FILAMENT_REACH = 8, CANDIDATE_REACH = 8 + 2 * 1.7320508 + 3;
  const LIFE_X = 0.30, LIFE_Y = 0.36, LIFE_Z = 0.33;
  const KEY_SECONDS = 10 / 60, SAMPLES = 5, SEGMENTS = SAMPLES + 1, SEG_SECONDS = KEY_SECONDS / SEGMENTS;
  const IDLE_KEYS = 10, RING_FRAMES = 100, ROUTES = 100, CORE_ROUTES = 10, SHELL_SEED = 31, ROUTE_SEED = 17;
  const SECOND_HARMONIC = 0.4, ROUTE_SPREAD = 0.5, ROUTE_FLOOR = 0.05, TIES = 4, SECONDARIES = 2, WALK_SEED = 23;
  const SHELL_SHELLS = [[8, 8], [20, 17], [36, 25.5]];
  const EDGES_BEFORE_RING = 29;   // the lead-in's 12 steps, the mark's loop, the jitter's 16 steps (OrbMotionBake.Chain)
  const BLUE = [76, 168, 232], CORE_LIGHT = [216, 243, 255], GROUND = [5, 8, 18];
  const DENSITY = 0.5, FILAMENTS = 0.15;   // OrbLook.Idle

  /* The looks. current: Denice now (turn 90 s about an upright axis, breath, crust on the rig). The shell (decided: edge
   * locked, ball kept, light): planet: every shell point keeps its distance from the centre; layer false: the sphere's
   * particles still fill the ball; light: the fixed light's ambient share and terminator (smoothstep from..to of the
   * facing), on the crust only; rigid: the crust turns as one body (no rig drift); markings: the crust's fixed light and
   * dark patches, carried round with it; tilt: the turn's axis leans; turn: seconds for one turn; swell: a slow, tiny,
   * uniform swell of the whole shell. The core (the disc, and the sphere's points inside CORE_IN) never turns. */
  /* finish (Tim agreed, "I agree with all"): rim: the limb's glow (lit side, shadow side); light: a strong day and night with
   * a clear terminator (lit side up to `peak`); fog: the inside fog dimmed to `fog` beyond the core's glow; links: the
   * crust's links' share; depth: far points dimmer and smaller; softCore: the core disc blended into its glow. */
  const SHELL = { planet: true, layer: false, rigid: true, varied: true, markings: true, tilt: true, light: { ambient: 0.07, from: -0.12, to: 0.22, peak: 1.7 },
    finish: { surface: 0.45, dot: 1.5, rim: 0.6, rimPower: 16, rimNight: 0.35, fog: 0.3, fogFrom: 6, fogTo: 18, links: 0.2, depthLight: 0.3, depthSize: 0.6, softCore: true } };
  /* The crust's options, all at the decided turn (Tim: "LOOK the spin shoudl be about 25s / revolution."): dense: twice
   * the crust's points, brighter by `gain`; continents: large light and dark regions instead of the soft patches; haze: a
   * thin bright haze just outside the edge, with a stronger day and night (its own light). */
  const LOOKS = {
    current: { planet: false, turn: 90, breath: true },
    dots: Object.assign({ turn: 25 }, SHELL),
    dense: Object.assign({ turn: 25, dense: true, gain: 1.25 }, SHELL),
    continents: Object.assign({ turn: 25, continents: true }, SHELL),
    haze: Object.assign({}, SHELL, { turn: 25, haze: true, light: { ambient: 0.03, from: -0.04, to: 0.08, peak: 1.8 } }),
  };
  const HAZE = 360;
  /* The flow's light (Tim: "how you are constructing the lines is still to dot based" and "the thinkness shoudl shift"):
   * each particle drawn only as its trail, a long exposure: one soft ribbon along its recent path, corners and all,
   * brightest at its head and fading behind; its width changes along it and over time (two slow waves of its own), and
   * where trails run together their light adds into one thicker thread. RIBBON: the ribbon's half-width in points. */
  const FLOW_LIGHT = 0.5, RIBBON = 0.9, STRAY_LIGHT = 1.25;
  /* The fog as a flow (Tim: "THE CORE is the engine that is feeding the crust and everythign else on the screen... IT is
   * FEEDING it ... THE particles are moving from the core OUT TO THE crust."): each of the 4,000 fog particles leaves the
   * core, travels out to the crust and is taken in there (the crust brightens a little where it lands), then leaves the
   * core again. Its path follows slowly drifting currents, so particles gather into streams that curve, merge and part;
   * nothing is drawn but the particles and their short fading trails. Each option has the decided crust C and turn. */
  const FOG = Object.assign({ turn: 25, continents: true }, SHELL);
  /* currents: how many drifting stream centres; focus: how tightly a stream gathers (higher, thinner); pull: how fast a
   * particle turns toward its stream (per second); loose: the share of particles that hardly gather (stragglers); surge:
   * how far the birth rate swells and eases (0: steady), once every surgeSeconds; light: the trails' light. */
  const FLOWS = {
    steady: { seed: 901, currents: 14, focus: 9, pull: 1.4, loose: 0.25, surge: 0, light: 1 },
    surging: { seed: 901, currents: 14, focus: 9, pull: 1.4, loose: 0.25, surge: 0.85, surgeSeconds: 5, light: 1 },
    few: { seed: 902, currents: 8, focus: 14, pull: 2.4, loose: 0.15, surge: 0, light: 1.1 },
    many: { seed: 903, currents: 48, focus: 30, pull: 1.9, loose: 0.1, surge: 0, light: 0.9 },
  };
  Object.assign(LOOKS, {
    flowA: Object.assign({ flow: FLOWS.steady }, FOG),
    flowB: Object.assign({ flow: FLOWS.surging }, FOG),
    flowC: Object.assign({ flow: FLOWS.few }, FOG),
    flowD: Object.assign({ flow: FLOWS.many }, FOG),
    /* The idle core's options (Tim: "I think we need a better idle core... NOT somethign that replaces active but
     * somethign." and "None of those work well enough with the 'fog'"), each with the decided fog (Tim: "Great many fine
     * curents looks good..."), each made of the fog's own ribbons: converge (the flow's own densest, hottest tangle at
     * the centre), knot (coiled ribbons the currents unwind from), roots (a soft ball of short ribbon roots, every
     * current leaving from one), heart (converge, swelling as the core sends out more). No disc, no ring, no dot. */
    coreA: Object.assign({ flow: FLOWS.many, core: 'converge' }, FOG),
    coreB: Object.assign({ flow: FLOWS.many, core: 'knot' }, FOG),
    coreC: Object.assign({ flow: FLOWS.many, core: 'roots' }, FOG),
    coreD: Object.assign({ flow: FLOWS.many, core: 'heart' }, FOG),
    // every decision together (Tim: "Feeding heart looks the best.")
    decided: Object.assign({ flow: FLOWS.many, core: 'heart' }, FOG),
  });
  // the fog turns with the orb, about the crust's axis, a bit slower, so it reads as depth inside the turning globe
  const FOG_TURN = 38;
  const TILT_Z = -0.30, TILT_X = 0.38;   // the axis leans about 17 degrees right and 22 degrees toward you
  const CORE_IN = 10, CORE_OUT = 15;    // sphere points inside 10 stay with the core; outside 15 turn fully with the shell
  const SWELL = 0.012, SWELL_SECONDS = 16;   // +-1.2% of the shell's radius, once in 16 s
  const LIGHT = (() => { const v = [-0.72, 0.5, 0.48], n = Math.hypot(...v); return v.map((c) => c / n); })();   // upper left, toward you
  const LAYER_IN = 22.5, LAYER_OUT = 24.5;

  /** SeededRandom: mulberry32, as Denice draws it. */
  function rng(seed) {
    let a = seed >>> 0;
    const next = () => { a = (a + 0x6D2B79F5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
    next.centered = () => next() - 0.5;
    return next;
  }
  const smooth = (x) => { const u = Math.min(1, Math.max(0, x)); return u * u * (3 - 2 * u); };

  /** OrbNearest.Find: the k points nearest a place, nearest first, ties in the points' order. */
  function nearest(points, x, y, z, skip, k) {
    const found = new Int32Array(k).fill(-1), dist = new Float64Array(k).fill(Number.MAX_VALUE), n = points.length / 3;
    for (let p = 0; p < n; p++) {
      if (p === skip) continue;
      const dx = x - points[p * 3], dy = y - points[p * 3 + 1], dz = z - points[p * 3 + 2], away = dx * dx + dy * dy + dz * dz;
      if (away >= dist[k - 1]) continue;
      for (let r = 0; r < k; r++) if (away < dist[r]) {
        for (let l = k - 1; l > r; l--) { dist[l] = dist[l - 1]; found[l] = found[l - 1]; }
        dist[r] = away; found[r] = p; break;
      }
    }
    return { found, dist };
  }

  /** OrbParticles: the sphere's ball, each particle's phase, the crust and its links (seed 11, in Denice's order). */
  function particles() {
    const r = rng(SEED), rest = new Float64Array(SPHERE * 3), shell = new Float64Array(SPHERE * 3), phase = new Float64Array(SPHERE);
    for (let i = 0; i < SPHERE; i++) {
      const th = r() * Math.PI * 2, ph = Math.acos(2 * r() - 1), u = Math.pow(r(), 0.5), d = [Math.sin(ph) * Math.cos(th), Math.sin(ph) * Math.sin(th), Math.cos(ph)];
      const layer = LAYER_IN + (LAYER_OUT - LAYER_IN) * u;   // the planet's layer: the same direction, just under the crust
      for (let a = 0; a < 3; a++) { rest[i * 3 + a] = u * 25 * d[a]; shell[i * 3 + a] = layer * d[a]; }
      phase[i] = r() * 1000;
    }
    const crust = new Float64Array(CRUST * 3);
    for (let i = 0; i < CRUST; i++) {
      const y = 1 - (i + 0.5) / CRUST * 2, ring = Math.sqrt(1 - y * y), th = i * 2.399963, k = CRUST_R * (0.97 + r() * 0.03);
      crust[i * 3] = Math.cos(th) * ring * k; crust[i * 3 + 1] = y * k; crust[i * 3 + 2] = Math.sin(th) * ring * k;
    }
    const links = new Int32Array(CRUST * 2);
    for (let i = 0; i < CRUST; i += 2) {
      const { found } = nearest(crust, crust[i * 3], crust[i * 3 + 1], crust[i * 3 + 2], i, 2);
      links[i * 2] = i; links[i * 2 + 1] = found[0]; links[i * 2 + 2] = i; links[i * 2 + 3] = found[1];
    }
    return { rest, shell, phase, crust, links };
  }

  /** The shell rig on the idle ring, baked as OrbMotionBake bakes it, and evaluated as OrbRig evaluates it. */
  function shellRig() {
    const prim = [];
    for (const [count, radius] of SHELL_SHELLS) for (let i = 0; i < count; i++) {
      const y = 1 - (i + 0.5) / count * 2, ring = Math.sqrt(1 - y * y);
      prim.push(Math.fround(Math.cos(i * 2.399963) * ring * radius), Math.fround(y * radius), Math.fround(Math.sin(i * 2.399963) * ring * radius));
    }
    const primaryRest = Float32Array.from(prim), pose = primaryRest.length, primaries = pose / 3;
    const secondaryOf = new Int32Array(primaries * SECONDARIES);
    for (let p = 0; p < primaries; p++) secondaryOf.set(nearest(primaryRest, primaryRest[p * 3], primaryRest[p * 3 + 1], primaryRest[p * 3 + 2], p, SECONDARIES).found, p * SECONDARIES);
    const second = (v) => {
      for (let s = 0; s < secondaryOf.length; s++) {
        const pt = Math.floor(s / SECONDARIES) * 3, other = secondaryOf[s] * 3, at = pose + s * 3;
        for (let a = 0; a < 3; a++) v[at + a] = (2 / 3) * v[pt + a] + (1 / 3) * v[other + a];
      }
    };
    const controlRest = new Float32Array(pose * (1 + SECONDARIES)); controlRest.set(primaryRest); second(controlRest);

    // Keyframes: each primary's slow field (two sines over the ring) at the ring's keyframes; the ring's reach is 1.
    const kr = rng(SHELL_SEED), reach = new Float64Array(pose * 2), phase = new Float64Array(pose * 2);
    for (let a = 0; a < reach.length; a++) { reach[a] = (0.5 + 0.5 * kr()) * (a % 2 === 0 ? 1 : SECOND_HARMONIC); phase[a] = kr() * Math.PI * 2; }
    const poses = [], tangents = [];
    for (let k = 0; k < IDLE_KEYS; k++) {
      const angle = 2 * Math.PI * ((k * 10) % RING_FRAMES) / RING_FRAMES, p = new Float64Array(pose);
      for (let a = 0; a < pose; a++) p[a] = reach[a * 2] * Math.sin(angle + phase[a * 2]) + reach[a * 2 + 1] * Math.sin(2 * angle + phase[a * 2 + 1]);
      poses.push(p);
    }
    for (let k = 0; k < IDLE_KEYS; k++) {
      const b = poses[(k + IDLE_KEYS - 1) % IDLE_KEYS], f = poses[(k + 1) % IDLE_KEYS], t = new Float64Array(pose);
      for (let a = 0; a < pose; a++) t[a] = (f[a] - b[a]) / (2 * KEY_SECONDS);
      tangents.push(t);
    }
    // Routes: the bake's route draws for the steps before the ring are skipped (4 draws per primary per route).
    const rr = rng(ROUTE_SEED + SHELL_SEED);
    for (let n = EDGES_BEFORE_RING * ROUTES * primaries * 4; n > 0; n--) rr();
    const samples = new Float32Array(IDLE_KEYS * ROUTES * SAMPLES * pose);
    let at = 0;
    for (let k = 0; k < IDLE_KEYS; k++) {
      const from = poses[k], to = poses[(k + 1) % IDLE_KEYS], ft = tangents[k], tt = tangents[(k + 1) % IDLE_KEYS];
      for (let route = 0; route < ROUTES; route++) {
        for (let p = 0; p < pose; p += 3) {
          const step = [0, 1, 2].map((a) => to[p + a] - from[p + a]), bow = [rr.centered(), rr.centered(), rr.centered()];
          const travel = Math.hypot(...step);
          if (travel > 1e-9) { const along = (bow[0] * step[0] + bow[1] * step[1] + bow[2] * step[2]) / (travel * travel); for (let a = 0; a < 3; a++) bow[a] -= along * step[a]; }
          const len = Math.hypot(...bow), rch = (ROUTE_SPREAD * travel + ROUTE_FLOOR) * (0.5 + 0.5 * rr()) / Math.max(len, 1e-9);
          for (let s = 0; s < SAMPLES; s++) {
            const u = (s + 1) / SEGMENTS, u2 = u * u, u3 = u2 * u, side = rch * Math.sin(Math.PI * u);
            const h00 = 2 * u3 - 3 * u2 + 1, h10 = (u3 - 2 * u2 + u) * KEY_SECONDS, h01 = -2 * u3 + 3 * u2, h11 = (u3 - u2) * KEY_SECONDS;
            for (let a = 0; a < 3; a++) { const i = p + a; samples[at + s * pose + i] = h00 * from[i] + h10 * ft[i] + h01 * to[i] + h11 * tt[i] + bow[a] * side; }
          }
        }
        at += SAMPLES * pose;
      }
    }
    const keyPose = Float32Array.from(poses.flatMap((p) => Array.from(p))), keyTangent = Float32Array.from(tangents.flatMap((t) => Array.from(t)));

    /** OrbRig.Evaluate on ring step k (route, seconds into it): every control point's displacement. */
    function evaluate(k, route, seconds, out) {
      const from = k * pose, to = ((k + 1) % IDLE_KEYS) * pose, first = (k * ROUTES + route) * SAMPLES * pose;
      const point = (i, a) => (i === 0 ? keyPose[from + a] : i === SEGMENTS ? keyPose[to + a] : samples[first + (i - 1) * pose + a]);
      const t = Math.min(1, Math.max(0, seconds / KEY_SECONDS)) * SEGMENTS, seg = Math.min(Math.floor(t), SEGMENTS - 1), s = t - seg, s2 = s * s, s3 = s2 * s;
      const h00 = 2 * s3 - 3 * s2 + 1, h10 = (s3 - 2 * s2 + s) * SEG_SECONDS, h01 = -2 * s3 + 3 * s2, h11 = (s3 - s2) * SEG_SECONDS;
      for (let a = 0; a < pose; a++) {
        const p0 = point(seg, a), p1 = point(seg + 1, a);
        const m0 = seg === 0 ? keyTangent[from + a] : (p1 - point(seg - 1, a)) / (2 * SEG_SECONDS);
        const m1 = seg + 1 === SEGMENTS ? keyTangent[to + a] : (point(seg + 2, a) - p0) / (2 * SEG_SECONDS);
        out[a] = h00 * p0 + h10 * m0 + h01 * p1 + h11 * m1;
      }
      second(out);
    }
    return { controlRest, evaluate, samples, keyPose, keyTangent, pose };
  }

  /** OrbSkin: each point tied to its 4 nearest control points, weighted 1 / (squared distance + 1). */
  function bind(rest, controlRest) {
    const n = rest.length / 3, control = new Int32Array(n * TIES), weight = new Float64Array(n * TIES);
    for (let i = 0; i < n; i++) {
      const { found, dist } = nearest(controlRest, rest[i * 3], rest[i * 3 + 1], rest[i * 3 + 2], -1, TIES);
      let total = 0;
      for (let t = 0; t < TIES; t++) { control[i * TIES + t] = found[t]; weight[i * TIES + t] = 1 / (dist[t] + 1); total += weight[i * TIES + t]; }
      for (let t = 0; t < TIES; t++) weight[i * TIES + t] /= total;
    }
    return (displacement, out) => {
      for (let i = 0; i < n; i++) {
        let x = rest[i * 3], y = rest[i * 3 + 1], z = rest[i * 3 + 2];
        for (let t = 0; t < TIES; t++) { const c = control[i * TIES + t] * 3, w = weight[i * TIES + t]; x += w * displacement[c]; y += w * displacement[c + 1]; z += w * displacement[c + 2]; }
        out[i * 3] = x; out[i * 3 + 1] = y; out[i * 3 + 2] = z;
      }
    };
  }

  /** OrbScene.FilamentCandidates: every third particle with each later third particle near enough to ever join. */
  function candidates(rest) {
    const pairs = [], reach = CANDIDATE_REACH * CANDIDATE_REACH;
    for (let i = 0; i < SPHERE; i += 3) for (let j = i + 3; j < SPHERE; j += 3) {
      const dx = rest[j * 3] - rest[i * 3], dy = rest[j * 3 + 1] - rest[i * 3 + 1], dz = rest[j * 3 + 2] - rest[i * 3 + 2];
      if (dx * dx + dy * dy + dz * dz < reach) pairs.push(i, j);
    }
    return Int32Array.from(pairs);
  }

  /** Moves each point back onto its own distance from the centre (the planet's locked edge): only along the surface. */
  function lockRadius(points, radius) {
    for (let i = 0; i < radius.length; i++) {
      const x = points[i * 3], y = points[i * 3 + 1], z = points[i * 3 + 2], k = radius[i] / Math.hypot(x, y, z);
      points[i * 3] = x * k; points[i * 3 + 1] = y * k; points[i * 3 + 2] = z * k;
    }
  }
  const radii = (points) => { const r = new Float64Array(points.length / 3); for (let i = 0; i < r.length; i++) r[i] = Math.hypot(points[i * 3], points[i * 3 + 1], points[i * 3 + 2]); return r; };

  /** The model: Denice's idle orb, or a planet look, placed for a time. Pure (no drawing), so it can be checked in Node. */
  function model() {
    const P = particles(), rig = shellRig(), walk = rng(WALK_SEED);
    const control = rig.controlRest.length;
    const lockedControl = (() => { const r = radii(rig.controlRest); return (d) => {
      // The planet's control points move only along their sphere: rest + displacement, put back at the rest's distance.
      for (let c = 0; c < r.length; c++) {
        const x = rig.controlRest[c * 3] + d[c * 3], y = rig.controlRest[c * 3 + 1] + d[c * 3 + 1], z = rig.controlRest[c * 3 + 2] + d[c * 3 + 2], k = r[c] / Math.hypot(x, y, z);
        d[c * 3] = x * k - rig.controlRest[c * 3]; d[c * 3 + 1] = y * k - rig.controlRest[c * 3 + 1]; d[c * 3 + 2] = z * k - rig.controlRest[c * 3 + 2];
      }
    }; })();
    const groups = {
      ball: { rest: P.rest, skin: bind(P.rest, rig.controlRest), pairs: candidates(P.rest), radius: radii(P.rest) },
      layer: { rest: P.shell, skin: bind(P.shell, rig.controlRest), pairs: candidates(P.shell), radius: radii(P.shell) },
    };
    const crustSkin = bind(P.crust, rig.controlRest), crustRadius = radii(P.crust);
    // The varied crust (the shell's finish): each point moved along the surface at random, more where the surface clumps,
    // so the dots cluster and leave gaps instead of an even grid; each keeps its distance from the centre. Each dot also
    // gets its own size (mostly small, some medium, a few large) and brightness. Seeded, so it is the same every time.
    // The dense crust adds a second set: the same lattice turned to an unrelated angle, varied the same way.
    const vr = rng(101), crustVaried = new Float64Array(CRUST * 2 * 3), dotSize = new Float32Array(CRUST * 2), dotLight = new Float32Array(CRUST * 2);
    const ax = [0.3, 0.8, 0.5].map((c) => c / Math.hypot(0.3, 0.8, 0.5)), ang = 0.9, ca = Math.cos(ang), sa = Math.sin(ang);
    const turnSet = (x, y, z) => {   // Rodrigues' rotation about ax
      const d = ax[0] * x + ax[1] * y + ax[2] * z, c = [ax[1] * z - ax[2] * y, ax[2] * x - ax[0] * z, ax[0] * y - ax[1] * x];
      return [x * ca + c[0] * sa + ax[0] * d * (1 - ca), y * ca + c[1] * sa + ax[1] * d * (1 - ca), z * ca + c[2] * sa + ax[2] * d * (1 - ca)];
    };
    for (let i = 0; i < CRUST * 2; i++) {
      const j = i % CRUST, [x, y, z] = i < CRUST ? [P.crust[j * 3], P.crust[j * 3 + 1], P.crust[j * 3 + 2]] : turnSet(P.crust[j * 3], P.crust[j * 3 + 1], P.crust[j * 3 + 2]), r = crustRadius[j];
      const clump = 0.5 + 0.5 * Math.sin(3.1 * x / r + 1.7) * Math.sin(2.7 * y / r + 0.4) * Math.sin(3.6 * z / r + 2.2);
      const reach = 0.5 + 1.4 * clump, nx = x + (vr() - 0.5) * 2 * reach, ny = y + (vr() - 0.5) * 2 * reach, nz = z + (vr() - 0.5) * 2 * reach;
      const k = r / Math.hypot(nx, ny, nz);
      crustVaried[i * 3] = nx * k; crustVaried[i * 3 + 1] = ny * k; crustVaried[i * 3 + 2] = nz * k;
      const pick = vr();
      dotSize[i] = pick < 0.7 ? 0.7 + 0.4 * vr() : pick < 0.92 ? 1.4 + 0.6 * vr() : 2.3 + 0.9 * vr();
      dotLight[i] = 0.45 + 0.95 * vr();
    }
    const lifeStart = new Float64Array(SPHERE * 3);
    for (let i = 0; i < SPHERE; i++) { const p = P.phase[i]; lifeStart[i * 3] = Math.sin(p); lifeStart[i * 3 + 1] = Math.cos(p * 1.3); lifeStart[i * 3 + 2] = Math.sin(p * 0.7); }
    const disp = new Float64Array(control), sphere = new Float64Array(SPHERE * 3), crust = new Float64Array(CRUST * 2 * 3);
    // BootShow's walk on the idle ring: a step every 10 frames, the core's route then the shell's drawn for each.
    let key = 0, stepStart = 0, route = 0;
    const pick = () => { Math.min(CORE_ROUTES - 1, Math.floor(walk() * CORE_ROUTES)); route = Math.min(ROUTES - 1, Math.floor(walk() * ROUTES)); };
    pick();
    function place(t, look) {
      while (t - stepStart >= KEY_SECONDS - 1e-9) { stepStart += KEY_SECONDS; key = (key + 1) % IDLE_KEYS; pick(); }
      rig.evaluate(key, route, t - stepStart, disp);
      if (look.planet) lockedControl(disp);
      const g = look.planet && look.layer ? groups.layer : groups.ball;
      if (look.rigid) crust.set(look.varied ? crustVaried : P.crust); else crustSkin(disp, crust);
      const amp = 1;
      g.skin(disp, sphere);
      for (let i = 0; i < SPHERE; i++) {   // OrbBody.Live: each particle's seeded wave
        const p = P.phase[i], a = i * 3;
        sphere[a] += amp * (Math.sin(t * LIFE_X + p) - lifeStart[a]);
        sphere[a + 1] += amp * (Math.cos(t * LIFE_Y + p * 1.3) - lifeStart[a + 1]);
        sphere[a + 2] += amp * (Math.sin(t * LIFE_Z + p * 0.7) - lifeStart[a + 2]);
      }
      if (look.planet) { lockRadius(sphere, g.radius); lockRadius(crust, crustRadius); }
      return { sphere, crust, crustCount: look.rigid && look.varied && look.dense ? CRUST * 2 : CRUST, pairs: g.pairs, links: P.links, radius: g.radius };
    }
    return { place, rig, particles: P, dotSize, dotLight, crustVaried };
  }

  // ── Drawing (OrbScene.Draw), on WebGL with Denice's additive light ──
  const VS_POINT = 'attribute vec2 p;attribute float s;attribute vec4 c;attribute float e;uniform vec2 res;varying vec4 v;varying float round;varying float ve;' +
    'void main(){gl_Position=vec4(p.x/res.x*2.-1.,1.-p.y/res.y*2.,0.,1.);gl_PointSize=max(1.,abs(s));v=c;round=s<0.?1.:0.;ve=e;}';
  const FS_POINT = 'precision mediump float;varying vec4 v;varying float round;varying float ve;uniform float edge;void main(){float a=1.;' +
    'if(round>.5){float g=ve>0.?ve:edge;float d=length(gl_PointCoord-.5)*2.;a=1.-smoothstep(1.-g,1.,d);if(a<=0.)discard;}gl_FragColor=v*a;}';
  const VS_LINE = 'attribute vec2 p;attribute vec4 c;uniform vec2 res;varying vec4 v;void main(){gl_Position=vec4(p.x/res.x*2.-1.,1.-p.y/res.y*2.,0.,1.);v=c;}';
  const FS_LINE = 'precision mediump float;varying vec4 v;void main(){gl_FragColor=v;}';
  // a ribbon: a strip of triangles whose light falls off softly across its width (q: -1..1 across, then how soft)
  const VS_RIBBON = 'attribute vec2 p;attribute vec4 c;attribute vec2 q;uniform vec2 res;varying vec4 v;varying vec2 w;' +
    'void main(){gl_Position=vec4(p.x/res.x*2.-1.,1.-p.y/res.y*2.,0.,1.);v=c;w=q;}';
  const FS_RIBBON = 'precision mediump float;varying vec4 v;varying vec2 w;void main(){float a=1.-smoothstep(1.-w.y,1.,abs(w.x));gl_FragColor=v*a*a;}';

  function program(gl, vs, fs) {
    const pr = gl.createProgram();
    [[gl.VERTEX_SHADER, vs], [gl.FRAGMENT_SHADER, fs]].forEach(([type, src]) => { const s = gl.createShader(type); gl.shaderSource(s, src); gl.compileShader(s); gl.attachShader(pr, s); });
    gl.linkProgram(pr);
    return pr;
  }
  const byte = (a) => Math.round(Math.min(1, Math.max(0, a)) * 255) / 255;   // OrbAmber.Alpha: light as an 8-bit alpha

  /* The flow (FLOWS): each particle is a direction from the centre and a distance. It leaves the core (1.5 to 3 out),
   * moves out fastest near the core and slows toward the crust (core to crust in about 2.6 to 4.6 s), and turns along the
   * sphere toward the currents near it, weighted by nearness. Each current's centre circles slowly about its own axis (once
   * in 20 to 40 s) and is turned further with distance from the core, so its stream curves from the core to the crust;
   * where two centres pass, their streams merge and part again. Births are random, never in step: steady, or swelling and
   * easing (surge). Each particle keeps its last TRAIL places for its trail. Seeded, so each option starts the same.
   * Jagged (Tim: "Much better, can you make the mmore jagged and less predicatble on their paths?"): on top of the currents,
   * each particle carries two sideways headings that change only at random moments, so its path runs straight and then
   * turns at a sharp corner: a kink (15 to 50 degrees off outward, about every 0.5 s) and a zig (5 to 15 degrees, about
   * every 0.15 s, mostly back the other way, so it zig-zags). At a kink a particle may break away: it stops gathering to its
   * stream for 0.4 to 1.2 s and takes its own route. The headings change, the place never jumps: no shaking. */
  // a break-away (Tim: "the pits that go out from the filiment shoudl find thie way into the orb.") never rejoins: it keeps
  // its own jagged route all the way to the crust and feeds it
  const KINK_EVERY = 0.5, ZIG_EVERY = 0.15, BREAK = 0.18;
  const TRAIL = 36, BORN_IN = 1.5, BORN_OUT = 3, TAKEN = CRUST_R - 0.8, OUT_SPEED = 8, BINS = 32, WAIT = 0.4, SWIRL = 0.12;
  /* Where the flow is born, per idle core: converge and heart from the very centre (0.2 to 1), knot from the knot's
   * surface (2.5 to 3.5), roots from the tip of a root; heart's births come irregularly (three unrelated slow waves),
   * and drive() is how hard the core is pushing now (its births, smoothed over 0.4 s). */
  const ROOTS = 140, ROOT_R = 4.25;
  const ROOT_DIRS = (() => { const g = Math.PI * (3 - Math.sqrt(5)), a = new Float64Array(ROOTS * 3); for (let i = 0; i < ROOTS; i++) { const y = 1 - 2 * (i + 0.5) / ROOTS, q = Math.sqrt(1 - y * y); a[i * 3] = q * Math.cos(g * i); a[i * 3 + 1] = y; a[i * 3 + 2] = q * Math.sin(g * i); } return a; })();
  const SOURCES = { converge: { from: 0.2, to: 1 }, heart: { from: 0.2, to: 1, irregular: true }, knot: { from: 2.5, to: 3.5 }, roots: { roots: true } };
  const urge = (t) => 0.5 * Math.sin(2 * Math.PI * t / 2.3 + 1) + 0.35 * Math.sin(2 * Math.PI * t / 3.7 + 2) + 0.3 * Math.sin(2 * Math.PI * t / 5.9 + 0.5);
  function flow(spec, src) {
    src = src || {};
    const rootAt = new Float64Array(ROOTS).fill(-99);
    let now = 0, drive = 1;
    const r = rng(spec.seed), N = SPHERE, C = spec.currents;
    const unit = () => { const z = 2 * r() - 1, a = r() * 2 * Math.PI, q = Math.sqrt(1 - z * z); return [q * Math.cos(a), q * Math.sin(a), z]; };
    const currents = [];
    for (let j = 0; j < C; j++) {
      const k = unit(), o = unit(), ko = k[0] * o[0] + k[1] * o[1] + k[2] * o[2];
      let p = [o[0] - k[0] * ko, o[1] - k[1] * ko, o[2] - k[2] * ko]; const pn = Math.hypot(...p) || 1; p = p.map((c) => c / pn);
      const lean = (25 + 40 * r()) * Math.PI / 180, b = [0, 1, 2].map((m) => k[m] * Math.cos(lean) + p[m] * Math.sin(lean));
      currents.push({ k, b, kb: [k[1] * b[2] - k[2] * b[1], k[2] * b[0] - k[0] * b[2], k[0] * b[1] - k[1] * b[0]], kd: Math.cos(lean),
        w: 2 * Math.PI / (20 + 20 * r()) * (r() < 0.5 ? -1 : 1), phase: r() * 2 * Math.PI, bend: (r() - 0.5) * 2.4 });
    }
    const dir = new Float64Array(N * 3), rad = new Float64Array(N), speed = new Float64Array(N), pull = new Float64Array(N);
    const age = new Float64Array(N), alive = new Uint8Array(N), hist = new Float32Array(N * TRAIL * 4), centres = new Float64Array(BINS * C * 3);
    const kink = new Float64Array(N * 3), zig = new Float64Array(N * 3), kinkAt = new Float64Array(N), zigAt = new Float64Array(N), stray = new Float64Array(N);
    let head = 0;
    /** A new sideways heading (units per second along the surface) at angle lo..hi degrees off outward; against: lean away from the old one. */
    function heading(i, into, lo, hi, against) {
      const x = dir[i * 3], y = dir[i * 3 + 1], z = dir[i * 3 + 2], u = unit(), d = u[0] * x + u[1] * y + u[2] * z;
      let h = [u[0] - d * x, u[1] - d * y, u[2] - d * z];
      const o = into[i * 3] * h[0] + into[i * 3 + 1] * h[1] + into[i * 3 + 2] * h[2];
      if (against && o > 0) h = h.map((c, m) => c - 2 * o * into[i * 3 + m] / (Math.hypot(into[i * 3], into[i * 3 + 1], into[i * 3 + 2]) ** 2 || 1));
      const n = Math.hypot(...h) || 1, out = OUT_SPEED * speed[i] * (1.6 - 1.2 * rad[i] / CRUST_R);
      const v = Math.tan((lo + (hi - lo) * r()) * Math.PI / 180) * out;
      for (let m = 0; m < 3; m++) into[i * 3 + m] = h[m] / n * v;
    }
    for (let i = 0; i < N; i++) { speed[i] = 0.75 + 0.55 * r(); pull[i] = spec.pull * (r() < spec.loose ? 0.1 : 0.7 + 0.6 * r()); }
    /* Thickness (Tim: "The thickness shifts... IN an unpredictable patterns.."): each particle's own width, heading for a
     * new random target at random moments (about every 0.35 s): mostly a slow ease, sometimes a quick swell or pinch. It
     * changes smoothly every frame (never a flicker) and is kept with each place, so the trail behind carries the
     * particle's past widths: uneven along its length, different for every trail. */
    const thick = new Float64Array(N), thickTo = new Float64Array(N), thickRate = new Float64Array(N), thickAt = new Float64Array(N);
    function newThick(i) {
      const v = r();
      thickTo[i] = v < 0.15 ? 0.15 + 0.2 * r() : v > 0.85 ? 1.8 + 1.2 * r() : 0.5 + 0.9 * r();   // pinches, swells, between
      thickRate[i] = r() < 0.3 ? 1 / (0.05 + 0.08 * r()) : 1 / (0.3 + 0.6 * r());   // sudden, or slow
      thickAt[i] = age[i] + 0.05 + -Math.log(1 - r()) * 0.35;
    }
    const keep = (i) => { const o = (i * TRAIL + head) * 4, d = rad[i]; hist[o] = dir[i * 3] * d; hist[o + 1] = dir[i * 3 + 1] * d; hist[o + 2] = dir[i * 3 + 2] * d; hist[o + 3] = thick[i]; };
    function born(i) {
      if (src.roots) {   // from a root's tip: its direction, a little spread
        const j = Math.floor(r() * ROOTS), u = unit(), s2 = 0.06; rootAt[j] = now;
        let x = ROOT_DIRS[j * 3] + s2 * u[0], y = ROOT_DIRS[j * 3 + 1] + s2 * u[1], z = ROOT_DIRS[j * 3 + 2] + s2 * u[2]; const n = Math.hypot(x, y, z);
        dir[i * 3] = x / n; dir[i * 3 + 1] = y / n; dir[i * 3 + 2] = z / n; rad[i] = ROOT_R + 0.9;
      } else {
        const u = unit(); dir[i * 3] = u[0]; dir[i * 3 + 1] = u[1]; dir[i * 3 + 2] = u[2];
        rad[i] = src.from !== undefined ? src.from + (src.to - src.from) * r() : BORN_IN + (BORN_OUT - BORN_IN) * r();
      } age[i] = 0; alive[i] = 1; stray[i] = 0;
      thick[i] = 0.4 + 0.8 * r(); newThick(i);
      kink.fill(0, i * 3, i * 3 + 3); zig.fill(0, i * 3, i * 3 + 3);
      kinkAt[i] = -Math.log(1 - r()) * KINK_EVERY; zigAt[i] = -Math.log(1 - r()) * ZIG_EVERY;
      const h0 = head; for (head = 0; head < TRAIL; head++) keep(i); head = h0;   // no trail yet
    }
    /** Moves every particle on by dt seconds at time t; taken(i) is called for each that reaches the crust. */
    function step(t, dt, taken) {
      for (let bin = 0; bin < BINS; bin++) {
        const out = (bin + 0.5) / BINS;
        for (let j = 0; j < C; j++) {
          const c = currents[j], a = c.w * t + c.phase + c.bend * out, cs = Math.cos(a), sn = Math.sin(a), o = (bin * C + j) * 3;
          for (let m = 0; m < 3; m++) centres[o + m] = c.b[m] * cs + c.kb[m] * sn + c.k[m] * c.kd * (1 - cs);
        }
      }
      now = t;
      const push = src.irregular ? Math.max(0.15, 1 + 0.75 * urge(t)) : Math.max(0.05, 1 + spec.surge * Math.sin(2 * Math.PI * t / (spec.surgeSeconds || 1)));
      drive += (push - drive) * (1 - Math.exp(-dt / 0.4));
      const rate = push / WAIT, birth = 1 - Math.exp(-rate * dt);
      const sw = [Math.sin(0.05 * t), 0.8, Math.cos(0.05 * t)];   // the swirl's axis, turning slowly
      head = (head + 1) % TRAIL;
      for (let i = 0; i < N; i++) {
        if (!alive[i]) { if (r() < birth) born(i); continue; }
        const x = dir[i * 3], y = dir[i * 3 + 1], z = dir[i * 3 + 2], bin = Math.min(BINS - 1, Math.floor(rad[i] / CRUST_R * BINS));
        let tx = 0, ty = 0, tz = 0, W = 1e-30;
        for (let j = 0, o = bin * C * 3; j < C; j++, o += 3) {
          const cx = centres[o], cy = centres[o + 1], cz = centres[o + 2], c = cx * x + cy * y + cz * z, w = Math.exp(spec.focus * (c - 1));
          W += w; tx += w * (cx - c * x); ty += w * (cy - c * y); tz += w * (cz - c * z);
        }
        // the corners: a new kink or zig heading at the particle's own random moments
        if (age[i] >= kinkAt[i]) {
          heading(i, kink, 15, 50, false); kinkAt[i] = age[i] + 0.15 + -Math.log(1 - r()) * KINK_EVERY;
          if (r() < BREAK) stray[i] = 1;   // breaks away from its stream, for good
        }
        if (age[i] >= thickAt[i]) newThick(i);
        thick[i] += (thickTo[i] - thick[i]) * (1 - Math.exp(-thickRate[i] * dt));
        if (age[i] >= zigAt[i]) { heading(i, zig, 5, 15, r() < 0.8); zigAt[i] = age[i] + 0.05 + -Math.log(1 - r()) * ZIG_EVERY; }
        const g = pull[i] / W * (stray[i] > 0 ? 0.05 : 1), inv = 1 / rad[i];
        // the headings stay along the surface (their outward part dropped), as angles per second at this distance
        let hx = kink[i * 3] + zig[i * 3], hy = kink[i * 3 + 1] + zig[i * 3 + 1], hz = kink[i * 3 + 2] + zig[i * 3 + 2];
        const hd = hx * x + hy * y + hz * z; hx = (hx - hd * x) * inv; hy = (hy - hd * y) * inv; hz = (hz - hd * z) * inv;
        let nx = x + (g * tx + hx + SWIRL * (sw[1] * z - sw[2] * y)) * dt, ny = y + (g * ty + hy + SWIRL * (sw[2] * x - sw[0] * z)) * dt, nz = z + (g * tz + hz + SWIRL * (sw[0] * y - sw[1] * x)) * dt;
        const n = Math.hypot(nx, ny, nz); dir[i * 3] = nx / n; dir[i * 3 + 1] = ny / n; dir[i * 3 + 2] = nz / n;
        rad[i] += OUT_SPEED * speed[i] * (1.6 - 1.2 * rad[i] / CRUST_R) * dt; age[i] += dt;
        if (rad[i] >= TAKEN) { alive[i] = 0; if (taken) taken(i); continue; }
        keep(i);
      }
    }
    for (let i = 0; i < N; i++) born(i);
    for (let k = 0; k < 150; k++) step(-6 + k / 25, 1 / 25, null);   // already flowing when shown
    return { spec, src, step, dir, rad, age, alive, stray, hist, rootAt, head: () => head, drive: () => drive };
  }

  /* The knot (option B): KNOT_COILS ribbons running round closed, wobbling loops inside KNOT_R (about 1/8 of the orb),
   * each a moving stretch of light; KNOT_OUT more spiral out from the knot into the flow, one after another. Seeded. */
  const KNOT_COILS = 40, KNOT_OUT = 16, KNOT_R = 3.2, KNOT_SAMPLES = 40;
  const KNOT = (() => {
    const r = rng(777), unit = () => { const z = 2 * r() - 1, a = r() * 2 * Math.PI, q = Math.sqrt(1 - z * z); return [q * Math.cos(a), q * Math.sin(a), z]; };
    return Array.from({ length: KNOT_COILS + KNOT_OUT }, (_, i) => {
      const k = unit(), a = unit(), d = a[0] * k[0] + a[1] * k[1] + a[2] * k[2], u = [a[0] - d * k[0], a[1] - d * k[1], a[2] - d * k[2]], n = Math.hypot(...u);
      const e = u.map((c) => c / n), f = [k[1] * e[2] - k[2] * e[1], k[2] * e[0] - k[0] * e[2], k[0] * e[1] - k[1] * e[0]];
      return { k, e, f, out: i >= KNOT_COILS, ph: r() * 6.283, ph2: r() * 6.283, w: (0.5 + 0.6 * r()) * (r() < 0.5 ? -1 : 1), lobes: 2 + Math.floor(3 * r()), period: 3 + 3 * r(), at: r(), thick: 0.6 + 0.8 * r() };
    });
  })();
  /** A knot ribbon's place at angle a along its loop, at distance rr from the centre. */
  const loopAt = (o, a, rr) => {
    const c = Math.cos(a), sn = Math.sin(a), lift = 0.55 * Math.sin(o.lobes * a + o.ph2);
    const x = o.e[0] * c + o.f[0] * sn + o.k[0] * lift, y = o.e[1] * c + o.f[1] * sn + o.k[1] * lift, z = o.e[2] * c + o.f[2] * sn + o.k[2] * lift, n = Math.hypot(x, y, z);
    return [x / n * rr, y / n * rr, z / n * rr];
  };

  function create(canvas) {
    const gl = canvas.getContext('webgl', { premultipliedAlpha: true, antialias: true, alpha: false });
    const M = model(), pointProg = program(gl, VS_POINT, FS_POINT), lineProg = program(gl, VS_LINE, FS_LINE), ribbonProg = program(gl, VS_RIBBON, FS_RIBBON);
    const MAX_RIB = SPHERE * (TRAIL * 2 + 2) + (KNOT_COILS + KNOT_OUT) * (KNOT_SAMPLES * 2 + 2) + ROOTS * 40, rib = new Float32Array(MAX_RIB * 8), rbuf = gl.createBuffer();
    const CRUST2 = CRUST * 2, MAX_POINTS = SPHERE * 2 + CRUST2 + HAZE + 64, MAX_LINES = MAX_FILAMENTS + CRUST;
    const pts = new Float32Array(MAX_POINTS * 8), lns = new Float32Array(MAX_LINES * 2 * 6);
    const pbuf = gl.createBuffer(), lbuf = gl.createBuffer();
    const sx = new Float32Array(SPHERE), sy = new Float32Array(SPHERE), sd = new Float32Array(SPHERE), sl = new Float32Array(SPHERE);
    const cx = new Float32Array(CRUST2), cy = new Float32Array(CRUST2), cl = new Float32Array(CRUST2), cd = new Float32Array(CRUST2);
    const sz = new Float32Array(SPHERE), cz = new Float32Array(CRUST2), cday = new Float32Array(CRUST2);   // turned z / radius; the light alone
    // the flow now shown, and the crust's feeding: each crust point's brief brightening where particles are taken in
    let sim = null;
    const RMAX = 64, rx = new Float32Array(RMAX), ry = new Float32Array(RMAX), rz = new Float32Array(RMAX), rt = new Float32Array(RMAX), rw = new Float32Array(RMAX), rl = new Float32Array(RMAX);
    // along each trail, head (0) to tail: its light fading and its width narrowing
    const fade = Float32Array.from({ length: TRAIL }, (_, m) => Math.pow(1 - m / (TRAIL - 1), 1.4));
    const taper = Float32Array.from({ length: TRAIL }, (_, m) => 1 - 0.5 * m / (TRAIL - 1));
    const feed = new Float32Array(CRUST2), FEED_REACH = Math.cos(0.06), FEED_SECONDS = 0.5;
    const crustDir = new Float32Array(CRUST * 3);
    for (let i = 0; i < CRUST; i++) { const x = M.crustVaried[i * 3], y = M.crustVaried[i * 3 + 1], z = M.crustVaried[i * 3 + 2], n = Math.hypot(x, y, z); crustDir[i * 3] = x / n; crustDir[i * 3 + 1] = y / n; crustDir[i * 3 + 2] = z / n; }
    let lookKey = 'current', layer = 'all', start = performance.now() / 1000, last = NaN, turn = 0;
    // The crust's markings: fixed patches on its surface (three slow waves over each point's direction), carried round.
    // The continents: larger, lower waves with a firmer edge: big light regions and dark ones where few dots show.
    const mark = new Float32Array(CRUST2), continent = new Float32Array(CRUST2), crustRest = M.crustVaried;
    const waves = [[0.62, -0.31, 0.72, 2.1, 0.4], [-0.45, 0.83, 0.33, 3.3, 1.9], [0.12, 0.27, -0.95, 4.7, 3.1]];
    const lands = [[0.70, 0.10, -0.70, 1.3, 0.9], [-0.20, 0.95, 0.25, 1.7, 2.6], [0.55, -0.45, 0.70, 2.3, 4.2]];
    const field = (list, x, y, z, n) => list.reduce((v, [a, b, c, f, ph]) => v + Math.sin(f * (a * x + b * y + c * z) / n + ph), 0) / list.length;
    for (let i = 0; i < CRUST2; i++) {
      const x = crustRest[i * 3], y = crustRest[i * 3 + 1], z = crustRest[i * 3 + 2], n = Math.hypot(x, y, z);
      mark[i] = 0.25 + 1.6 * smooth((field(waves, x, y, z, n) + 0.3) / 0.8);   // soft darker (x0.25) and lighter (x1.85) areas
      continent[i] = 0.08 + 2.0 * smooth((field(lands, x, y, z, n) + 0.05) / 0.3);   // dark seas (x0.08), bright lands (x2.1)
    }

    function frame() {
      const now = performance.now() / 1000, t = now - start, look = LOOKS[lookKey];
      const dt = Number.isNaN(last) ? 0 : Math.min(0.05, Math.max(0, now - last));
      turn += Number.isNaN(last) ? 0 : Math.max(0, now - last) * 2 * Math.PI / look.turn; last = now;
      const dpr = window.devicePixelRatio || 1, css = canvas.clientWidth, px = Math.round(css * dpr);
      if (canvas.width !== px) { canvas.width = px; canvas.height = px; }
      const W = px, half = W / 2, focal = half / Math.tan(FOV / 2), cX = half, cY = half, unit = dpr;   // a point = dpr pixels
      const lineW = Math.max(1, css / 640) * unit;   // OrbScene: lines max(1, width / 640) points wide
      const breath = look.breath ? Math.sin(t * 0.12) * 2 : 0;   // the shell has no breath: it never comes toward you and away
      const swell = look.swell ? 1 + SWELL * Math.sin(2 * Math.PI * t / SWELL_SECONDS) : 1;
      const tz = [Math.sin(look.tilt ? TILT_Z : 0), Math.cos(look.tilt ? TILT_Z : 0)], tx = [Math.sin(look.tilt ? TILT_X : 0), Math.cos(look.tilt ? TILT_X : 0)];
      const sinY = Math.sin(turn), cosY = Math.cos(turn), q = [0, 0, 0];
      /** Turns a point with the shell by a share of the turn (about y, then the axis's lean), and swells it. */
      const turned = (x0, y0, z0, share) => {
        const s = share === 1 ? sinY : Math.sin(turn * share), c = share === 1 ? cosY : Math.cos(turn * share), k = 1 + (swell - 1) * share;
        const x1 = (x0 * c + z0 * s) * k, y1 = y0 * k, z1 = (-x0 * s + z0 * c) * k;
        const x2 = x1 * tz[1] - y1 * tz[0], y2 = x1 * tz[0] + y1 * tz[1];
        q[0] = x2; q[1] = y2 * tx[1] - z1 * tx[0]; q[2] = y2 * tx[0] + z1 * tx[1];
        return q;
      };
      const B = M.place(t, look);
      const fogShare = look.turn / FOG_TURN;
      if (look.flow) {
        if (!sim || sim.look !== look) { sim = flow(look.flow, SOURCES[look.core]); sim.look = look; feed.fill(0); }
        // a particle taken in: the crust points round where it lands (in the crust's own turn) brighten a little
        const a = turn * (fogShare - 1), ca = Math.cos(a), sa = Math.sin(a);
        for (let i = 0; i < CRUST; i++) feed[i] *= Math.exp(-dt / FEED_SECONDS);
        sim.step(t, dt, (i) => {
          const x0 = sim.dir[i * 3], y = sim.dir[i * 3 + 1], z0 = sim.dir[i * 3 + 2], x = x0 * ca + z0 * sa, z = -x0 * sa + z0 * ca;
          for (let k = 0; k < CRUST; k++) {
            const c = x * crustDir[k * 3] + y * crustDir[k * 3 + 1] + z * crustDir[k * 3 + 2];
            if (c > FEED_REACH) feed[k] = Math.min(1, feed[k] + 0.35 * (c - FEED_REACH) / (1 - FEED_REACH));
          }
        });
      }
      // Turn with the shell (y), then project (OrbScene.Frame.Project); n.L is the fixed light's facing.
      const lit = (x, y, z) => {
        if (!look.light) return 1;
        const n = Math.hypot(x, y, z) || 1, f = (x * LIGHT[0] + y * LIGHT[1] + z * LIGHT[2]) / n, L = look.light;
        return L.ambient + ((L.peak || 1) - L.ambient) * smooth((f - L.from) / (L.to - L.from));
      };
      const project = (src, i, share, ox, oy, od, ol, oz) => {
        const [x, y, z] = turned(src[i * 3], src[i * 3 + 1], src[i * 3 + 2], share), depth = CAMERA_Z - (z + breath);
        ox[i] = cX + focal * x / depth; oy[i] = cY - focal * y / depth; od[i] = depth; if (ol) ol[i] = lit(x, y, z); oz[i] = z / CRUST_R;
      };
      const F = look.finish;
      // the sphere: each point's share of the turn, and its light under the finish (the fog dimmed, far points dimmer)
      const fogK = (i) => {
        if (!F) return 1;
        const out = smooth((B.radius[i] - F.fogFrom) / (F.fogTo - F.fogFrom)), front = (sz[i] + 1) / 2;
        return (1 - (1 - F.fog) * out) * (1 - out * F.depthLight * 2 * (0.5 - front));
      };
      for (let i = 0; !look.flow && i < SPHERE; i++) project(B.sphere, i, look.planet ? smooth((B.radius[i] - CORE_IN) / (CORE_OUT - CORE_IN)) : 1, sx, sy, sd, sl, sz);
      const nc = B.crustCount, marks = look.continents ? continent : mark;
      for (let i = 0; i < nc; i++) project(B.crust, i, 1, cx, cy, cd, cl, cz);
      cday.set(cl);
      if (look.markings) for (let i = 0; i < nc; i++) cl[i] *= marks[i];
      if (F) for (let i = 0; i < nc; i++) cl[i] *= (look.gain || 1) * (1 - F.depthLight * 2 * (0.5 - (cz[i] + 1) / 2));   // far side dimmer
      if (look.flow) for (let i = 0; i < nc; i++) cl[i] = cl[i] * (1 + 0.6 * feed[i]) + 0.08 * feed[i];   // fed: a little brighter
      const sphereLit = look.planet && look.layer;   // the ball kept is the core's glow: unlit, as now

      let nl = 0, nr = 0;
      const line = (x1, y1, x2, y2, rgb, a) => {
        const k = byte(a) * Math.min(1, lineW), o = nl * 12;   // a 1-pixel GL line carries the light of a lineW-wide one
        const r = rgb[0] / 255 * k * lineW, g = rgb[1] / 255 * k * lineW, b = rgb[2] / 255 * k * lineW, al = k;
        lns.set([x1, y1, r, g, b, al, x2, y2, r, g, b, al], o); nl++;
      };
      // Filaments: the stored pairs nearer than 8, at most 8,000, light filaments x .12.
      const reach = FILAMENT_REACH * FILAMENT_REACH, fl = FILAMENTS * 0.12;
      for (let p = 0, drawn = 0; !look.flow && (layer === 'all' || layer === 'fog') && p < B.pairs.length && drawn < MAX_FILAMENTS; p += 2) {
        const i = B.pairs[p], j = B.pairs[p + 1], s = B.sphere;
        const dx = s[j * 3] - s[i * 3], dy = s[j * 3 + 1] - s[i * 3 + 1], dz = s[j * 3 + 2] - s[i * 3 + 2];
        if (dx * dx + dy * dy + dz * dz < reach) { line(sx[i], sy[i], sx[j], sy[j], BLUE, fl * (sphereLit ? (sl[i] + sl[j]) / 2 : 1) * (F ? (fogK(i) + fogK(j)) / 2 : 1)); drawn++; }
      }
      // The crust's links, light .03 + .06 x density.
      const linkLight = (0.03 + 0.06 * DENSITY) * (F ? F.links : 1);
      for (let k = 0; (layer === 'all' || layer === 'crust') && k < B.links.length; k += 2) { const a = B.links[k], b = B.links[k + 1]; line(cx[a], cy[a], cx[b], cy[b], BLUE, linkLight * (cl[a] + cl[b]) / 2); }

      let np = 0;
      // a square sprite of side size (pixels), or round when size < 0; below a pixel, its coverage; edge: its own softness
      // (0..1, 1 = a glow), or 0 for the draw's
      const point = (x, y, size, rgb, a, edge) => {
        const al = byte(a) * Math.min(1, size * size), o = np * 8;
        pts[o] = x; pts[o + 1] = y; pts[o + 2] = size; pts[o + 3] = rgb[0] / 255 * al; pts[o + 4] = rgb[1] / 255 * al; pts[o + 5] = rgb[2] / 255 * al; pts[o + 6] = al; pts[o + 7] = edge || 0; np++;
      };
      // The sphere: light .25 + .5 x density, size max(1, (.25 + .2 x density) x half / depth) points.
      const sLight = 0.25 + 0.5 * DENSITY, sSize = (0.25 + 0.2 * DENSITY) * (half / unit);
      for (let i = 0; !look.flow && (layer === 'all' || layer === 'fog') && i < SPHERE; i++) {
        point(sx[i], sy[i], Math.max(1, sSize / sd[i]) * unit, BLUE, sLight * (sphereLit ? sl[i] : 1) * fogK(i));
      }
      // A ribbon: n places (rx, ry) with their half-widths (rw) and lights (rl), joined to the last by empty corners.
      const vert = (x, y, l, across) => { const o = nr * 8, a = l > 1 ? 1 : l; rib[o] = x; rib[o + 1] = y; rib[o + 2] = BLUE[0] / 255 * a; rib[o + 3] = BLUE[1] / 255 * a; rib[o + 4] = BLUE[2] / 255 * a; rib[o + 5] = a; rib[o + 6] = across; rib[o + 7] = 0.85; nr++; };
      const strip = (n) => {
        for (let m = 0; m < n; m++) {
          const a = m > 0 ? m - 1 : 0, b = m < n - 1 ? m + 1 : n - 1;
          let ux = rx[a] - rx[b], uy = ry[a] - ry[b]; const tl = Math.sqrt(ux * ux + uy * uy);
          if (tl < 1e-6) { ux = 1; uy = 0; } else { ux /= tl; uy /= tl; }
          const nx = -uy * rw[m], ny = ux * rw[m];
          if (m === 0) vert(rx[m] - nx, ry[m] - ny, 0, -1);
          vert(rx[m] - nx, ry[m] - ny, rl[m], -1); vert(rx[m] + nx, ry[m] + ny, rl[m], 1);
          if (m === n - 1) vert(rx[m] + nx, ry[m] + ny, 0, 1);
        }
      };
      // a place in the fog's turn (about y by its share, then the axis's lean, as turned()), projected into rx/ry/rz
      const fs = Math.sin(turn * fogShare), fc = Math.cos(turn * fogShare);
      const put = (m, x0, y0, z0) => {
        const x1 = x0 * fc + z0 * fs, z1 = -x0 * fs + z0 * fc, x2 = x1 * tz[1] - y0 * tz[0], y2 = x1 * tz[0] + y0 * tz[1];
        const y = y2 * tx[1] - z1 * tx[0], z = y2 * tx[0] + z1 * tx[1], d = CAMERA_Z - z;
        rx[m] = cX + focal * x2 / d; ry[m] = cY - focal * y / d; rz[m] = (z / CRUST_R + 1) / 2;
      };
      const fogOn = layer === 'all' || layer === 'fog', coreOn = layer === 'all' || layer === 'core';
      const converge = look.core === 'converge' || look.core === 'heart';
      if (look.flow && (fogOn || (coreOn && converge))) {
        // The flow: each particle's ribbon, from its head back along its path. It fades in as it leaves the core and
        // fades only in its last stretch, as it is taken into the crust. Converge (and heart): no separate core: near the
        // centre each ribbon grows wider and brighter, so the core is the flow's own densest, hottest tangle; heart's
        // swells with how hard the core is pushing. Otherwise dimmer close to the core.
        const H = sim.head(), hist = sim.hist, L = sim.spec.light, push = look.core === 'heart' ? sim.drive() : 1;
        for (let i = 0; i < SPHERE; i++) {
          if (!sim.alive[i]) continue;
          const rr = sim.rad[i];
          const k = FLOW_LIGHT * L * smooth(sim.age[i] / (converge ? 0.1 : 0.35)) * (1 - 0.75 * smooth((rr - 22.5) / (TAKEN - 22.5))) * (converge ? 1 : 0.3 + 0.7 * smooth((rr - 2) / 8)) * (sim.stray[i] ? STRAY_LIGHT : 1);
          for (let m = 0; m < TRAIL; m++) {
            const o = (i * TRAIL + (H - m + TRAIL) % TRAIL) * 4, x0 = hist[o], y0 = hist[o + 1], z0 = hist[o + 2];
            put(m, x0, y0, z0);
            let wk = 1, lk = fogOn ? 1 : 0;
            if (converge) {
              const near = 1 - smooth(Math.sqrt(x0 * x0 + y0 * y0 + z0 * z0) / (6 * (0.85 + 0.15 * push)));
              // Core only: just the tangle near the centre
              wk = 1 + 1.4 * near * push; lk = (fogOn ? 1 : near) + (coreOn ? 0.4 * near * near * push * push : 0);
            }
            rw[m] = unit * RIBBON * hist[o + 3] * (0.65 + 0.5 * rz[m]) * taper[m] * wk; rl[m] = k * fade[m] * (0.5 + 0.5 * rz[m]) * lk;
          }
          strip(TRAIL);
        }
      }
      if (look.core === 'knot' && coreOn) {
        // the knot: coiled loops of ribbon light, each a moving stretch fading behind its head; the outward ones spiral
        // out from the knot into the flow, one after another (it does not turn with the orb)
        for (const o of KNOT) {
          const A = o.ph + o.w * t, u = o.out ? ((t / o.period + o.at) % 1 + 1) % 1 : 0;
          for (let m = 0; m < KNOT_SAMPLES; m++) {
            const s2 = m / (KNOT_SAMPLES - 1), a = A - o.w * s2 * (o.out ? 4 : 3.2);
            const rr = o.out ? KNOT_R * 0.8 + 9 * Math.max(0, u - s2 * 0.35) : KNOT_R * (0.45 + 0.55 * Math.abs(Math.sin(1.5 * a + o.ph2)));
            const [x, y, z] = loopAt(o, a, rr), d = CAMERA_Z - z;
            rx[m] = cX + focal * x / d; ry[m] = cY - focal * y / d; rz[m] = (z / KNOT_R + 1) / 2;
            const head = Math.pow(1 - s2, 1.2) * smooth(s2 / 0.05 + 0.3), fadeOut = o.out ? smooth(u / 0.1) * (1 - smooth((u - 0.55) / 0.45)) : 1;
            rw[m] = unit * RIBBON * o.thick * (1.6 - 0.7 * s2) * (0.7 + 0.4 * rz[m]); rl[m] = 1.3 * head * fadeOut * (0.55 + 0.45 * rz[m]) * (1.4 - 0.6 * rr / (KNOT_R * 3));
          }
          strip(KNOT_SAMPLES);
        }
      }
      if (look.core === 'roots' && coreOn) {
        // the rooted source: a soft ball of short ribbon roots, thin and faint inside, fuller at the surface, each
        // brightening for a moment when a particle leaves its tip (turning with the fog, as its currents do)
        for (let j = 0; j < ROOTS; j++) {
          const dx = ROOT_DIRS[j * 3], dy = ROOT_DIRS[j * 3 + 1], dz = ROOT_DIRS[j * 3 + 2], lit = Math.exp(-Math.max(0, t - sim.rootAt[j]) / 0.35);
          const bx = -dz, bz = dx, bend = 1.1 * Math.sin(j * 2.1 + 0.3 * t);   // curving over the ball, slowly
          const n = 18;
          for (let m = 0; m < n; m++) {
            const s2 = m / (n - 1), rr = ROOT_R + 0.9 - s2 * 4.1, c = bend * s2 * s2;   // tip outside, down to near the centre
            put(m, dx * rr + bx * c, dy * rr, dz * rr + bz * c);
            rw[m] = unit * RIBBON * (0.5 + 0.8 * ((j * 0.618) % 1)) * (0.5 + 0.7 * (1 - s2)) * (0.7 + 0.4 * rz[m]) * (1 + 0.5 * lit);
            rl[m] = (0.12 + 0.1 * (1 - s2)) * (0.5 + 0.5 * rz[m]) * (1 + 3 * lit) * smooth(s2 / 0.04 + 0.2);
          }
          strip(n);
        }
      }
      // The crust: size (.2 + .15 x density) x half / camera z; light .06 + .12 x density + .4 x rim³, in 40 steps.
      const cSize = (0.2 + 0.15 * DENSITY) * half / CAMERA_Z, rimAt = CRUST_R * focal;
      for (let i = 0; (layer === 'all' || layer === 'crust') && i < nc; i++) {
        const edge = Math.min(1, Math.hypot(cx[i] - cX, cy[i] - cY) / (rimAt / cd[i])), rim = Math.pow(edge, 3);
        if (!F) { point(cx[i], cy[i], cSize, BLUE, Math.round((0.06 + 0.12 * DENSITY + 0.4 * rim) * 40) / 40 * cl[i]); continue; }
        // the finish: the surface's own light, then the limb's glow (lit side brighter, the shadow side dimmer, never gone)
        const limb = Math.pow(edge, F.rimPower) * F.rim * (F.rimNight + (1 - F.rimNight) * Math.min(1, cday[i]));
        // dot: a share of Denice's crust point size; smaller far away
        const size = cSize * F.dot * M.dotSize[i] * (1 - F.depthSize / 2 + F.depthSize * (cz[i] + 1) / 2);
        // each crust point a small, sharp square: a thin, crisp shell
        point(cx[i], cy[i], -size, BLUE, (F.surface * cl[i] + limb) * M.dotLight[i]);   // a small, crisp round dot
      }
      const hazeStart = np;
      if (look.haze && (layer === 'all' || layer === 'crust')) {
        // the atmosphere: soft glows just outside the edge, brighter toward the light, a faint line on the night side
        const edgeR = focal * CRUST_R / Math.sqrt(CAMERA_Z * CAMERA_Z - CRUST_R * CRUST_R);
        for (let k = 0; k < HAZE; k++) {
          const a = k / HAZE * Math.PI * 2, f = Math.cos(a) * LIGHT[0] + Math.sin(a) * LIGHT[1];
          point(cX + Math.cos(a) * edgeR * 1.012, cY - Math.sin(a) * edgeR * 1.012, -edgeR * 0.07, BLUE, 0.05 + 0.3 * smooth((f + 0.3) / 0.9));
        }
      }
      const firstCore = np;
      // The core (OrbScene.DrawCore): radius 1.2, its halo 2.2x at .25 added, then the solid core over it.
      const coreR = 1.2 * focal / (CAMERA_Z - breath);
      const coreLight = !look.core && (layer === 'all' || layer === 'core') ? 1 : 0;   // the idle core options draw their own   // drawn transparent when hidden, so the draw counts hold
      const soft = F && F.softCore;   // the finish: one glow, brightest at the centre, no hard dot and no ring
      point(cX, cY, -coreR * (soft ? 6 : 4.4), CORE_LIGHT, (soft ? 0.45 : 0.25) * coreLight);
      point(cX, cY, -coreR * (soft ? 2.8 : 2), CORE_LIGHT, coreLight);

      gl.viewport(0, 0, W, W);
      gl.clearColor(GROUND[0] / 255, GROUND[1] / 255, GROUND[2] / 255, 1); gl.clear(gl.COLOR_BUFFER_BIT);
      gl.enable(gl.BLEND); gl.blendFunc(gl.ONE, gl.ONE);   // SKBlendMode.Plus on premultiplied colour
      gl.useProgram(lineProg);
      gl.uniform2f(gl.getUniformLocation(lineProg, 'res'), W, W);
      gl.bindBuffer(gl.ARRAY_BUFFER, lbuf); gl.bufferData(gl.ARRAY_BUFFER, lns.subarray(0, nl * 12), gl.STREAM_DRAW);
      clearAttrs(); bindAttr(lineProg, 'p', 2, 6, 0); bindAttr(lineProg, 'c', 4, 6, 2);
      gl.drawArrays(gl.LINES, 0, nl * 2);
      if (nr) {
        gl.useProgram(ribbonProg);
        gl.uniform2f(gl.getUniformLocation(ribbonProg, 'res'), W, W);
        gl.bindBuffer(gl.ARRAY_BUFFER, rbuf); gl.bufferData(gl.ARRAY_BUFFER, rib.subarray(0, nr * 8), gl.STREAM_DRAW);
        clearAttrs(); bindAttr(ribbonProg, 'p', 2, 8, 0); bindAttr(ribbonProg, 'c', 4, 8, 2); bindAttr(ribbonProg, 'q', 2, 8, 6);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, nr);
      }
      gl.useProgram(pointProg);
      gl.uniform2f(gl.getUniformLocation(pointProg, 'res'), W, W);
      const edgeAt = gl.getUniformLocation(pointProg, 'edge');
      gl.uniform1f(edgeAt, 0.45);   // the crust's round dots: crisp, only their rim smoothed
      gl.bindBuffer(gl.ARRAY_BUFFER, pbuf); gl.bufferData(gl.ARRAY_BUFFER, pts.subarray(0, np * 8), gl.STREAM_DRAW);
      clearAttrs(); bindAttr(pointProg, 'p', 2, 8, 0); bindAttr(pointProg, 's', 1, 8, 2); bindAttr(pointProg, 'c', 4, 8, 3); bindAttr(pointProg, 'e', 1, 8, 7);
      gl.drawArrays(gl.POINTS, 0, hazeStart);
      gl.uniform1f(edgeAt, soft ? 1 : Math.min(0.5, 2 / Math.max(1, coreR * 2)));   // the haze and the core: soft, or Denice's edge
      gl.drawArrays(gl.POINTS, hazeStart, firstCore + 1 - hazeStart);
      gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);   // the solid core: source-over
      gl.drawArrays(gl.POINTS, firstCore + 1, 1);
      requestAnimationFrame(frame);
    }
    const clearAttrs = () => { for (let k = 0; k < 8; k++) gl.disableVertexAttribArray(k); };   // each draw enables only its own
    function bindAttr(pr, name, size, stride, offset) {
      const at = gl.getAttribLocation(pr, name);
      gl.enableVertexAttribArray(at); gl.vertexAttribPointer(at, size, gl.FLOAT, false, stride * 4, offset * 4);
    }
    requestAnimationFrame(frame);
    return { set(k) { if (LOOKS[k]) { lookKey = k; } }, look: () => lookKey, layer(v) { layer = v; } };   // layer: all | fog | crust | core
  }

  const api = { create, model, LOOKS };
  if (typeof module !== 'undefined') module.exports = api; else window.DeniceOrbPlanet = api;
})();
