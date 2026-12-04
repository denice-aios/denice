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

/* The design pages' window frame harness. NOT part of Denice: it only hosts a 1:1 Denice window on a web page.
 * WindowFrame(host, { width, height, onResize(w, h) }) -> { stage, setSize(w, h), size() }
 * - The stage is exactly width x height CSS px (= window points). Nothing inside is scaled.
 * - Drag the corner grip or type a size. Minimum 800 x 600 (Tim's smallest supported window).
 * - "Zoom to fit" scales the PICTURE only, to see a big window on a small screen. It is labelled on the title bar.
 * - opts.fit: no size tools and no grip; the picture is scaled so the whole window fits the viewport's
 *   width and height (the viewport's height comes from the page), and the title bar says so. The window itself is still width x height points inside. */
(function () {
  'use strict';
  if (!window.DeniceUI) return;   // a page without Denice's components uses only the menu
  const { h } = window.DeniceUI;
  const MIN_W = 800, MIN_H = 600, MAX_W = 3840, MAX_H = 2160, TITLE = 28;
  const PRESETS = [[800, 600], [1024, 768], [1280, 800], [1440, 900], [1920, 1080], [2560, 1440]];

  function WindowFrame(host, opts) {
    let W = opts.width || 1280, H = opts.height || 800, zoom = false;
    const wIn = h('input', { class: 'pg-num', type: 'number', min: MIN_W, max: MAX_W, step: 4, 'aria-label': 'Window width (points)' });
    const hIn = h('input', { class: 'pg-num', type: 'number', min: MIN_H, max: MAX_H, step: 4, 'aria-label': 'Window height (points)' });
    const presets = h('div', { class: 'pg-seg' }, PRESETS.map(([pw, ph]) =>
      h('button', { class: 'pg-btn', type: 'button', text: pw + ' × ' + ph, onclick: () => setSize(pw, ph) })));
    const zoomBox = h('input', { type: 'checkbox' });
    const tools = h('div', { class: 'pg-tools' }, [
      h('span', { class: 'pg-small pg-soft', text: 'Window' }), wIn, h('span', { text: '×' }), hIn, presets,
      h('label', { class: 'pg-check' }, [zoomBox, h('span', { text: 'Zoom to fit (view only: not the real size)' })]),
    ]);
    const size = h('span', { class: 'pg-size' });
    const zoomTag = h('span', { class: 'pg-zoomtag', hidden: true });
    const titlebar = h('div', { class: 'pg-titlebar' }, [h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }), h('span', { class: 'pg-dot' }),
      h('b', { text: 'Denice' }), size, zoomTag]);
    const stage = h('div', { class: 'pg-stage' });
    const grip = h('div', { class: 'pg-grip', title: 'Drag to resize the window', 'aria-hidden': 'true' });
    const win = h('div', { class: 'pg-window' }, [titlebar, stage, grip]);
    const sizer = h('div', { class: 'pg-sizer' }, [win]);
    const viewport = h('div', { class: 'pg-viewport' }, [sizer]);
    host.append(opts.fit ? viewport : tools, viewport);
    if (opts.fit) { zoom = true; grip.hidden = true; viewport.classList.add('pg-viewport-fit'); }

    function scale() {
      if (!zoom) return 1;
      const avail = viewport.clientWidth - 24, availH = Math.max(320, innerHeight - 140);
      if (opts.fit) return Math.min(1, (avail - 4) / W, Math.max(40, viewport.clientHeight - 28) / (H + TITLE));   // whole window in view
      return Math.min(1, avail / W, availH / (H + TITLE));
    }
    function layout() {
      const s = scale();
      win.style.width = W + 'px'; stage.style.width = W + 'px'; stage.style.height = H + 'px';
      win.style.transform = s === 1 ? '' : 'scale(' + s + ')';
      sizer.style.width = Math.ceil(W * s + 2) + 'px'; sizer.style.height = Math.ceil((H + TITLE) * s + 2) + 'px';
      size.textContent = W + ' × ' + H + ' pt' + (s === 1 ? ' · 1:1' : '');
      zoomTag.hidden = s === 1; zoomTag.textContent = 'Zoomed ' + Math.round(s * 100) + '% · view only';
      wIn.value = W; hIn.value = H;
    }
    function setSize(w, hh) {
      W = Math.max(MIN_W, Math.min(MAX_W, Math.round(w / 4) * 4)); H = Math.max(MIN_H, Math.min(MAX_H, Math.round(hh / 4) * 4));
      layout(); if (opts.onResize) opts.onResize(W, H);
    }
    wIn.addEventListener('change', () => setSize(+wIn.value, H));
    hIn.addEventListener('change', () => setSize(W, +hIn.value));
    zoomBox.addEventListener('change', () => { zoom = zoomBox.checked; layout(); });
    addEventListener('resize', layout);
    if (opts.fit && window.ResizeObserver) new ResizeObserver(() => layout()).observe(viewport);
    grip.addEventListener('pointerdown', (e) => {
      e.preventDefault(); grip.setPointerCapture(e.pointerId);
      const x0 = e.clientX, y0 = e.clientY, w0 = W, h0 = H, s = scale();
      const move = (ev) => setSize(w0 + (ev.clientX - x0) / s, h0 + (ev.clientY - y0) / s);
      const up = () => { grip.removeEventListener('pointermove', move); grip.removeEventListener('pointerup', up); };
      grip.addEventListener('pointermove', move); grip.addEventListener('pointerup', up);
    });
    layout();
    /** setFit(false) shows the window 1:1 (the viewport scrolls inside itself); setFit(true) fits it again. */
    function setFit(on) { zoom = !!on; layout(); }
    return { stage, setSize, size: () => [W, H], scale, viewport, setFit };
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

  window.DesignPages = { sampleSpeechLevel, WindowFrame, Picker, samplePage, SampleBrowser, DictationSim, savedWhen, Ballot };
})();

/* Collapsible parts for any design page (page chrome; not part of Denice). Needs no Denice code.
 * Markup: <section class="pg-sec" id="name" data-summary="one line"><h2>Title</h2> ... </section>; parts nest (h3 inside h2).
 * DesignPages.Sections(root, { side, map, key }) turns each part's heading into a button that opens and closes it, and:
 * - remembers each part open or closed in localStorage (key; one per page by default);
 * - opens the target of any #link, typed address or Back, with every part around it;
 * - side: draws the filter, Expand all / Collapse all and the list of parts, marking the part being read; on a narrow
 *   window pages.css makes it a bar along the top and the list a drawer opened by its Contents button;
 * - map: draws one card per top-level part (number, title, summary) that opens it.
 * Every open or close fires 'pg-section' on the part, { detail: { id, open } }, and it bubbles, so a page can listen.
 * Returns { reveal(id), setAll(open), filter(text) }. */
(function () {
  'use strict';
  const el = (tag, attrs, kids) => {
    const e = document.createElement(tag);
    for (const k in attrs || {}) if (k === 'text') e.textContent = attrs[k]; else e.setAttribute(k, attrs[k]);
    (kids || []).forEach((c) => c && e.append(c));
    return e;
  };

  function Sections(root, opts) {
    const o = Object.assign({ key: 'pg-sections:' + location.pathname }, opts);
    let saved = {};
    try { saved = JSON.parse(localStorage.getItem(o.key) || '{}'); } catch (e) { saved = {}; }
    const store = () => { try { localStorage.setItem(o.key, JSON.stringify(saved)); } catch (e) { /* private mode: state lasts the visit */ } };
    let query = '';

    const parts = [...root.querySelectorAll('section.pg-sec')].map((sec, i) => {
      const parent = sec.parentElement.closest('section.pg-sec');
      const head = sec.querySelector(':scope > h2, :scope > h3, :scope > h4');
      sec.id = sec.id || 'part-' + i;
      const body = el('div', { class: 'pg-sec-body', id: sec.id + '-body' });
      while (head.nextSibling) body.append(head.nextSibling);
      sec.append(body);
      const title = el('span', { class: 'pg-sec-title' }, [...head.childNodes]);
      const btn = el('button', { type: 'button', class: 'pg-sec-toggle', 'aria-controls': body.id },
        [title, sec.dataset.summary ? el('span', { class: 'pg-sec-sum', text: sec.dataset.summary }) : null]);
      head.append(btn);
      return { sec, body, btn, head, title: title.textContent, parent, depth: 0, link: null };
    });
    const byId = new Map(parts.map((p) => [p.sec.id, p]));
    parts.forEach((p) => { p.parent = p.parent && byId.get(p.parent.id); p.depth = p.parent ? p.parent.depth + 1 : 0; p.sec.dataset.depth = p.depth; });
    const wanted = (p) => (p.sec.id in saved ? !!saved[p.sec.id] : false);   // first visit: every part closed to its one line

    function show(p, open) {
      if (p.btn.getAttribute('aria-expanded') === String(open)) return;
      p.btn.setAttribute('aria-expanded', String(open));
      p.body.hidden = !open;
      p.sec.dispatchEvent(new CustomEvent('pg-section', { bubbles: true, detail: { id: p.sec.id, open } }));
    }
    function set(p, open) { saved[p.sec.id] = open; store(); show(p, open); }
    function setAll(open) { if (query) filter(''); parts.forEach((p) => { saved[p.sec.id] = open; show(p, open); }); store(); }

    /** Opens the part holding element `id` and every part around it; returns the element. */
    function reveal(id) {
      const t = id && document.getElementById(id);
      if (!t || !root.contains(t)) return null;
      if (query) filter('');
      for (let s = t.closest('section.pg-sec'); s; s = s.parentElement.closest('section.pg-sec')) set(byId.get(s.id), true);
      return t;
    }
    parts.forEach((p) => {
      show(p, wanted(p));
      p.btn.addEventListener('click', () => set(p, p.btn.getAttribute('aria-expanded') !== 'true'));
    });

    // In-page links open their target before the browser scrolls to it; typed addresses and Back do the same.
    document.addEventListener('click', (e) => {
      const a = e.target.closest && e.target.closest('a[href*="#"]');
      if (!a || a.pathname !== location.pathname) return;
      const t = reveal(decodeURIComponent(a.hash.slice(1)));
      const p = t && byId.get(t.id);
      if (p) requestAnimationFrame(() => p.btn.focus({ preventScroll: true }));
    });
    const toHash = () => { const t = reveal(decodeURIComponent(location.hash.slice(1))); if (t) requestAnimationFrame(() => t.scrollIntoView()); };
    addEventListener('hashchange', toHash);
    toHash();

    /** Shows only the parts whose words contain `text` (opened while it applies); '' shows all as they were. */
    let status = null, search = null;
    function filter(text) {
      query = text.trim().toLowerCase();
      if (search && search.value.trim().toLowerCase() !== query) search.value = text;
      let n = 0;
      parts.forEach((p) => {
        const hit = !query || p.sec.textContent.toLowerCase().includes(query);
        p.sec.hidden = !hit;
        if (p.link) p.link.parentElement.hidden = !hit;
        if (query && hit && !parts.some((c) => c.parent === p)) n++;
        show(p, query ? hit : wanted(p));
      });
      if (status) status.textContent = query ? (n ? n + ' part' + (n === 1 ? '' : 's') + ' match' : 'Nothing matches') : '';
      track();
    }

    // The side: filter, Expand all / Collapse all, and the list of parts.
    if (o.side) {
      search = el('input', { type: 'search', class: 'pg-search', placeholder: 'Filter the parts', 'aria-label': 'Filter the parts of this page' });
      search.addEventListener('input', () => filter(search.value));
      search.addEventListener('keydown', (e) => { if (e.key === 'Escape') filter(''); });
      status = el('p', { class: 'pg-small pg-soft pg-side-status', role: 'status' });
      const list = (parent) => {
        const kids = parts.filter((p) => (p.parent || null) === parent);
        return kids.length ? el('ul', { class: 'pg-side-toc' }, kids.map((p) => {
          p.link = el('a', { href: '#' + p.sec.id, text: p.title });
          return el('li', { 'data-depth': p.depth }, [p.link, list(p)]);
        })) : null;
      };
      const nav = el('nav', { class: 'pg-side-nav', id: (o.side.id || 'pg-side') + '-list', 'aria-label': 'Parts of this page' }, [list(null)]);
      const contents = el('button', { type: 'button', class: 'pg-btn pg-side-drawer', 'aria-expanded': 'false', 'aria-controls': nav.id, text: 'Contents' });
      const drawer = (open) => { contents.setAttribute('aria-expanded', String(open)); o.side.dataset.drawer = open ? 'open' : 'closed'; };
      contents.addEventListener('click', () => drawer(contents.getAttribute('aria-expanded') !== 'true'));
      nav.addEventListener('click', (e) => { if (e.target.closest('a')) drawer(false); });
      o.side.addEventListener('keydown', (e) => { if (e.key === 'Escape' && contents.getAttribute('aria-expanded') === 'true') { drawer(false); contents.focus(); } });
      drawer(false);
      const expand = el('button', { type: 'button', class: 'pg-btn', text: 'Expand all' });
      const collapse = el('button', { type: 'button', class: 'pg-btn', text: 'Collapse all' });
      expand.addEventListener('click', () => setAll(true));
      collapse.addEventListener('click', () => setAll(false));
      o.side.append(el('div', { class: 'pg-side-bar' }, [contents, search, expand, collapse]), status, nav);
    }

    // The map: one card per top-level part.
    if (o.map) parts.filter((p) => !p.parent).forEach((p) => o.map.append(el('li', {}, [
      el('a', { href: '#' + p.sec.id, class: 'pg-map-card' }, [el('b', { text: p.title }), el('span', { text: p.sec.dataset.summary || '' })])])));

    // The part being read: the last heading above the top quarter of the window.
    let current = null, ticking = false;
    function track() {
      ticking = false;
      if (!o.side) return;
      const line = innerHeight / 4;
      let now = null;
      for (const p of parts) {
        if (!p.head.offsetParent) continue;
        if (p.head.getBoundingClientRect().top <= line) now = p; else break;
      }
      if (now === current) return;
      if (current && current.link) current.link.removeAttribute('aria-current');
      current = now;
      if (current && current.link) {
        current.link.setAttribute('aria-current', 'location');
        const box = o.side.getBoundingClientRect(), r = current.link.getBoundingClientRect();
        if (r.top < box.top || r.bottom > box.bottom) o.side.scrollTop += r.top - box.top - box.height / 2;
      }
    }
    addEventListener('scroll', () => { if (!ticking) { ticking = true; requestAnimationFrame(track); } }, { passive: true });
    root.addEventListener('pg-section', () => requestAnimationFrame(track));
    track();

    return { reveal, setAll, filter };
  }

  window.DesignPages = Object.assign(window.DesignPages || {}, { Sections });
})();
