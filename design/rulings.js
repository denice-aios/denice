/* The rulings (design pages only, NOT part of Denice). On rulings.html each ruling draws both versions side by side from
   the site's own components: "Written rule" (the written numbers or behaviour) and "Page today". The measured value is
   printed under each drawing; clicking a drawing chooses it. On every page it keeps the nav's "Rulings (N open)" count. */
(function () {
  'use strict';
  const UI = window.DeniceUI, P = window.DeniceProposed, DP = window.DesignPages;
  const { h } = UI || {};
  const dark = (kids, style) => h('div', { class: 'pg-demo dn-theme pg-draw-demo', 'data-dn-theme': 'dark', style: style || '' }, kids);
  const after = (fn, ms) => setTimeout(fn, ms || 700);
  const px = (v) => Math.round(parseFloat(v));

  /** One ruling's drawing: a caption over two sides, "Written rule" and "Page today". Each side is the one control to
   *  view and vote: clicking it chooses it (rulings.html). The recommended side carries a tag and its one-line reason. */
  function Pair(host, caption, stacked) {
    const sec = host.closest('.pg-vote');
    const sides = [['rule', 'Written rule'], ['today', 'Page today']].map(([id, t]) => {
      const stage = h('div', { class: 'pg-draw-stage' }), value = h('p', { class: 'pg-draw-value' });
      const rec = sec && sec.dataset.rec === id;
      const title = h('p', { class: 'pg-draw-title' }, [h('span', { text: t })].concat(rec ? [h('span', { class: 'pg-draw-rec', text: 'Recommended' })] : []));
      const kids = [h('span', { class: 'pg-draw-check', 'aria-hidden': 'true', text: '✓' }), title, stage, value];
      if (rec) kids.push(h('p', { class: 'pg-draw-why', text: sec.dataset.why }));
      const el = h('div', { class: 'pg-draw-side', 'data-side': id, role: 'button', tabindex: '0', 'aria-pressed': 'false' }, kids);
      return { stage, value, el };
    });
    host.append(h('p', { class: 'pg-draw-caption', text: caption }), h('div', { class: 'pg-draw-pair' + (stacked ? ' is-stacked' : '') }, sides.map((s) => s.el)));
    return { rule: sides[0], today: sides[1] };
  }

  /** A closed or open speech region (the one SpeechRegion, decided props) in a box of the given size. */
  function Region(width, height, stateObj, open, extra) {
    const r = P.SpeechRegion(Object.assign({ integrated: true }, P.DECIDED.region));
    const box = h('div', { style: 'width:' + width + 'px;' + (height ? 'height:' + height + 'px;' : '') }, [r.el]);
    const props = Object.assign(P.stateProps(stateObj, { open: !!open }), extra || {});
    r.set(props); P.settleScroll(r, stateObj);
    requestAnimationFrame(() => { r.set(props); P.settleScroll(r, stateObj); });
    return { r, box };
  }
  const byId = (id) => P.STATES.find((s) => s.id === id);

  /** A whole design window (the one ProposedWindow), shown at scale s (s = 1 is real size). */
  function Window(stage, W, H, s, mode) {
    const inner = h('div', { class: 'pg-draw-win', style: 'width:' + W + 'px;height:' + H + 'px;transform:scale(' + s + ')' });
    stage.append(h('div', { class: 'pg-draw-clip', style: 'width:' + Math.ceil(W * s) + 'px;height:' + Math.ceil(H * s) + 'px' }, [inner]));
    return P.ProposedWindow(inner, mode, W, H);
  }
  /** A real-size part of a whole design window: only rect (x, y, width, height) of the W × H window shows. */
  function Crop(stage, W, H, rect, mode) {
    const inner = h('div', { class: 'pg-draw-win', style: 'width:' + W + 'px;height:' + H + 'px;left:' + -rect.x + 'px;top:' + -rect.y + 'px' });
    stage.append(h('div', { class: 'pg-draw-clip', style: 'width:' + rect.width + 'px;height:' + rect.height + 'px' }, [inner]));
    return P.ProposedWindow(inner, mode, W, H);
  }
  const fitScale = (stage, W) => Math.min(1, Math.max(.3, (stage.clientWidth || 480) / W));

  const DRAW = {
    // 1. Diagnostics from None
    1(host) {
      const p = Pair(host, 'Pressing Diagnostics while only the orb shows (None). The rule: the screen moves to Golden Right and the empty Diagnostics display comes in from the right. Today: the button lights up and the screen stays in None.');
      const W = 800, H = 600;
      const s = fitScale(p.rule.stage, W);
      const a = Window(p.rule.stage, W, H, s, 'goldenRight');
      const ga = a.showDecided({ mode: 'goldenRight', W, H, state: 'idle', diagnostics: true });
      const b = Window(p.today.stage, W, H, s, 'none');
      b.showDecided({ mode: 'none', W, H, state: 'idle', diagnostics: true, edgeTab: true });
      const zoom = s === 1 ? '' : ' · window 800 × 600 shown at ' + Math.round(s * 100) + '%';
      p.rule.value.textContent = 'Golden Right · Diagnostics on · empty display ' + ga.display.width + ' × ' + ga.display.height + zoom;
      p.today.value.textContent = 'None · Diagnostics on · no display' + zoom;
    },
    // 2. The narrowest closed live window
    2(host) {
      const p = Pair(host, 'The closed live window at its narrowest, while Denice speaks (Stop shown). The rule: 288 is the narrowest any mode gives (Golden Left at 800 × 600) and the 256 floor is still open. Today: the page calls 256 the settled minimum.');
      const st = byId('speaking');
      const g = P.conversationGeometry('goldenLeft', 800, 600, false, P.DECIDED);
      [[p.rule, g.speech.width], [p.today, 256]].forEach(([side, w]) => {
        const x = Region(w, g.speech.height, st, false);
        side.stage.append(dark([x.box], 'display:inline-block'));
        after(() => {
          const row = x.r.el.querySelector('.dn-p-row').getBoundingClientRect(), box = x.box.getBoundingClientRect();
          const out = Math.round(box.left - row.left);
          side.value.textContent = 'speech ' + w + ' wide · voice row ' + Math.round(row.width) + (out > 0 ? ' · the row sticks out ' + out + ' past the left edge' : ' · the row fits');
        });
      });
    },
    // 5. The orb when he talks over her
    5(host) {
      const p = Pair(host, 'He talks over her, in four steps. The rule: once her audio stops, the orb goes to listening. Today: the orb stays speaking for as long as the status label says "Speaking · hearing you".', true);
      const steps = [['She speaks', 'speaking', 'speaking', 'speaking'], ['He talks over her', 'overlap', 'speaking', 'speaking'],
        ['Her audio stops', 'overlap', 'listening', 'speaking'], ['He keeps talking', 'hearing', 'listening', 'listening']];
      [[p.rule, 2], [p.today, 3]].forEach(([side, k]) => {
        const cells = steps.map((s) => {
          const chip = P.StatusChip({}); chip.set({ chip: P.speechView({ activity: s[1], mic: 'listening', voiceOut: 'on' }).chip });
          const orb = UI.Orb({ size: 112, state: s[k], level: s[k] === 'speaking' ? DP.sampleSpeechLevel : 0 });
          return h('div', { class: 'pg-draw-step' }, [h('p', { class: 'pg-draw-steptitle', text: s[0] }), orb.el, h('div', { class: 'pg-draw-chip' }, [chip.el]), h('p', { class: 'pg-draw-steporb', text: 'orb: ' + s[k] })]);
        });
        side.stage.append(dark([h('div', { class: 'pg-draw-steps' }, cells)]));
        side.value.textContent = 'orb: ' + steps.map((s) => s[k]).join(' → ');
      });
    },
    // 6. The display toolbar on the 8-point grid
    6(host) {
      const p = Pair(host, 'The display\'s toolbar. The rule (the 8-point grid, with CONVERSATION.md 8.2 rows 2 to 4): buttons 32, toolbar padding 4, address side padding 12. Today: buttons 30, padding 6, address side padding 10.');
      [[p.rule, 'pg-rule-grid8'], [p.today, '']].forEach(([side, cls]) => {
        const st = h('div', { class: 'dn-theme pg-draw-display ' + cls, 'data-dn-theme': 'dark' });
        const d = UI.BrowserDisplay({ url: 'https://example.com/' });
        st.append(d.el);
        side.stage.append(dark([st]));
        after(() => {
          const tb = d.el.querySelector('.dn-toolbar'), btn = d.el.querySelector('.dn-iconbutton[data-size="toolbar"]'), ad = d.el.querySelector('.dn-field[data-variant="address"]');
          const cs = getComputedStyle(tb), ac = getComputedStyle(ad);
          side.value.textContent = 'toolbar ' + Math.round(tb.getBoundingClientRect().height - 1) + ' tall + 1 divider · buttons ' + Math.round(btn.getBoundingClientRect().width) +
            ' · padding ' + px(cs.paddingTop) + ' · address ' + Math.round(ad.getBoundingClientRect().height) + ' tall, side padding ' + px(ac.paddingLeft);
        });
      });
    },
    // 7. The voice row order
    7(host) {
      const p = Pair(host, 'The voice row while Denice speaks, with the health dot showing (amber). The rule as SPEC.md 7 lists it: the health dot last, after the speaker. Today, as SPEC.md 4, STYLE-GUIDE.md 4 and JARVIS: the health dot first.');
      const st = byId('speaking');
      const view = Object.assign({}, P.speechView(st.input)); view.voice = Object.assign({}, view.voice, { health: { text: 'Sample: waiting for words', bad: false }, level: st.level });
      [[p.rule, true], [p.today, false]].forEach(([side, last]) => {
        const x = Region(472, 136, st, false, { view });
        if (last) { const v = x.r.voice.el; v.append(v.querySelector('.dn-health-slot')); }
        side.stage.append(dark([x.box], 'display:inline-block'));
        after(() => {
          const names = [];
          x.r.el.querySelector('.dn-p-row').querySelectorAll('.dn-iconbutton, .dn-health-slot, .dn-meter').forEach((n) => {
            if (n.closest('[hidden]') || n.hidden) return;
            if (n.classList.contains('dn-health-slot')) names.push('health dot');
            else if (n.classList.contains('dn-meter')) names.push('meter');
            else { const l = n.getAttribute('aria-label') || ''; names.push(/conversation/i.test(l) ? 'conversation' : /^Stop/.test(l) ? 'Stop' : /voice/i.test(l) ? 'speaker' : /audio/i.test(l) ? 'all audio' : /^Mute|^Unmute/.test(l) ? 'mute' : l); }
          });
          side.value.textContent = names.join(' · ');
        });
      });
    },
    // 8. The "Dictated into" pill
    8(host) {
      const p = Pair(host, 'Dictating into the address bar. The rule: no pill while the words are still coming; after the final words the "Dictated into Address" pill waits in a slim You bubble. Today: the pill is already there while dictating.');
      const dict = byId('dictating');
      const whileRule = Object.assign({}, dict, { turns: dict.turns.filter((t) => t.who !== 'action' && t.text !== '') });
      const afterRule = Object.assign({}, dict, { input: { activity: 'idle', mic: 'listening', voiceOut: 'on' } });
      const cell = (title, stObj) => { const x = Region(288, 136, stObj, false); return h('div', { class: 'pg-draw-cell' }, [h('p', { class: 'pg-draw-steptitle', text: title }), dark([x.box], 'display:inline-block')]); };
      p.rule.stage.append(h('div', { class: 'pg-draw-row' }, [cell('While dictating', whileRule), cell('After the final words', afterRule)]));
      p.today.stage.append(h('div', { class: 'pg-draw-row' }, [cell('While dictating', dict)]));
      p.rule.value.textContent = 'while dictating: no pill · after: the pill in a slim You bubble';
      p.today.value.textContent = 'while dictating: the pill is shown';
    },
    // 9. The closed live window's height
    9(host) {
      const p = Pair(host, 'The closed live window while Denice speaks, at real size. The rule: a 112 box (4 + 104 + 4) with the 24 voice row centred on its bottom border. Today: a 124 box (4 + 104 + 16), so the row\'s upper half sits below the words; the region is 136.');
      const st = byId('speaking');
      [[p.rule, 'pg-rule-box112'], [p.today, '']].forEach(([side, cls]) => {
        const x = Region(472, 0, st, false);
        x.box.className = cls;
        side.stage.append(dark([x.box], 'display:inline-block'));
        after(() => {
          const t = x.r.transcript.el.getBoundingClientRect(), row = x.r.el.querySelector('.dn-p-row').getBoundingClientRect(), top = x.r.el.getBoundingClientRect().top;
          side.value.textContent = 'box ' + Math.round(t.height) + ' · region ' + Math.round(Math.max(t.bottom, row.bottom) - top);
        });
      });
    },
    // 10. A bubble that carries a name
    10(host) {
      const p = Pair(host, 'The open conversation: the first bubble of each run carries the name and time on its top border. The rule\'s numbers: top padding 8 and 16 between speakers, as every bubble. Today: 12 and 24 for a bubble that carries a name, so the name pill has room.');
      const st = byId('open');
      [[p.rule, 'pg-rule-base8'], [p.today, '']].forEach(([side, cls]) => {
        const x = Region(472, 320, st, true);
        x.box.className = cls;
        side.stage.append(dark([x.box], 'display:inline-block'));
        after(() => {
          const named = [...x.r.el.querySelectorAll('.dn-turn')].filter((n) => n.querySelector(':scope > .dn-p-meta-in'));
          const b = named[named.length - 1], cs = getComputedStyle(b);
          side.value.textContent = 'a named bubble: top padding ' + px(cs.paddingTop) + ' · gap above ' + px(cs.marginTop);
        });
      });
    },
    // 11. The message box in the open conversation
    11(host) {
      const p = Pair(host, 'The full conversation open. The rule: the message box sits at its bottom whenever it is open. Today: the box shows only while typing, so the open conversation has none.');
      const st = byId('open');
      [[p.rule, true], [p.today, false]].forEach(([side, box]) => {
        const x = Region(472, 360, st, true, { messageInput: box });
        side.stage.append(dark([x.box], 'display:inline-block'));
        after(() => {
          const f = x.r.input.el, shown = !f.hidden && f.getBoundingClientRect().height > 0;
          side.value.textContent = shown ? 'message box shown, ' + Math.round(f.getBoundingClientRect().height) + ' tall' : 'no message box';
        });
      });
    },
    // 12. The orb when the conversation opens
    12(host) {
      const p = Pair(host, 'Golden Left at 800 × 600, the conversation open; the top of the orb\'s column at real size. The rule: the orb keeps its closed place. Today: the speech region\'s space goes to the orb\'s area, so the orb moves down.');
      const W = 800, H = 600;
      const closed = P.conversationGeometry('goldenLeft', W, H, false, P.DECIDED);
      const col = { x: 0, y: 0, width: closed.orbArea.x + closed.orbArea.width + 16, height: 440 };
      const a = Crop(p.rule.stage, W, H, col, 'goldenLeft');
      a.showDecided({ mode: 'goldenLeft', W, H, state: 'open', open: true });
      const b = Crop(p.today.stage, W, H, col, 'goldenLeft');
      const gb = b.showDecided({ mode: 'goldenLeft', W, H, state: 'open', open: true });
      after(() => {
        const o = a.s.el.querySelector('[data-region="orb"]');
        Object.assign(o.style, { left: closed.orb.x + 'px', top: closed.orb.y + 'px', width: closed.orb.size + 'px', height: closed.orb.size + 'px' });
        a.s.parts.orb.set({ size: closed.orb.size });
        p.rule.value.textContent = 'open: orb ' + closed.orb.x + ', ' + closed.orb.y + ' (as closed)';
        p.today.value.textContent = 'open: orb ' + gb.orb.x + ', ' + gb.orb.y + ' (closed: ' + closed.orb.x + ', ' + closed.orb.y + ')';
      }, 500);
    },
  };

  document.querySelectorAll('.pg-ruling-draw[data-ruling]').forEach((host) => {
    const fn = DRAW[host.dataset.ruling];
    if (fn) fn(host);
  });

  // ── Answers: kept in this browser; the nav shows how many are open on every page ──
  const KEY = 'denice-rulings-v1';
  const load = () => { try { return JSON.parse(localStorage.getItem(KEY)) || {}; } catch (e) { return {}; } };
  const save = (a) => { try { localStorage.setItem(KEY, JSON.stringify(a)); } catch (e) { /* storage off: answers last this visit */ } };
  let answers = load();
  const answered = (total) => Object.keys(answers).filter((k) => +k <= total && answers[k] && answers[k].pick).length;
  function navCount() {
    document.querySelectorAll('.pg-nav-rulings').forEach((a) => { const t = +a.dataset.total; a.textContent = 'Rulings (' + (t - answered(t)) + ' open)'; });
  }
  navCount();
  const sections = [...document.querySelectorAll('.pg-vote')];
  if (!sections.length) return;
  const total = sections.length;
  const PICK = { rule: 'Written rule', today: 'Page today' };
  function render() {
    sections.forEach((sec) => {
      const a = answers[sec.dataset.n] || {};
      sec.querySelectorAll('.pg-draw-side').forEach((sd) => {
        const me = sd.dataset.side === a.pick;
        sd.classList.toggle('is-chosen', me); sd.classList.toggle('is-dimmed', !!a.pick && !me); sd.setAttribute('aria-pressed', String(me));
      });
      const ta = sec.querySelector('textarea');
      if (ta && document.activeElement !== ta) ta.value = a.comment || '';
    });
    document.getElementById('vote-count').textContent = answered(total) + ' of ' + total + ' answered';
    navCount();
  }
  const set = (n, patch) => { answers[n] = Object.assign({}, answers[n], patch); save(answers); render(); };
  function choose(sd) {
    const n = sd.closest('.pg-vote').dataset.n, cur = (answers[n] || {}).pick;
    set(n, { pick: cur === sd.dataset.side ? null : sd.dataset.side });
  }
  document.addEventListener('click', (e) => { const sd = e.target.closest('.pg-vote .pg-draw-side'); if (sd) choose(sd); });
  document.addEventListener('keydown', (e) => {
    const sd = e.target.closest && e.target.closest('.pg-vote .pg-draw-side');
    if (sd && (e.key === 'Enter' || e.key === ' ')) { e.preventDefault(); choose(sd); }
  });
  document.addEventListener('input', (e) => { if (e.target.matches('.pg-vote textarea')) set(e.target.dataset.n, { comment: e.target.value }); });
  const isOpen = (sec) => !(answers[sec.dataset.n] || {}).pick;
  document.getElementById('vote-next').addEventListener('click', () => {
    const y = 80, here = sections.findIndex((sec) => sec.getBoundingClientRect().top > y);
    const order = here < 0 ? sections : sections.slice(here).concat(sections.slice(0, here));
    const next = order.find(isOpen);
    if (next) next.scrollIntoView({ behavior: 'smooth', block: 'start' });
  });
  document.getElementById('vote-accept').addEventListener('click', () => {
    sections.forEach((sec) => { if (isOpen(sec)) answers[sec.dataset.n] = Object.assign({}, answers[sec.dataset.n], { pick: sec.dataset.rec }); });
    save(answers); render();
  });
  document.getElementById('vote-copy').addEventListener('click', () => {
    const text = sections.map((sec) => {
      const a = answers[sec.dataset.n] || {}, c = (a.comment || '').trim();
      return sec.dataset.n + '. ' + sec.dataset.title + ': ' + (a.pick ? PICK[a.pick] : 'open') + (c ? ' — ' + c : '');
    }).join('\n');
    const done = () => { const m = document.getElementById('vote-copied'); m.hidden = false; clearTimeout(m.t); m.t = setTimeout(() => { m.hidden = true; }, 2000); };
    const fallback = () => { const t = h('textarea', { style: 'position:fixed;opacity:0' }); t.value = text; document.body.append(t); t.select(); document.execCommand('copy'); t.remove(); done(); };
    if (navigator.clipboard && window.isSecureContext) navigator.clipboard.writeText(text).then(done, fallback); else fallback();
  });
  render();
})();
