#!/usr/bin/env node
// Copyright (c) Denice.ai. All rights reserved.
//
// Renders the boot show's data files from the approved design page (denice-design-site design/orb-startup.html), once,
// into the app: the AAIE mark's points (aaie-mark.json) and the Inviting sound (inviting.wav). The design page is the visual
// spec; the app owns these files and never reads the design site.
//
//   node eng/boot-show/render-boot-data.mjs <design-site>/design <chrome-executable>
//
// The mark is read from brand/aaie-logo-02-points.js with the light the startup page gives each colour
// (orb-startup.js: DeniceOrb.readMark(window.AAIE_MARK_POINTS, { n: ..., t: ..., w: ... })), at MARK_POINTS points, one for
// each of the orb's core points: the trace's own points, each followed by one more along its stroke, half way to its nearest
// point of the same colour that no other point has already been joined to.
// The sound is the startup page itself, run in headless Chrome with an OfflineAudioContext in place of its AudioContext and
// a seeded Math.random, so the page's own invitingSound renders the same samples every time. The WAV starts LEAD seconds
// before the jitter (invitingSound's surge starts at J - 0.08 s) and carries one cue point at the jitter, which the host
// lines up with the jitter it draws.
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import vm from 'node:vm';

const [designArg, chrome] = process.argv.slice(2);
if (!designArg || !chrome) {
  console.error('usage: render-boot-data.mjs <design-site>/design <chrome-executable>');
  process.exit(2);
}

const design = resolve(designArg);
const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..');
const boot = join(repo, 'src', 'Denice.Desktop', 'Boot');
const RATE = 48000;   // the mixer's rate (MixerCore.SampleRate)
const LEAD = 0.08;    // invitingSound's surge starts 0.08 s before the jitter
const START = 0.05;   // the page starts its sound 0.05 s after Play (start(): audio.currentTime + 0.05)
const JITTER = 2.0;   // the page's jitter beat (orb-startup.js BEATS: jitter from 2.0)
const MARK_POINTS = 12000;   // the orb's core points (OrbParticles.CoreCount)

writeMark();
writeSound('inviting.wav');

function writeMark() {
  const sandbox = { window: {} };
  vm.runInNewContext(readFileSync(join(design, 'brand', 'aaie-logo-02-points.js'), 'utf8'), sandbox);
  const encoded = sandbox.window.AAIE_MARK_POINTS;
  const startup = readFileSync(join(design, 'orb-startup.js'), 'utf8');
  const light = /readMark\(window\.AAIE_MARK_POINTS,\s*(\{[^}]*\})\)/.exec(startup);
  if (!light) {
    throw new Error('orb-startup.js no longer reads the mark with its colours.');
  }

  const colours = vm.runInNewContext('(' + light[1] + ')');
  const traced = [];
  for (let i = 0; i + 7 <= encoded.length; i += 7) {
    traced.push([encoded[i], Number(encoded.substr(i + 1, 3)), Number(encoded.substr(i + 4, 3))]);
  }

  const points = alongStrokes(traced, MARK_POINTS);

  const head = {
    source: 'denice-design-site design/brand/aaie-logo-02-points.js, traced from brand/aaie-logo-assembled-02.png',
    centre: 500,
    half: 499,
    light: { n: colours.n, t: colours.t, w: colours.w },
  };
  const lines = [
    '{',
    `  "source": ${JSON.stringify(head.source)},`,
    `  "centre": ${head.centre},`,
    `  "half": ${head.half},`,
    `  "light": ${JSON.stringify(head.light)},`,
    '  "points": [',
    points.map((p) => '    ' + JSON.stringify(p)).join(',\n'),
    '  ]',
    '}',
    '',
  ];
  writeFileSync(join(boot, 'aaie-mark.json'), lines.join('\n'));
  console.log(`aaie-mark.json: ${points.length} points`);
}

/** The traced points, each followed by one more half way to its nearest unjoined point of its colour, up to `count`. */
function alongStrokes(traced, count) {
  if (count < traced.length || count > traced.length * 2) {
    throw new Error(`The trace has ${traced.length} points; ${count} cannot be made by adding one along the stroke after each.`);
  }

  const joined = new Set();
  const points = [];
  traced.forEach((p, i) => {
    points.push(p);
    if (points.length + traced.length - i - 1 >= count) {
      return;
    }

    let best = -1, bestDistance = Infinity;
    traced.forEach((q, j) => {
      const d = (q[1] - p[1]) ** 2 + (q[2] - p[2]) ** 2;
      if (j !== i && q[0] === p[0] && d > 0 && d < bestDistance && !joined.has(Math.min(i, j) + ':' + Math.max(i, j))) {
        best = j;
        bestDistance = d;
      }
    });
    joined.add(Math.min(i, best) + ':' + Math.max(i, best));
    points.push([p[0], (p[1] + traced[best][1]) / 2, (p[2] + traced[best][2]) / 2]);
  });
  return points;
}

function writeSound(name) {
  const work = mkdtempSync(join(tmpdir(), 'denice-boot-'));
  try {
    const page = readFileSync(join(design, 'orb-startup.html'), 'utf8')
      .replace('<head>', '<head>\n<base href="' + pathToFileURL(design + '/').href + '">\n<script>' + shim() + '</script>')
      .replace('</body>', '<script>' + drive() + '</script>\n</body>');
    const file = join(work, 'render.html');
    writeFileSync(file, page);
    const dom = execFileSync(chrome, ['--headless', '--disable-gpu', '--allow-file-access-from-files', '--autoplay-policy=no-user-gesture-required',
      '--virtual-time-budget=60000', '--dump-dom', pathToFileURL(file).href], { encoding: 'utf8', maxBuffer: 1 << 28 });
    const match = /<pre id="denice-render">([^<]*)<\/pre>/.exec(dom);
    if (!match) {
      throw new Error('The startup page did not render its sound: ' + (/<pre id="denice-error">([^<]*)<\/pre>/.exec(dom)?.[1] ?? 'no output'));
    }

    const [left, right] = match[1].split(',').map((b) => new Float32Array(new Uint8Array(Buffer.from(b, 'base64')).buffer));
    writeFileSync(join(boot, name), wav(left, right));
    console.log(`${name}: ${(left.length / RATE).toFixed(3)} s`);
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

/** Runs before the page: a seeded Math.random, no reduced-motion preference, and an AudioContext that renders offline. */
function shim() {
  return `(function () {
  let a = 1;
  Math.random = () => { a = (a + 0x6D2B79F5) >>> 0; let t = a; t = Math.imul(t ^ (t >>> 15), t | 1); t ^= t + Math.imul(t ^ (t >>> 7), t | 61); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
  class RenderedContext extends OfflineAudioContext {
    constructor() { super(2, ${RATE} * 8, ${RATE}); window.__deniceContext = this; }
    get state() { return 'running'; }
    resume() { return Promise.resolve(); }
  }
  window.AudioContext = RenderedContext;
  const media = window.matchMedia.bind(window);
  window.matchMedia = (q) => (q.includes('prefers-reduced-motion') ? { matches: false, addEventListener() {}, removeEventListener() {} } : media(q));
})();`;
}

/** Runs after the page: presses Play, renders, and writes each channel from the jitter's lead to the end of the tail. */
function drive() {
  return `(function () {
  const out = (id, text) => { const p = document.createElement('pre'); p.id = id; p.textContent = text; document.body.append(p); };
  try {
    const play = [...document.querySelectorAll('button')].find((b) => b.textContent === 'Play');
    play.click();
    const ctx = window.__deniceContext;
    const jitter = Math.round((${START} + ${JITTER}) * ${RATE}), from = jitter - Math.round(${LEAD} * ${RATE});
    ctx.startRendering().then((buffer) => {
      const l = buffer.getChannelData(0), r = buffer.getChannelData(1);
      let end = l.length;
      while (end > from && Math.abs(l[end - 1]) < 3e-5 && Math.abs(r[end - 1]) < 3e-5) end--;
      const b64 = (x) => { const u = new Uint8Array(x.slice(from, end).buffer); let s = ''; for (let i = 0; i < u.length; i += 8192) s += String.fromCharCode.apply(null, u.subarray(i, i + 8192)); return btoa(s); };
      out('denice-render', b64(l) + ',' + b64(r));
    }, (e) => out('denice-error', String(e)));
  } catch (e) { out('denice-error', String(e && e.stack || e)); }
})();`;
}

/** A 16-bit stereo PCM WAV at the mixer's rate, with one cue point at the jitter. */
function wav(left, right) {
  const frames = left.length;
  const data = Buffer.alloc(frames * 4);
  const pcm = (v) => Math.max(-32768, Math.min(32767, Math.round(v * 32767)));
  for (let i = 0; i < frames; i++) {
    data.writeInt16LE(pcm(left[i]), i * 4);
    data.writeInt16LE(pcm(right[i]), i * 4 + 2);
  }

  const fmt = Buffer.alloc(24);
  fmt.write('fmt ', 0); fmt.writeUInt32LE(16, 4); fmt.writeUInt16LE(1, 8); fmt.writeUInt16LE(2, 10);
  fmt.writeUInt32LE(RATE, 12); fmt.writeUInt32LE(RATE * 4, 16); fmt.writeUInt16LE(4, 20); fmt.writeUInt16LE(16, 22);
  const cueAt = Math.round(LEAD * RATE);
  const cue = Buffer.alloc(12 + 24);
  cue.write('cue ', 0); cue.writeUInt32LE(4 + 24, 4); cue.writeUInt32LE(1, 8);
  cue.writeUInt32LE(1, 12); cue.writeUInt32LE(cueAt, 16); cue.write('data', 20); cue.writeUInt32LE(0, 24); cue.writeUInt32LE(0, 28); cue.writeUInt32LE(cueAt, 32);
  const head = Buffer.alloc(8);
  head.write('data', 0); head.writeUInt32LE(data.length, 4);
  const body = Buffer.concat([Buffer.from('WAVE'), fmt, cue, head, data]);
  const riff = Buffer.alloc(8);
  riff.write('RIFF', 0); riff.writeUInt32LE(body.length, 4);
  return Buffer.concat([riff, body]);
}
