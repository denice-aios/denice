// Copyright (c) Denice.ai. All rights reserved.
//
// The Diagnostics browser module: the one fixed piece of JavaScript Denice runs in the page for Diagnostics sound and
// markers. DENICE evaluates this file, then one call of run(operation, args) with JSON arguments (PageModule.Expression).
// It holds only these named operations; a script names neither JavaScript nor a DevTools method. Every answer repeats the
// execution it belongs to and the application-page revision its address carries, so the host can match it.
//
// The signal generation is the one the browser-audio fixtures used (AudioProofPage's ramp: 19,200 stereo samples at
// 48 kHz, sample i of the selected channel level * (i + 1) / 19200, the other channel zero; longer segments loop it) and
// AvSync's flash-and-tone layer (a first press starts a silent oscillator so the stream runs, a second turns the page white
// and starts a 3000 Hz tone for 0.3 s).
globalThis.__deniceDiagnostics ??= (() => {
  const RATE = 48000;
  // The lead's start grid, in steps per second. Chromium starts a buffer source at its start time times the rate and, when
  // that product falls short of a whole frame, reads every sample between two frames, interpolated, so the lead is no longer
  // the samples the host gave. A context's currentTime is its frame count over the rate, which does not always multiply back
  // to a whole frame; a time on this grid does: 1/128 s is exact in a double, and 375 whole frames at RATE.
  const LEAD_GRID = 128;
  const RAMP = 19200;
  const SYNC_HZ = 3000;
  const SYNC_SECONDS = 0.3;
  const executions = new Map();

  const revision = () => {
    const found = /^\?revision=(\d+)$/.exec(location.search);
    return found ? Number(found[1]) : 0;
  };

  const own = execution => {
    let held = executions.get(execution);
    if (!held) {
      held = { contexts: new Map(), played: new Map(), sequences: new Map(), loose: new Set(), sources: new Set() };
      executions.set(execution, held);
    }
    return held;
  };

  const answer = (execution, fields) => Object.assign({ execution, revision: revision() }, fields);

  // A fresh 48 kHz context, running: one at another rate, or one that stays suspended, is closed and refused.
  const fresh = async held => {
    const c = new AudioContext({ sampleRate: RATE });
    held.loose.add(c);
    if (c.sampleRate !== RATE) {
      await c.close();
      held.loose.delete(c);
      throw new Error('the audio context runs at ' + c.sampleRate + ' Hz, not ' + RATE + ' Hz');
    }
    await running(c);
    return c;
  };

  const running = async c => {
    if (c.state === 'closed') {
      throw new Error('the audio context is lost');
    }
    await c.resume();
    if (c.state !== 'running') {
      throw new Error('the audio context stayed ' + c.state);
    }
  };

  const ramp = (c, level, channel) => {
    const buffer = c.createBuffer(2, RAMP, RATE);
    for (const index of channel === 'both' ? [0, 1] : [channel === 'left' ? 0 : 1]) {
      const data = buffer.getChannelData(index);
      for (let i = 0; i < RAMP; i++) {
        data[i] = level * (i + 1) / RAMP;
      }
    }
    return buffer;
  };

  // One segment's source, scheduled at the captured time plus its offset: its plan and the promise of its end.
  const source = (c, held, segment, at) => {
    let node;
    if (segment.waveform === 'ramp') {
      node = c.createBufferSource();
      node.buffer = ramp(c, segment.level, segment.channel);
      node.loop = segment.seconds > RAMP / RATE;
      node.connect(c.destination);
    } else {
      node = c.createOscillator();
      node.frequency.value = segment.frequencyHz;
      const gain = c.createGain();
      gain.gain.value = segment.level;
      const merger = c.createChannelMerger(2);
      node.connect(gain);
      if (segment.channel !== 'right') {
        gain.connect(merger, 0, 0);
      }
      if (segment.channel !== 'left') {
        gain.connect(merger, 0, 1);
      }
      merger.connect(c.destination);
    }
    const start = at + segment.offset;
    const end = start + segment.seconds;
    held.sources.add(node);
    const ended = new Promise(resolve => {
      node.onended = () => {
        held.sources.delete(node);
        resolve({ name: segment.name, contextSeconds: c.currentTime, pageMs: performance.now() });
      };
    });
    node.start(start);
    node.stop(end);
    return { planned: { name: segment.name, start, end }, ended };
  };

  // Every segment against one captured currentTime.
  const schedule = (c, held, segments) => {
    const at = c.currentTime;
    const pageMs = performance.now();
    const output = c.getOutputTimestamp();
    const sources = segments.map(segment => source(c, held, segment, at));
    return {
      evidence: { sampleRate: c.sampleRate, contextSeconds: at, pageMs, output, planned: sources.map(item => item.planned) },
      end: Math.max(...sources.map(item => item.planned.end)),
      ended: Promise.all(sources.map(item => item.ended)),
    };
  };

  // Closes a context whose sources have ended once its output has played past the last scheduled end: a source's end
  // comes when the context has rendered it, and the context reports what has reached its output (getOutputTimestamp),
  // read on each of the page's timer turns. Closing before that drops the audio rendered but not yet delivered. A context
  // that stops running first never gets there and is refused. Answers the output timestamp that reached the end.
  const closePlayed = async (c, end) => {
    for (;;) {
      const output = c.getOutputTimestamp();
      if (output.contextTime >= end) {
        await c.close();
        return output;
      }
      if (c.state !== 'running') {
        throw new Error('the audio context stopped (' + c.state + ') with its output at ' + output.contextTime + ' s, before it played to ' + end + ' s');
      }
      await new Promise(resolve => setTimeout(resolve));
    }
  };

  // The bytes of base64 text as little-endian 32-bit floats: the samples of one channel of a sound the host gives.
  const floats = text => {
    const bytes = Uint8Array.from(atob(text), ch => ch.charCodeAt(0));
    if (bytes.length % 4 !== 0) {
      throw new Error('the samples are not whole 32-bit floats');
    }
    return new Float32Array(bytes.buffer);
  };

  const operations = {
    // Plays the startup warm-up's lead, the static and hum before the thump, once, on a fresh 48 kHz context of
    // this execution, from the samples the host gives, and answers as soon as it is started; the host's release stops it
    // and closes the context. A second lead in the same execution is refused.
    // The startup lead in two steps, so the costly part never sits between the command to play and the planned moment:
    // leadPrepare decodes the samples, opens and resumes a fresh 48 kHz context (its output stream opens now, playing
    // silence) and loads the buffer; leadStart only starts it, at the next step of the lead's grid at least one step ahead.
    async leadPrepare(args) {
      const receivedMs = performance.now();
      const held = own(args.execution);
      if (held.lead) {
        throw new Error('this execution already prepared its lead-in');
      }
      held.lead = { started: false };
      const left = floats(args.left);
      const right = floats(args.right);
      if (left.length !== right.length || left.length === 0) {
        throw new Error('the lead-in channels differ in length or are empty');
      }
      const c = await fresh(held);
      const buffer = c.createBuffer(2, left.length, RATE);
      buffer.copyToChannel(left, 0);
      buffer.copyToChannel(right, 1);
      const node = c.createBufferSource();
      node.buffer = buffer;
      node.connect(c.destination);
      held.sources.add(node);
      node.onended = () => held.sources.delete(node);
      held.lead.node = node;
      held.lead.context = c;
      return answer(args.execution, { frames: left.length, receivedMs, preparedMs: performance.now(), state: c.state });
    },

    leadStart(args) {
      const receivedMs = performance.now();
      const held = own(args.execution);
      if (!held.lead || !held.lead.node) {
        throw new Error('this execution has no prepared lead-in');
      }
      if (held.lead.started) {
        throw new Error('this execution already started its lead-in');
      }
      held.lead.started = true;
      // At least one step ahead, so the start time is never already past: Chromium would start it at currentTime instead.
      const at = (Math.floor(held.lead.context.currentTime * LEAD_GRID) + 2) / LEAD_GRID;
      held.lead.node.start(at);
      return answer(args.execution, { contextSeconds: at, receivedMs, startedMs: performance.now() });
    },

    async tone(args) {
      const held = own(args.execution);
      const c = await fresh(held);
      const played = schedule(c, held, [{ name: args.name, waveform: 'sine', offset: 0, seconds: args.seconds, level: args.level, channel: args.channel, frequencyHz: args.frequencyHz }]);
      const ended = await played.ended;
      const drained = await closePlayed(c, played.end);
      held.loose.delete(c);
      return answer(args.execution, Object.assign({ name: args.name, ended }, played.evidence, { drained }));
    },

    async schedule(args) {
      const held = own(args.execution);
      if (held.sequences.has(args.name)) {
        throw new Error('the sequence ' + args.name + ' is already playing');
      }
      let c;
      if (args.open) {
        if (held.contexts.has(args.context)) {
          throw new Error('this execution already owns the audio context ' + args.context);
        }
        c = await fresh(held);
        held.loose.delete(c);
        held.contexts.set(args.context, c);
      } else {
        c = held.contexts.get(args.context);
        if (!c) {
          throw new Error('this execution has no audio context ' + args.context);
        }
        await running(c);
      }
      const played = schedule(c, held, args.segments);
      held.sequences.set(args.name, { c, context: args.context, keepOpen: args.keepOpen, end: played.end, ended: played.ended });
      return answer(args.execution, Object.assign({ name: args.name, context: args.context }, played.evidence));
    },

    async finish(args) {
      const held = own(args.execution);
      const sequence = held.sequences.get(args.name);
      if (!sequence) {
        throw new Error('the sequence ' + args.name + ' is not playing');
      }
      const ended = await sequence.ended;
      held.sequences.delete(args.name);
      held.played.set(sequence.context, Math.max(held.played.get(sequence.context) ?? 0, sequence.end));
      const output = sequence.c.getOutputTimestamp();
      if (sequence.keepOpen) {
        return answer(args.execution, { name: args.name, context: sequence.context, ended, output, pageMs: performance.now() });
      }
      const drained = await closePlayed(sequence.c, held.played.get(sequence.context));
      held.contexts.delete(sequence.context);
      held.played.delete(sequence.context);
      return answer(args.execution, { name: args.name, context: sequence.context, ended, output, drained, pageMs: performance.now() });
    },

    async close(args) {
      const held = own(args.execution);
      const c = held.contexts.get(args.context);
      if (!c) {
        throw new Error('this execution has no audio context ' + args.context);
      }
      const end = held.played.get(args.context) ?? 0;
      held.contexts.delete(args.context);
      held.played.delete(args.context);
      if (c.state === 'closed') {
        throw new Error('the audio context ' + args.context + ' is lost');
      }
      const drained = await closePlayed(c, end);
      return answer(args.execution, { context: args.context, state: c.state, drained, pageMs: performance.now() });
    },

    arm(args) {
      const held = own(args.execution);
      const layer = document.createElement('div');
      let c = null;
      layer.style.cssText = 'position:fixed;left:0;top:0;width:100vw;height:100vh;z-index:2147483647;background:transparent';
      layer.addEventListener('pointerdown', () => {
        if (!c) {
          c = new AudioContext();
          held.loose.add(c);
          const silent = c.createGain();
          silent.gain.value = 0;
          const keep = c.createOscillator();
          keep.connect(silent).connect(c.destination);
          keep.start();
          held.sources.add(keep);
          return;
        }
        const gain = c.createGain();
        gain.gain.value = 0.5;
        const tone = c.createOscillator();
        tone.frequency.value = SYNC_HZ;
        tone.connect(gain).connect(c.destination);
        layer.style.background = '#fff';
        tone.start();
        tone.stop(c.currentTime + SYNC_SECONDS);
        setTimeout(() => layer.remove(), SYNC_SECONDS * 1000);
      });
      document.body.appendChild(layer);
      return answer(args.execution, { x: Math.round(innerWidth / 2), y: Math.round(innerHeight / 2) });
    },

    // Web Audio's repair (#335): checks the page's live audio session, every context not closed of the other executions
    // that hold no startup lead, resuming any that is not running (each stays its caller's and keeps playing); when that
    // session has ended it opens a silent 48 kHz context of this execution instead, which its release closes. The startup
    // lead's execution is never touched. Plays nothing and starts no recording. Answers once every checked context's
    // output time has advanced; one that stops running first is refused.
    async recoverWebAudio(args) {
      const held = own(args.execution);
      const live = [...executions.values()].filter(other => other !== held && !other.lead)
        .flatMap(other => [...other.loose, ...other.contexts.values()])
        .filter(c => c.state !== 'closed');
      const woke = live.filter(c => c.state !== 'running').length;
      for (const c of live) {
        await running(c);
      }
      const checked = live.length ? live : [await fresh(held)];
      const from = checked.map(c => c.getOutputTimestamp().contextTime);
      for (;;) {
        const stopped = checked.find(c => c.state !== 'running');
        if (stopped) {
          throw new Error('the audio context stopped (' + stopped.state + ') before its output time advanced');
        }
        const now = checked.map(c => c.getOutputTimestamp().contextTime);
        if (now.every((time, i) => time > from[i])) {
          return answer(args.execution, { checked: checked.length, woke, opened: live.length ? 0 : 1, from: from[0], contextTime: now[0], pageMs: performance.now() });
        }
        await new Promise(resolve => setTimeout(resolve));
      }
    },

    async release(args) {
      const held = executions.get(args.execution);
      executions.delete(args.execution);
      if (held) {
        for (const node of held.sources) {
          try {
            node.stop();
          } catch {
            // A source that never started or already stopped has nothing to stop.
          }
        }
        const contexts = [...held.loose, ...held.contexts.values()].filter(c => c.state !== 'closed');
        await Promise.all(contexts.map(c => c.close().catch(() => undefined)));
      }
      return answer(args.execution, {});
    },
  };

  return {
    run(operation, args) {
      if (!Object.hasOwn(operations, operation)) {
        throw new Error('the Diagnostics module has no operation ' + operation);
      }
      return operations[operation](args);
    },
  };
})();
