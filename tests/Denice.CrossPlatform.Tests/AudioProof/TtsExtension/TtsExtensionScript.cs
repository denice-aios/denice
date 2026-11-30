// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech proof's page case, evaluated through the DevTools protocol in DENICE's own application page, so
/// the speech extension's content script runs where it does in the product. Evaluating <see cref="Define"/> defines
/// window.ttsExtension(spec), which speaks three utterances with the extension's voice and records every event with raw
/// performance.now() times (the driver's page clock) and the speaking and paused flags around pause and cancel. Bounded
/// within the driver's 60 s case limit: 10 s for the page to list the voice and 27 s for the three utterances (about 7 s
/// when all goes well). The driver calls it once the extension's worker has connected and declared its voice.
/// </summary>
internal static class TtsExtensionScript
{
    /// <summary>The script that defines window.ttsExtension.</summary>
    internal const string Define = """
        window.ttsExtension = async function (spec) {
          const sleep = ms => new Promise(r => setTimeout(r, ms));
          const within = (p, ms, what) => Promise.race([p, sleep(ms).then(() => { throw new Error(what + ' timed out'); })]);
          const r = { events: [], phases: {}, page: location.href };
          const listed = () => speechSynthesis.getVoices();
          const voices = () => listed().map(v => ({ name: v.name, lang: v.lang, localService: v.localService, voiceURI: v.voiceURI, isDefault: v.default }));
          for (let i = 0; i < 100 && !listed().some(v => v.name === spec.voice); i++) await sleep(100);
          r.voices = voices();
          const voice = listed().find(v => v.name === spec.voice);
          if (!voice) { r.error = 'the voice was not listed within 10 s'; return r; }
          const flags = () => ({ at: performance.now(), speaking: speechSynthesis.speaking, paused: speechSynthesis.paused, pending: speechSynthesis.pending });
          const count = (tag, type) => r.events.filter(e => e.u === tag && e.type === type).length;
          const until = async (test, ms) => { for (let i = 0; i < ms / 5; i++) { if (test()) return true; await sleep(5); } return test(); };
          const say = (tag, text) => {
            const u = new SpeechSynthesisUtterance(text); u.voice = voice; u.lang = voice.lang;
            for (const n of ['start', 'end', 'boundary', 'pause', 'resume', 'error', 'mark'])
              u.addEventListener(n, e => r.events.push({ u: tag, type: e.type, isTrusted: e.isTrusted, charIndex: e.charIndex, charLength: e.charLength, elapsedTime: e.elapsedTime, name: e.name, error: e.error, at: performance.now() }));
            const done = new Promise(res => { u.addEventListener('end', () => res('end')); u.addEventListener('error', e => res('error:' + e.error)); });
            speechSynthesis.speak(u); return done;
          };
          try {
            r.fullResult = await within(say('full', spec.texts[0]), 6000, 'full utterance');
            const second = say('paused', spec.texts[1]);
            r.pauseAfterWord = await until(() => count('paused', 'boundary') >= 2, 4000);
            r.phases.pauseCalled = flags(); speechSynthesis.pause();
            await sleep(1200);
            r.phases.whilePaused = flags(); r.boundariesWhilePaused = count('paused', 'boundary');
            r.phases.resumeCalled = flags(); speechSynthesis.resume();
            r.pausedResult = await within(second, 8000, 'paused utterance');
            r.phases.afterPaused = flags();
            const third = say('cancelled', spec.texts[2]);
            r.cancelAfterWord = await until(() => count('cancelled', 'boundary') >= 2, 4000);
            r.phases.cancelCalled = flags(); speechSynthesis.cancel();
            r.cancelledResult = await within(third, 3000, 'cancelled utterance');
            await sleep(800); r.phases.afterCancel = flags();
          } catch (e) { r.error = e.message; }
          return r;
        };
        'defined'
        """;
}
