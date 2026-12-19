/* The design site's one menu. Every page has <nav class="pg-nav" data-site-nav></nav> and loads this file; the list of
 * pages is here and nowhere else. Links are resolved from this file's own address, so they are right from any folder. */
(function () {
  'use strict';
  const PAGES = [
    ['style-guide.html', 'Style guide'],
    ['layouts.html', 'Layouts'],
    ['display.html', 'Display'],
    ['components.html', 'Components'],
    ['conversation/conversation.html', 'Speech control'],
    ['diagnostics.html', 'Diagnostics'],
    ['machine-facts.html', 'Machine facts'],
    ['orb-startup.html', 'Orb startup'],
    ['script-language.html', 'Script language'],
  ];
  const root = new URL('.', document.currentScript.src);
  const here = location.href.split(/[?#]/)[0];
  document.querySelectorAll('nav[data-site-nav]').forEach((nav) => {
    nav.setAttribute('aria-label', 'Design pages');
    const brand = document.createElement('a');
    brand.className = 'pg-brand'; brand.href = new URL(PAGES[0][0], root).href; brand.textContent = 'Denice design';
    nav.replaceChildren(brand, ...PAGES.map(([file, name]) => {
      const a = document.createElement('a');
      a.href = new URL(file, root).href; a.textContent = name;
      if (a.href === here) a.setAttribute('aria-current', 'page');
      return a;
    }));
  });
})();

/* The design pages' window frame harness and the one zoom to fit. NOT part of Denice: they only show Denice's windows and
 * parts on a web page. Every drawing is shown whole, scaled to the space it is given (Tim: "make all the displays auto
 * zoom to fit"); the window inside is still its own width x height points, so nothing in the design changes.
 *
 * Fit(el, { maxHeight, max }) -> { box, refit(), scale() }
 * - el is drawn at its own size (its CSS width and height); Fit wraps it in a box that takes the width the page gives it
 *   and shows el scaled to that width and centred in it, never cropped, keeping its shape, never above max (default 1) and never taller
 *   than maxHeight (a number or a function; default 85% of the window). It re-fits whenever the box, el or the window
 *   changes size.
 *
 * WindowFrame(host, { width, height, onResize(w, h), fit }) -> { stage, setSize(w, h), size(), scale, viewport }
 * - The stage is exactly width x height CSS px (= window points), shown with Fit inside a title bar that says the size.
 * - Type a size, pick a preset or drag the corner grip. Minimum 800 x 600 (Tim's smallest supported window).
 * - opts.fit: no size tools and no grip, and the frame fits the viewport's height as the page sets it. */
(function () {
  'use strict';

  function Fit(el, opts) {
    const o = Object.assign({ max: 1, maxHeight: () => innerHeight * 0.85 }, opts);
    const box = document.createElement('div');
    box.className = 'pg-fit';
    el.replaceWith(box); box.append(el);
    el.classList.add('pg-fit-in');
    let s = 1;
    function refit() {
      const w = el.offsetWidth, hh = el.offsetHeight;
      if (!w || !hh) return;
      const maxH = typeof o.maxHeight === 'function' ? o.maxHeight() : o.maxHeight;
      s = Math.min(o.max, box.clientWidth / w, maxH > 0 ? maxH / hh : Infinity);
      el.style.transform = s === 1 ? '' : 'scale(' + s + ')';
      // The box always keeps the full width the page gives it; only its height follows the drawing. (Capping its width at
      // the drawing's shown width made every later fit measure that cap, so a drawing measured small once stayed small.)
      el.style.left = Math.max(0, Math.floor((box.clientWidth - w * s) / 2)) + 'px';
      box.style.height = Math.ceil(hh * s) + 'px';
      box.dispatchEvent(new CustomEvent('pg-fit', { detail: { scale: s } }));
    }
    if (window.ResizeObserver) { const ro = new ResizeObserver(() => refit()); ro.observe(box); ro.observe(el); }
    addEventListener('resize', refit);
    requestAnimationFrame(refit);
    refit();
    return { box, refit, scale: () => s };
  }
  window.DesignPages = Object.assign(window.DesignPages || {}, { Fit });

  if (!window.DeniceUI) return;   // a page without Denice's components uses only the menu and Fit
  const { h } = window.DeniceUI;
  const MIN_W = 800, MIN_H = 600, MAX_W = 3840, MAX_H = 2160, TITLE = 28;
  const PRESETS = [[800, 600], [1024, 768], [1280, 800], [1440, 900], [1920, 1080], [2560, 1440]];

  function WindowFrame(host, opts) {
    let W = opts.width || 1280, H = opts.height || 800;
    const wIn = h('input', { class: 'pg-num', type: 'number', min: MIN_W, max: MAX_W, step: 4, 'aria-label': 'Window width (points)' });
    const hIn = h('input', { class: 'pg-num', type: 'number', min: MIN_H, max: MAX_H, step: 4, 'aria-label': 'Window height (points)' });
    const presets = h('div', { class: 'pg-seg' }, PRESETS.map(([pw, ph]) =>
      h('button', { class: 'pg-btn', type: 'button', text: pw + ' × ' + ph, onclick: () => setSize(pw, ph) })));
    const tools = h('div', { class: 'pg-tools' }, [h('span', { class: 'pg-small pg-soft', text: 'Window' }), wIn, h('span', { text: '×' }), hIn, presets]);
    const size = h('span', { class: 'pg-size' });
    const titlebar = h('div', { class: 'pg-titlebar' }, [h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }),
      h('b', { text: 'Denice' }), size]);
    const stage = h('div', { class: 'pg-stage' });
    const grip = h('div', { class: 'pg-grip', title: 'Drag to resize the window', 'aria-hidden': 'true' });
    const win = h('div', { class: 'pg-window' }, [titlebar, stage, grip]);
    const viewport = h('div', { class: 'pg-viewport' + (opts.fit ? ' pg-viewport-fit' : '') }, [win]);
    if (!opts.fit) host.append(tools);
    host.append(viewport);
    if (opts.fit) grip.hidden = true;
    const fit = Fit(win, { maxHeight: opts.fit ? () => viewport.clientHeight - 24 : () => innerHeight - 96 });
    const label = () => { const s = fit.scale(); size.textContent = W + ' × ' + H + ' pt' + (s < 1 ? ' · shown at ' + Math.round(s * 100) + '%' : ' · 1:1'); };
    fit.box.addEventListener('pg-fit', label);

    function layout() {
      win.style.width = W + 'px'; stage.style.width = W + 'px'; stage.style.height = H + 'px';
      wIn.value = W; hIn.value = H;
      fit.refit(); label();
    }
    function setSize(w, hh) {
      W = Math.max(MIN_W, Math.min(MAX_W, Math.round(w / 4) * 4)); H = Math.max(MIN_H, Math.min(MAX_H, Math.round(hh / 4) * 4));
      layout(); if (opts.onResize) opts.onResize(W, H);
    }
    wIn.addEventListener('change', () => setSize(+wIn.value, H));
    hIn.addEventListener('change', () => setSize(W, +hIn.value));
    grip.addEventListener('pointerdown', (e) => {
      e.preventDefault(); grip.setPointerCapture(e.pointerId);
      const x0 = e.clientX, y0 = e.clientY, w0 = W, h0 = H, s = fit.scale();
      const move = (ev) => setSize(w0 + (ev.clientX - x0) / s, h0 + (ev.clientY - y0) / s);
      const up = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); };
      grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', up);
    });
    layout();
    return { stage, setSize, size: () => [W, H], scale: fit.scale, viewport };
  }

  /** A row of toggle buttons for the design pages. items [[value, text]], onPick(value). */
  function Picker(host, items, value, onPick, label) {
    const row = h('div', { class: 'pg-seg', role: 'group', 'aria-label': label || '' });
    const render = () => { row.innerHTML = ''; items.forEach(([v, t]) => row.append(h('button', { class: 'pg-btn', type: 'button', 'aria-pressed': String(v === value), text: t,
      onclick: () => { value = v; render(); onPick(v); } }))); };
    render(); host.append(row);
    return { set(v) { value = v; render(); } };
  }

  /** Draws a SAMPLE page into a BrowserDisplay's view slot (design pages only; in the app the host draws the tab).
   *  dir 'r' (forward: in from the right) | 'l' (back: in from the left) | 'f' (reload or tab swap: fade). */
  function samplePage(view, page, dir, onLink) {
    const esc = window.DeniceUI.esc;
    [...view.querySelectorAll('.dn-sample-page')].forEach((o) => { o.classList.add(dir === 'f' ? 'in-f' : dir === 'l' ? 'in-r' : 'in-l'); setTimeout(() => o.remove(), 360); });
    // page.box: a SAMPLE text box that belongs to the web page (page content drawn by the site, not a Denice control)
    const box = page.box ? '<div class="dn-sample-box" data-focus="' + !!page.box.focus + '">' + (page.box.value ? esc(page.box.value) : '<span>' + esc(page.box.placeholder || '') + '</span>') + '</div>' : '';
    const el = h('div', { class: 'dn-sample-page in-' + (dir || 'f'), html: '<h3>' + esc(page.title) + '</h3><p>' + esc(page.body) + '</p>' + box +
      (page.links || []).map((l) => '<p><a data-go="' + esc(l) + '">' + esc(l) + '</a></p>').join('') +
      '<div class="dn-sample-line" style="width:92%"></div><div class="dn-sample-line" style="width:74%"></div><div class="dn-sample-line" style="width:84%"></div>' +
      '<span class="dn-sample-tag">Sample page</span>' });
    el.addEventListener('click', (e) => { const a = e.target.closest('[data-go]'); if (a && onLink) onLink(a.dataset.go); });
    view.append(el);
    requestAnimationFrame(() => requestAnimationFrame(() => el.classList.remove('in-r', 'in-l', 'in-f')));
  }

  /** A sample browser for the design pages: history, loading and the sample sites, driving one BrowserDisplay. */
  const SITES = {
    'https://example.com/': { title: 'Sample page', body: 'Sample text. A secure (https) sample address.', links: ['https://example.com/two', 'http://example.net/'] },
    'https://example.com/two': { title: 'Sample page two', body: 'Sample text. Reached by a link, so Back is now enabled.', links: ['https://example.com/'] },
    'http://example.net/': { title: 'Sample insecure page', body: 'Sample text. A plain http address, so the address bar shows Not secure.', links: ['https://example.com/'] },
  };
  function SampleBrowser(display) {
    const tab = { hist: ['https://example.com/'], i: 0 };
    let timer = 0;
    function show(dir) {
      const u = tab.hist[tab.i], page = SITES[u] || { title: 'Sample: no page', body: 'Sample text. No sample page at ' + u + '.', links: ['https://example.com/'] };
      display.set({ url: u, canGoBack: tab.i > 0, canGoForward: tab.i < tab.hist.length - 1, loading: true, progress: .3 });
      samplePage(display.view, page, dir, go);
      clearTimeout(timer); timer = setTimeout(() => display.set({ loading: false, progress: 1 }), 450);
    }
    function go(u) { tab.hist = tab.hist.slice(0, tab.i + 1); tab.hist.push(u); tab.i++; show('r'); }
    display.set({
      onBack: () => { if (tab.i > 0) { tab.i--; show('l'); } },
      onForward: () => { if (tab.i < tab.hist.length - 1) { tab.i++; show('r'); } },
      onReload: () => show('f'), onNavigate: go,
    });
    show('f');
    return { go, show, tab };
  }

  /** Simulates dictation into a TextField-like setter: listening, interim words growing, then final.
   *  set({ dictation, interim, value }); onWord(interimText) and onFinal(text) let a page mirror it elsewhere. */
  function DictationSim(set, base, text, hooks) {
    const words = text.split(' '), ms = 60000 / 170, k = Object.assign({ final: null, onWord: null, onFinal: null, onDone: null }, hooks);
    const fin = k.final || text;
    let n = 0, timer = 0;
    set({ dictation: 'listening', interim: '', value: base });
    (function step() {
      n++;
      if (n <= words.length) {
        const interim = words.slice(0, n).join(' ');
        set({ dictation: 'listening', interim, value: base });
        if (k.onWord) k.onWord(interim);
        timer = setTimeout(step, ms);
      } else {
        const value = (base ? base + ' ' : '') + fin;
        set({ dictation: 'listening', interim: '', value });
        if (k.onFinal) k.onFinal(fin);
        timer = setTimeout(() => { set({ dictation: 'idle', interim: '', value }); if (k.onDone) k.onDone(); }, 900);
      }
    })();
    return { stop() { clearTimeout(timer); } };
  }

  /** Local time for a saved answer: "Dec 2, 1:19 PM". */
  const savedWhen = (iso) => new Date(iso).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });

  /** SAMPLE: a speech-like level (0..1) for the speaking orb, standing for the audio JARVIS's orb reads from its player
   *  (syllables about 6 a second, phrases about every 2 seconds). */
  const sampleSpeechLevel = () => { const t = performance.now() / 1000; return Math.max(0, 0.35 * Math.abs(Math.sin(t * 6)) * (0.6 + 0.4 * Math.sin(t * 1.6))); };
  /** Ballot: Tim's answers to a page's questions, kept together in localStorage under one key
   *  { answers: { id: { choice, comment } }, at }. head: where the answered count, "Copy my answers" and the saved line go.
   *  ballot.question(host, id, title, items [[value, text]], rec { value, why } | null) draws one question with the
   *  shared Picker and a comment box. The page's view is the vote: the buttons are the choice. */
  function Ballot(key, pageTitle, head) {
    let a = {};
    try { a = JSON.parse(localStorage.getItem(key) || '{}'); } catch (e) { a = {}; }
    a.answers = a.answers || {};
    const qs = [];
    const count = h('b', { class: 'pg-small' });
    const saved = h('span', { class: 'pg-small pg-soft', role: 'status', text: a.at ? 'Saved ' + savedWhen(a.at) : '' });
    const tally = () => { count.textContent = qs.filter((q) => (a.answers[q.id] || {}).choice).length + ' of ' + qs.length + ' answered'; };
    // Each save writes only its own question into what is stored now: a whole-record write from a tab opened earlier
    // would otherwise drop answers given in another tab (the lost "overall" vote).
    const save = (id) => {
      let cur = {};
      try { cur = JSON.parse(localStorage.getItem(key) || '{}'); } catch (e) { cur = {}; }
      cur.answers = cur.answers || {};
      cur.answers[id] = a.answers[id]; cur.at = new Date().toISOString();
      localStorage.setItem(key, JSON.stringify(cur));
      for (const k in cur.answers) if (k !== id) a.answers[k] = Object.assign(a.answers[k] || {}, cur.answers[k]);
      a.at = cur.at; saved.textContent = 'Saved ' + savedWhen(a.at); tally();
    };
    const text = () => [pageTitle].concat(qs.map((q) => {
      const r = a.answers[q.id] || {}, it = q.items.find(([v]) => v === r.choice);
      return '- ' + q.title + ': ' + (it ? it[1] : 'no answer yet') + (r.comment ? '\n  Comment: ' + r.comment : '');
    })).join('\n');
    const copy = h('button', { type: 'button', class: 'pg-btn', text: 'Copy my answers', onclick: async () => {
      try { await navigator.clipboard.writeText(text()); saved.textContent = 'Copied'; } catch (e) { saved.textContent = 'Copy failed: ' + text(); }
    } });
    head.append(count, copy, saved);
    function question(host, id, title, items, rec) {
      qs.push({ id, title, items });
      const r = (a.answers[id] = a.answers[id] || {});
      const row = h('div', { class: 'mf-vote' });
      Picker(row, items.map(([v, t]) => [v, rec && rec.value === v ? t + ' (Recommended)' : t]), r.choice, (v) => { r.choice = v; save(id); }, title);
      const comment = h('input', { type: 'text', class: 'mf-comment', 'aria-label': title + ': comment', placeholder: 'Comment (what to change, if anything)' });
      comment.value = r.comment || '';
      comment.addEventListener('input', () => { r.comment = comment.value; save(id); });
      row.append(comment);
      host.append(rec && rec.why ? h('p', { class: 'pg-small' }, [h('span', { class: 'mf-rec', text: 'Recommended' }), ' ' + rec.why]) : '', row);
      tally();
    }
    return { question };
  }

  window.DesignPages = Object.assign(window.DesignPages, { sampleSpeechLevel, WindowFrame, Picker, samplePage, SampleBrowser, DictationSim, savedWhen, Ballot });
})();

/* One view at a time, for any design page (page chrome; not part of Denice). Needs no Denice code.
 * Markup: inside root, <section class="pg-sec" id="name" data-summary="one line"><h2>Title</h2> ... </section>; parts nest
 * (h3 pieces inside an h2 part). Everything in root outside the parts is the home view.
 * DesignPages.Views(root, { side, map, key }) shows the home view, one part's overview (its own content and a card per
 * piece) or one piece, and nothing else.
 * - Address: #part or #part/piece; #name of any element inside a view opens that view and scrolls to it. Back, Forward
 *   and reload work, and the last view is remembered in localStorage (key); the address # alone is home.
 * - Previous and Next at the bottom of each view, and the Left / Right arrow keys, go through the views in list order.
 * - side: the filter (it narrows the list) and the list, marking the view shown and opening only its part's pieces
 *   (all of them while filtering); on a narrow window pages.css makes it
 *   a bar along the top and the list a drawer opened by its Contents button.
 * - map: one card per part, for the home view.
 * Every change fires 'pg-view' on root, { detail: { id } } ('' is home). Returns { go(id), filter(text) }. */
(function () {
  'use strict';
  const el = (tag, attrs, kids) => {
    const e = document.createElement(tag);
    for (const k in attrs || {}) if (k === 'text') e.textContent = attrs[k]; else e.setAttribute(k, attrs[k]);
    (kids || []).forEach((c) => c && e.append(c));
    return e;
  };
  const TYPING = 'input, textarea, select, [contenteditable="true"]';

  function Views(root, opts) {
    const o = Object.assign({ key: 'pg-view:' + location.pathname }, opts);
    const homeParts = [...root.children].filter((c) => !c.matches('section.pg-sec'));
    const views = [...root.querySelectorAll('section.pg-sec')].map((sec) => {
      const head = sec.querySelector(':scope > h2, :scope > h3, :scope > h4');
      return { sec, id: sec.id, title: head ? head.textContent.trim() : sec.id, summary: sec.dataset.summary || '', parent: null, kids: [], own: [], link: null };
    });
    const byId = new Map(views.map((v) => [v.id, v]));
    views.forEach((v) => { const p = v.sec.parentElement.closest('section.pg-sec'); v.parent = p ? byId.get(p.id) : null; if (v.parent) v.parent.kids.push(v); });
    function route(v) { return v ? (v.parent ? route(v.parent) + '/' : '') + v.id : ''; }
    const cards = (list) => el('ol', { class: 'pg-map' }, list.map((v) => el('li', {}, [
      el('a', { href: '#' + route(v), class: 'pg-map-card' }, [el('b', { text: v.title }), el('span', { text: v.summary })])])));
    views.forEach((v) => {
      if (v.kids.length) v.sec.insertBefore(cards(v.kids), v.kids[0].sec);
      v.own = [...v.sec.children].filter((c) => !c.matches('section.pg-sec'));
    });
    if (o.map) o.map.replaceChildren(...cards(views.filter((v) => !v.parent)).children);
    const order = [null].concat(views);
    const isIn = (w, v) => { for (let x = v; x; x = x.parent) if (x === w) return true; return false; };

    const crumb = el('p', { class: 'pg-crumb' });
    const foot = el('nav', { class: 'pg-view-foot', 'aria-label': 'Previous and next' });
    root.prepend(crumb); root.append(foot);
    root.setAttribute('tabindex', '-1');
    const baseTitle = document.title;
    const name = (v) => (v ? v.title : 'Start here');
    let shown, homeLink = null, first = true;

    function render(v, target) {
      shown = v;
      homeParts.forEach((e) => { e.hidden = !!v; });
      views.forEach((w) => { w.sec.hidden = !(v && isIn(w, v)); w.own.forEach((e) => { e.hidden = w !== v; }); });
      crumb.replaceChildren(...(v && v.parent ? [el('a', { href: '#' + route(v.parent), text: v.parent.title })] : []));
      crumb.hidden = !(v && v.parent);
      const i = order.indexOf(v), prev = order[i - 1], next = order[i + 1];
      foot.replaceChildren(
        i > 0 ? el('a', { class: 'pg-btn', rel: 'prev', href: '#' + route(prev), text: '← ' + name(prev) }) : el('span'),
        i < order.length - 1 ? el('a', { class: 'pg-btn', rel: 'next', href: '#' + route(next), text: name(next) + ' →' }) : el('span'));
      views.concat([{ link: homeLink }]).forEach((w) => w.link && w.link.removeAttribute('aria-current'));
      views.forEach((w) => w.link && !w.parent && w.link.parentElement.classList.toggle('pg-on', !!v && isIn(w, v)));
      const cur = v ? v.link : homeLink;
      if (cur) {
        cur.setAttribute('aria-current', 'page');
        const box = o.side.getBoundingClientRect(), r = cur.getBoundingClientRect();
        if (r.top < box.top || r.bottom > box.bottom) o.side.scrollTop += r.top - box.top - box.height / 2;
      }
      document.title = (v ? v.title + ' · ' : '') + baseTitle;
      try { localStorage.setItem(o.key, route(v)); } catch (e) { /* private mode: not remembered */ }
      if (target) target.scrollIntoView(); else scrollTo(0, 0);
      if (!first) root.focus({ preventScroll: true });
      first = false;
      root.dispatchEvent(new CustomEvent('pg-view', { detail: { id: v ? v.id : '' } }));
    }
    function resolve(hash) {
      const last = decodeURIComponent(hash.replace(/^#/, '')).split('/').pop();
      if (!last) return { v: null };
      if (byId.has(last)) return { v: byId.get(last) };
      const t = document.getElementById(last), s = t && root.contains(t) && t.closest('section.pg-sec');
      return s ? { v: byId.get(s.id), target: t } : { v: null };
    }
    const fromHash = () => { const r = resolve(location.hash); render(r.v, r.target); };
    function go(id) { location.hash = route(byId.get(id) || null); }

    addEventListener('hashchange', fromHash);
    addEventListener('keydown', (e) => {
      if ((e.key !== 'ArrowLeft' && e.key !== 'ArrowRight') || e.altKey || e.ctrlKey || e.metaKey || e.shiftKey) return;
      if (e.target.closest && e.target.closest(TYPING)) return;
      const to = order[order.indexOf(shown) + (e.key === 'ArrowRight' ? 1 : -1)];
      if (to === undefined) return;
      e.preventDefault(); location.hash = route(to);
    });

    // The side: the filter, and the list of views (a drawer on a narrow window).
    let status = null, search = null;
    function filter(text) {
      const q = text.trim().toLowerCase();
      if (search && search.value !== text) search.value = text;
      const hit = (v) => !q || v.sec.textContent.toLowerCase().includes(q) || v.title.toLowerCase().includes(q);
      let n = 0;
      views.forEach((v) => { const show = hit(v); if (v.link) v.link.parentElement.hidden = !show; if (q && show) n++; });
      if (homeLink) homeLink.parentElement.hidden = !!q;
      if (o.side) o.side.toggleAttribute('data-filtering', !!q);
      if (status) status.textContent = q ? (n ? n + ' page' + (n === 1 ? '' : 's') + ' match' : 'Nothing matches') : '';
    }
    if (o.side) {
      search = el('input', { type: 'search', class: 'pg-search', placeholder: 'Filter the pages', 'aria-label': 'Filter the pages of this guide' });
      search.addEventListener('input', () => filter(search.value));
      search.addEventListener('keydown', (e) => { if (e.key === 'Escape') filter(''); });
      status = el('p', { class: 'pg-small pg-soft pg-side-status', role: 'status' });
      const list = (parent) => {
        const kids = views.filter((v) => v.parent === parent);
        return kids.length ? el('ul', { class: 'pg-side-toc' }, kids.map((v) => {
          v.link = el('a', { href: '#' + route(v), text: v.title });
          return el('li', { 'data-depth': parent ? 1 : 0 }, [v.link, list(v)]);
        })) : null;
      };
      homeLink = el('a', { href: '#', text: 'Start here' });
      const top = list(null);
      top.prepend(el('li', { 'data-depth': 0 }, [homeLink]));
      const nav = el('nav', { class: 'pg-side-nav', id: (o.side.id || 'pg-side') + '-list', 'aria-label': 'Pages of this guide' }, [top]);
      const contents = el('button', { type: 'button', class: 'pg-btn pg-side-drawer', 'aria-expanded': 'false', 'aria-controls': nav.id, text: 'Contents' });
      const drawer = (open) => { contents.setAttribute('aria-expanded', String(open)); o.side.dataset.drawer = open ? 'open' : 'closed'; };
      contents.addEventListener('click', () => drawer(contents.getAttribute('aria-expanded') !== 'true'));
      nav.addEventListener('click', (e) => { if (e.target.closest('a')) drawer(false); });
      o.side.addEventListener('keydown', (e) => { if (e.key === 'Escape' && contents.getAttribute('aria-expanded') === 'true') { drawer(false); contents.focus(); } });
      drawer(false);
      o.side.append(el('div', { class: 'pg-side-bar' }, [contents, search]), status, nav);
    }

    // First view: the address if it names one; otherwise the last one open.
    if (!location.hash && !location.href.endsWith('#')) {
      let last = '';
      try { last = localStorage.getItem(o.key) || ''; } catch (e) { last = ''; }
      if (last && resolve('#' + last).v) history.replaceState(null, '', '#' + last);
    }
    fromHash();
    return { go, filter };
  }

  window.DesignPages = Object.assign(window.DesignPages || {}, { Views });
})();
