// SPIKE (throwaway): the one browser display, self-contained. DeniceDisplay.mount(region) builds the mock-up's markup
// inside any positioned layout region. The host (Denice) owns the embedded instance and its tabs; this control is the
// chrome. It reports where the tab must be drawn every animation frame, sends the button and address-bar commands, and
// shows the active tab's state. Channel: console "DISPLAY {json}" to the host; window.deniceDisplayEvent(evt) back.
(function () {
  'use strict';
  const LOCK = '<rect x="5" y="11" width="14" height="9" rx="2"/><path d="M8 11V8a4 4 0 0 1 8 0v3"/>';
  const WARN = '<path d="M12 4l9 16H3z"/><path d="M12 10v4M12 17v.5"/>';
  const MARKUP =
    '<div class="display" id="display">' +
    '<div class="browser" id="browser">' +
    '<div class="bar">' +
    '<button class="ib" id="back" title="Back" aria-label="Back" disabled><svg viewBox="0 0 24 24"><path d="M15 5l-7 7 7 7"/></svg></button>' +
    '<button class="ib" id="fwd" title="Forward" aria-label="Forward" disabled><svg viewBox="0 0 24 24"><path d="M9 5l7 7-7 7"/></svg></button>' +
    '<button class="ib" id="reload" title="Reload" aria-label="Reload"><svg viewBox="0 0 24 24"><path d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7"/></svg></button>' +
    '<form class="url secure" id="urlform"><svg viewBox="0 0 24 24" id="lock">' + LOCK + '</svg><input id="url" aria-label="Address" spellcheck="false" autocomplete="off"></form>' +
    '<button class="ib" id="hide" title="Move the display away" aria-label="Move the display away"><svg viewBox="0 0 24 24"><path d="M9 6l6 6-6 6"/></svg></button>' +
    '</div>' +
    '<div class="view" id="view"><div class="prog" id="prog"></div></div>' +
    '</div></div>';

  function send(cmd, extra) {
    console.log('DISPLAY ' + JSON.stringify(Object.assign({ cmd: cmd }, extra || {})));
  }

  function mount(region) {
    region.classList.add('denice-display-region');
    region.insertAdjacentHTML('beforeend', MARKUP);
    const $ = (id) => region.querySelector('#' + id);
    const display = $('display'), browser = $('browser'), view = $('view'), prog = $('prog');
    const url = $('url'), form = $('urlform'), lock = $('lock');
    let state = null, last = '', progTimer = 0;

    $('back').onclick = () => send('back');
    $('fwd').onclick = () => send('forward');
    $('reload').onclick = () => send('reload');
    $('hide').onclick = () => { display.classList.add('away'); send('log', { text: 'display moved away' }); };
    url.addEventListener('focus', () => url.select());
    form.onsubmit = (e) => {
      e.preventDefault();
      let u = url.value.trim();
      if (!/^https?:\/\//.test(u)) u = 'https://' + u;
      url.blur();
      send('navigate', { url: u });
    };

    function rect(el) {
      const r = el.getBoundingClientRect();
      return [r.left, r.top, r.width, r.height];
    }

    // Where the host draws: the tab inside .view, the frost under .browser, the progress line over the tab.
    function report() {
      const cs = getComputedStyle(browser);
      const geo = {
        view: rect(view),
        browser: rect(browser),
        radius: parseFloat(cs.borderTopLeftRadius) || 0,
        border: parseFloat(cs.borderTopWidth) || 0,
        prog: rect(prog),
        opacity: parseFloat(getComputedStyle(display).opacity),
        away: display.classList.contains('away'),
        dark: matchMedia('(prefers-color-scheme: dark)').matches,
      };
      const json = JSON.stringify(geo);
      if (json !== last) {
        last = json;
        send('geo', geo);
      }
      requestAnimationFrame(report);
    }
    requestAnimationFrame(report);

    function progress(s, prev) {
      // The mock-up's line: from 0 it grows (width .5s), and 520 ms after the load it shrinks back to 0.
      if (s.loading && !(prev && prev.loading)) {
        clearTimeout(progTimer);
        prog.style.transition = 'none';
        prog.style.width = '0';
        prog.getBoundingClientRect();
        prog.style.transition = '';
      }
      if (s.loading) {
        prog.style.width = Math.max(8, Math.round(s.progress * 100)) + '%';
      } else if (prev && prev.loading) {
        prog.style.width = '100%';
        clearTimeout(progTimer);
        progTimer = setTimeout(() => { prog.style.width = '0'; }, 520);
      }
    }

    function apply(s) {
      const prev = state;
      state = s;
      if (document.activeElement !== url) url.value = s.url || '';
      const secure = (s.url || '').startsWith('https:');
      form.className = 'url ' + (secure ? 'secure' : 'insecure');
      lock.innerHTML = secure ? LOCK : WARN;
      $('back').disabled = !s.canGoBack;
      $('fwd').disabled = !s.canGoForward;
      progress(s, prev && prev.tab === s.tab ? prev : null);
    }

    return {
      element: display,
      apply: apply,
      show: () => { display.classList.remove('away'); send('log', { text: 'display brought back' }); },
      hide: () => $('hide').click(),
      center: (id) => { const r = $(id).getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; },
    };
  }

  window.DeniceDisplay = { mount: mount, send: send };
})();
