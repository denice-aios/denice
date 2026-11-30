// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux page speech recovery fixture's page code, evaluated through the DevTools protocol in DENICE's own application
/// page (observation and the page's own speak calls only; the fixture never navigates through DevTools). Evaluating
/// <see cref="Define"/> logs the page's speechSynthesis state before anything is spoken and defines
/// window.deniceRecovery(spec), which speaks spec.text with the voice spec.voice under the tag spec.tag. Every event of
/// every utterance, and each state the code checks, is written with console.debug as <see cref="LogPrefix"/> plus JSON, so
/// the fixture reads it from Runtime.consoleAPICalled events even after the follower has navigated the page away. When
/// the interrupted utterance gets its error, the page waits up to 2 s for speaking and pending to clear, logs that state
/// as "settled", and then speaks the outage probe. With spec.wait the returned promise settles on the utterance's end or
/// error, bounded at 10 s; otherwise it returns once speak() has been called.
/// </summary>
internal static class SpeechRecoveryScript
{
    /// <summary>The console prefix of every log entry.</summary>
    internal const string LogPrefix = "denice-recovery ";

    /// <summary>The script that defines window.deniceRecovery.</summary>
    internal const string Define = """
        (() => {
          const sleep = ms => new Promise(r => setTimeout(r, ms));
          const flags = () => ({ speaking: speechSynthesis.speaking, pending: speechSynthesis.pending, paused: speechSynthesis.paused });
          const log = entry => console.debug('denice-recovery ' + JSON.stringify(Object.assign({ origin: location.origin, at: performance.now() }, entry)));
          log(Object.assign({ u: 'page', type: 'defined' }, flags()));
          const voiceNamed = async name => {
            for (let i = 0; i < 100 && !speechSynthesis.getVoices().some(v => v.name === name); i++) await sleep(100);
            return speechSynthesis.getVoices().find(v => v.name === name) || null;
          };
          const say = (tag, text, voice) => {
            const u = new SpeechSynthesisUtterance(text); u.voice = voice; u.lang = voice.lang;
            const done = new Promise(res => { u.addEventListener('end', () => res('end')); u.addEventListener('error', e => res('error:' + e.error)); });
            for (const n of ['start', 'end', 'boundary', 'pause', 'resume', 'error'])
              u.addEventListener(n, e => log(Object.assign({ u: tag, type: e.type, isTrusted: e.isTrusted, charIndex: e.charIndex, charLength: e.charLength, name: e.name, error: e.error }, flags())));
            if (tag === 'interrupted') u.addEventListener('error', async () => {
              const from = performance.now();
              while ((speechSynthesis.speaking || speechSynthesis.pending) && performance.now() - from < 2000) await sleep(10);
              log(Object.assign({ u: tag, type: 'settled', waitedMs: performance.now() - from }, flags()));
              say('outage-probe', 'probe', voice);
            });
            speechSynthesis.speak(u);
            return done;
          };
          window.deniceRecovery = async spec => {
            const voice = await voiceNamed(spec.voice);
            if (!voice) { log({ u: spec.tag, type: 'no-voice', voices: speechSynthesis.getVoices().map(v => v.name) }); return 'no voice ' + spec.voice; }
            const done = say(spec.tag, spec.text, voice);
            if (!spec.wait) return 'speaking';
            return Promise.race([done, sleep(10000).then(() => 'timed out')]);
          };
          return 'defined';
        })()
        """;
}
