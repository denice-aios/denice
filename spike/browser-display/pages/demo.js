// SPIKE (throwaway): the recorded demo. Every click and key goes in as an NSEvent posted into the app's own Cocoa queue
// (host "click" / "type"), so it takes the real input path: NSApp queue -> MacGpuWindow.HandleEvent -> hit test -> CEF.
// "Bring the display back", "light/dark", "create a hidden tab" and "swap" are the mock-up's demo-panel actions.
(function () {
  'use strict';
  let state = null, stats = null;
  const send = (cmd, extra) => DeniceDisplay.send(cmd, extra);
  const wait = (ms) => new Promise((r) => setTimeout(r, ms));
  const q = (id) => document.getElementById(id);
  const caption = (n, text) => {
    q('caption').innerHTML = '<b>' + n + '</b> ' + text;
    send('log', { text: 'STEP ' + n + ' ' + text.replace(/<[^>]+>/g, '') });
  };
  const click = (el) => {
    const r = el.getBoundingClientRect();
    send('click', { x: r.left + r.width / 2, y: r.top + r.height / 2 });
  };
  const clickLink = (href) => send('clickTab', { selector: 'a[href="' + href + '"]' });
  async function waitFor(pred, ms) {
    const end = Date.now() + ms;
    while (Date.now() < end) {
      if (pred()) return true;
      await wait(50);
    }
    send('log', { text: 'demo wait timed out' });
    return false;
  }
  const loaded = (url) => waitFor(() => state && !state.loading && state.url === url, 8000);
  async function freshStats() {
    stats = null;
    send('stats');
    await waitFor(() => stats, 2000);
    return stats;
  }
  const hiddenFrames = (s, id) => (s.find((t) => t.id === id) || {}).framesWhileHidden;

  window.demo = {
    event: (evt) => {
      if (evt.type === 'state') state = evt;
      if (evt.type === 'stats') stats = evt.tabs;
    },
  };

  // A short check of the slide out and back (no captions), used while tuning.
  window.startSlideCheck = async () => {
    await loaded('https://denice.ai/');
    await wait(1500);
    click(q('hide'));
    await wait(2000);
    window.display.show();
    await wait(2000);
    send('done');
  };

  window.startDemo = async () => {
    await loaded('https://denice.ai/');
    await wait(800);
    caption('1.', 'Denice’s GPU scene with <b>one display</b>. It shows one tab of the embedded browser instance (starting state: one tab). The page colour is the system default (this Mac: dark), frosted over the scene.');
    await wait(5000);

    caption('2.', 'The Diagnostics button, upper right (JARVIS control-button style, pulse-line icon): pressed, then released.');
    click(q('diag'));
    await wait(1600);
    click(q('diag'));
    await wait(1400);

    caption('3.', 'A click on a link inside the page: the next page slides in from the right, and the progress line runs.');
    clickLink('https://denice.ai/docs');
    await loaded('https://denice.ai/docs');
    await wait(2600);

    caption('4.', 'Typing an address in the address bar, then Return: again in from the right.');
    click(q('url'));
    await wait(600);
    send('type', { text: 'denice.ai/status', enter: true });
    await loaded('https://denice.ai/status');
    await wait(2600);

    caption('5.', 'Back: the page slides in from the left.');
    click(q('back'));
    await loaded('https://denice.ai/docs');
    await wait(2000);
    click(q('back'));
    await loaded('https://denice.ai/');
    await wait(2200);

    caption('6.', 'Forward: in from the right.');
    click(q('fwd'));
    await loaded('https://denice.ai/docs');
    await wait(2400);

    caption('7.', 'Reload: a fade.');
    click(q('reload'));
    await wait(600);
    await loaded('https://denice.ai/docs');
    await wait(2200);

    caption('8.', 'An http address: the lock becomes a warning icon.');
    click(q('url'));
    await wait(600);
    send('type', { text: 'http://example.test/', enter: true });
    await loaded('http://example.test/');
    await wait(3000);

    caption('9.', 'A link back to https: the lock again.');
    clickLink('https://denice.ai/');
    await loaded('https://denice.ai/');
    await wait(2600);

    caption('10.', 'The move-away button: the display slides out to the right of the screen.');
    click(q('hide'));
    await wait(2800);

    caption('11.', 'Brought back: it comes in from the right.');
    window.display.show();
    await wait(2800);

    caption('12.', 'Light: the app’s macOS appearance set to light. The system default page colour is now light, still frosted over the scene.');
    send('scheme', { mode: 'light' });
    await wait(4000);

    caption('13.', 'Light: a link (in from the right), then Back (in from the left).');
    clickLink('https://denice.ai/status');
    await loaded('https://denice.ai/status');
    await wait(2200);
    click(q('back'));
    await loaded('https://denice.ai/');
    await wait(2200);

    caption('14.', 'Light: out to the right, and back in from the right.');
    click(q('hide'));
    await wait(2600);
    window.display.show();
    await wait(2800);

    caption('15.', 'Dark again: the app follows macOS (dark) once more.');
    send('scheme', { mode: 'system' });
    await wait(3500);

    caption('16.', 'A second tab is created <b>hidden</b> in the embedded browser. The display still shows tab 1.');
    send('create', { url: 'https://denice.ai/status' });
    await wait(3000);
    let s = await freshStats();
    caption('16.', 'A second tab is created <b>hidden</b>. Frames tab 2 painted while hidden: <b>' + hiddenFrames(s, 2) + '</b>.');
    await wait(3200);

    caption('17.', 'Swap: tab 2 fades into the display; tab 1 is hidden.');
    send('swap', { tab: 2 });
    await wait(3000);

    caption('18.', 'Tab 2 has its own history: a link in from the right.');
    clickLink('https://denice.ai/');
    await loaded('https://denice.ai/');
    await wait(2600);

    s = await freshStats();
    caption('19.', 'Swap back to tab 1: a fade. Its page and its history are intact (Back is enabled). Frames tab 1 painted while hidden: <b>' + hiddenFrames(s, 1) + '</b>.');
    send('swap', { tab: 1 });
    await wait(4200);

    s = await freshStats();
    caption('20.', 'End: ' + s.length + ' tabs in the embedded browser, one shown at a time. Frames painted while hidden: tab 1 <b>' + hiddenFrames(s, 1) + '</b>, tab 2 <b>' + hiddenFrames(s, 2) + '</b>.');
    await wait(3500);
    send('done');
  };
})();
