/* The speech control's parts, Tim's decided design (CONVERSATION.md sections 5, 8 and 9; DECIDED below), composed here
 * until they are built into components.js. Option-only props from the first Choices pages are kept for the next choices page.
 * Built ONLY by composing the existing components in ../components.js (IconButton, Transcript, VoiceControls,
 * TextField, BrowserDisplay, LayoutShell). No existing component is copied or changed. Everything new is named here:
 *   PIcons.conversation, PIcons.stop        proposed icons (the first is JARVIS's Conversation tab icon)
 *   speechView(input)                       proposed ONE state table: state -> every part's props (JARVIS controlState.ts)
 *   StatusChip(props)                       proposed component: what Denice is doing, on the transcript's border
 *   ProposedSpeechRegion(props)             the decided SpeechRegion (136pt closed: the 112pt live window, voice row on its border). Its
 *                                           conversation part (chip, Transcript, Jump, message input) is ONE element,
 *                                           moved between the speech region and the display, never copied.
 *   conversationGeometry(mode, W, H, open)  proposed LayoutShell.compute input `conversation`: where things go when
 *                                           the full conversation is the display's content (section 9).
 *   Proposed Transcript props (simulated on the design pages by applyLook, marked DESIGN PAGES ONLY):
 *     look 'lines' (today) | 'bubbles' | 'sides' (comparison only), density 'compact' (closed) | 'comfortable' (open),
 *     labels bool (name and time over the first bubble of a run), turns[].at (ms; the time shown).
 *   Proposed BrowserDisplay content value 'conversation' (simulated by placeConversation, DESIGN PAGES ONLY).
 * Added for the Choices page (each one made once here and reused by every option that needs it):
 *   PIcons.showDisplay, PIcons.layouts, PIcons.bringBack   proposed icons for the controls row and the edge tab
 *   LayoutMenu(props)                       proposed component: the short list of the six layouts (layout button)
 *   EdgeTab(props)                          proposed component: the thin tab at the right edge while the display is away
 *   ProposedWindow(host, mode, W, H)        the one design-pages window: LayoutShell + ProposedSpeechRegion, drawn from
 *                                           one spec (moved here from conversation.html so every page uses one copy)
 *   Proposed SpeechRegion props: messageInput 'always', names 'never'|'open'|'always', box (closed box height),
 *     squeeze (narrow meter below 288), loadEarlier, thinking, groupGap; proposed LayoutShell inputs: extra controls in
 *     the controls row, the edge tab, a region under the orb, the orb over the display (all DESIGN PAGES ONLY placement).
 * Sample text is labelled "Sample". */
(function () {
  'use strict';
  const UI = window.DeniceUI;
  const { h, IconButton, Transcript, VoiceControls, TextField, LayoutShell, token, reducedMotion } = UI;
  const svg = (inner) => '<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">' + inner + '</svg>';
  const floor4 = (v) => Math.floor(v / 4) * 4;

  // ── Proposed icons ──
  const PIcons = {
    // JARVIS CentreArea.tsx, the Conversation view's tab icon
    conversation: () => svg('<path d="M4 5h16v10H9l-5 4z"/><line x1="8" y1="9" x2="16" y2="9"/><line x1="8" y1="12" x2="13" y2="12"/>'),
    stop: () => svg('<rect x="6" y="6" width="12" height="12" rx="2" fill="currentColor" stroke="none"/>'),
    // Choices page: a window with a panel sliding in from the right (Show the display)
    showDisplay: () => svg('<rect x="3" y="4" width="18" height="16" rx="2"/><line x1="14" y1="4" x2="14" y2="20"/><path d="M11 9l-3 3 3 3"/>'),
    // Choices page: three columns (the six layouts)
    layouts: () => svg('<rect x="3" y="4" width="18" height="16" rx="2"/><line x1="9" y1="4" x2="9" y2="20"/><line x1="15" y1="4" x2="15" y2="20"/>'),
    // Choices page: the mirror of Move away (bring the display back in from the right)
    bringBack: () => svg('<path d="M15 6l-6 6 6 6"/>'),
  };

  // ── Proposed: the ONE state table. Every mode passes the same input; no mode decides what a state shows. ──
  // input: { activity: 'idle'|'hearing'|'thinking'|'speaking'|'overlap'|'dictating', mic: 'listening'|'muted'|'off',
  //          voiceOut: 'on'|'muted', field (dictation target name), error {text, bad}|null }
  const CHIP = {
    idle: { light: 'rest', text: () => 'Listening' },
    hearing: { light: 'hearing', text: () => 'Hearing you' },
    thinking: { light: 'thinking', text: () => 'Thinking', announce: true },
    speaking: { light: 'speaking', text: () => 'Speaking' },
    overlap: { light: 'overlap', text: () => 'Speaking · hearing you' },
    dictating: { light: 'dictating', text: (i) => 'Dictating into ' + i.field },
  };
  /** The orb state each written state shows (SPEC.md section 4.1): every written state is a sub-state of one orb state.
   *  Tim: "The orb on recognizes "listening" state ... regardless of the reason" (dictating is a sub-state of listening).
   *  Errors have no orb state yet (open): the orb stays the plain sphere. Mute and mic off change nothing (jarvis.ts:89-90). */
  const ORB = { idle: 'listening', hearing: 'listening', dictating: 'listening', thinking: 'thinking', speaking: 'speaking', overlap: 'speaking' };
  function speechView(i) {
    const micOpen = i.mic === 'listening';
    let chip = null;
    if (i.error) chip = { light: 'error', text: i.error.text, announce: true };
    else if (i.activity === 'idle' || i.activity === 'hearing' || i.activity === 'dictating') {
      if (micOpen) { const c = CHIP[i.activity]; chip = { light: c.light, text: c.text(i) }; }   // mic shut: the meter's word says it
    } else { const c = CHIP[i.activity]; chip = { light: c.light, text: c.text(i), announce: !!c.announce }; }
    const speaking = i.activity === 'speaking' || i.activity === 'overlap';
    return {
      chip,
      orb: i.error ? null : ORB[i.activity],
      stop: speaking,   // Stop shows only while she is speaking (JARVIS StopControl: absent otherwise)
      voice: {
        hearing: i.mic === 'muted' ? 'muted' : i.mic === 'off' ? 'off' : 'listening',
        saying: i.voiceOut === 'muted' ? 'muted' : i.activity === 'overlap' ? 'stopped' : speaking ? 'speaking' : 'silent',
        health: i.error ? { text: i.error.text, bad: !!i.error.bad } : null,
      },
    };
  }

  // ── Proposed: StatusChip ──
  /** StatusChip: one short line naming what Denice is doing. props: chip {light, text, announce} | null.
   *  Visual only (aria-hidden); a separate polite status announces Thinking and errors once each (not Listening /
   *  Hearing / Speaking: the user is doing or hearing those already). */
  function StatusChip(props) {
    const light = h('span', { class: 'dn-p-light', 'aria-hidden': 'true', html: '<i></i><i></i><i></i>' });
    const text = h('span', { class: 'dn-p-chip-text' });
    const el = h('span', { class: 'dn-p-chip', 'aria-hidden': 'true' }, [light, text]);
    const say = h('span', { class: 'dn-visually-hidden', role: 'status' });
    const c = { props: Object.assign({ chip: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const k = c.props.chip;
      el.hidden = !k;
      if (k) { el.dataset.light = k.light; text.textContent = k.text; el.title = k.text; }
      const next = k && k.announce ? k.text : '';
      if (say.textContent !== next) say.textContent = next;
      return c;
    };
    c.el = el; c.status = say; c.set({});
    return c;
  }

  // ── Proposed Transcript props look / density / labels: DESIGN PAGES ONLY simulation ──
  const timeText = (ms) => new Date(ms).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' });   // local, 12-hour
  const sideOf = (t) => (t.who === 'denice' || t.who === 'user' ? t.who : 'note');
  /** DESIGN PAGES ONLY. components.js Transcript has no `look` prop yet, so after each Transcript.set the page marks
   *  the rendered turns the way the proposed Transcript render would: data-look and data-density on the panel,
   *  data-run (solo | first | mid | last) on each turn, and one label/time line before the first turn of each run
   *  when labels is on. Turns map 1:1 onto the rendered <p class="dn-turn"> in order. In the app this is
   *  Transcript's own render (one owner); nothing else touches the log. */
  function applyLook(transcript, turns, o) {
    const panel = transcript.el, sc = panel.querySelector('.dn-transcript-scroll');
    panel.dataset.look = o.look; panel.dataset.density = o.density;
    sc.querySelectorAll('.dn-p-meta, .dn-p-thinking').forEach((n) => n.remove());
    const ps = [...sc.children].filter((n) => n.classList.contains('dn-turn'));
    // Proposed groupGap (ms, 0 = by speaker only): a new run also starts when this long passed since the last turn.
    const joins = (a, b) => a && b && sideOf(a) === sideOf(b) && sideOf(a) !== 'note' &&
      !(o.groupGap && a.at && b.at && b.at - a.at >= o.groupGap);
    ps.forEach((p, i) => {
      const t = turns[i]; if (!t) return;
      const s = sideOf(t), prev = turns[i - 1], next = turns[i + 1];
      const joinPrev = joins(prev, t), joinNext = joins(t, next);
      p.dataset.run = joinPrev ? (joinNext ? 'mid' : 'last') : (joinNext ? 'first' : 'solo');
      if (o.look !== 'lines' && o.labels && s !== 'note' && !joinPrev) {
        // integrated (decided): the name and time sit IN the bubble's top border instead of on a line above it.
        const meta = h(o.integrated ? 'span' : 'div', { class: 'dn-p-meta' + (o.integrated ? ' dn-p-meta-in' : ''), 'data-who': s, 'aria-hidden': 'true' },
          [h('span', { text: s === 'denice' ? 'Denice' : 'You' })].concat(t.at ? [h('time', { text: timeText(t.at) })] : []));
        if (o.integrated) p.prepend(meta); else p.before(meta);
      }
    });
    if (o.actions) recordActions(ps, turns, o);
    // Proposed thinking prop: a three-dot bubble on Denice's side while she composes (not something said: aria-hidden).
    if (o.thinking && o.look !== 'lines') {
      sc.append(h('p', { class: 'dn-turn dn-p-thinking', 'data-who': 'denice', 'data-run': 'solo', 'aria-hidden': 'true', html: '<i></i><i></i><i></i>' }));
    }
    follow(sc);
  }
  // ── Proposed: recorded actions (Choices 2). Everything Denice does is a turn in the one conversation (who 'action'),
  //    so it is recorded even when it is shown small. `actions` picks how the record looks:
  //    'each'   every action is its own light-grey line; it expands to its detail;
  //    'task'   one grey summary line per task (the actions in a row with the same `task`); it expands to the steps;
  //    'border' the actions fold into the bottom border of the bubble they belong to: the turn named by the first
  //             action's `attach` (a turn id), else the Denice bubble before them; a host with no words of its own
  //             (text '') is a slim record bubble that holds only the pill;
  //    'gutter' only a thin grey mark at the log's left edge, one dot per action; it expands to the steps.
  //    expanded: drawn open. A failed action (error) is red in every look. ──
  const CHEVRON = '<svg viewBox="0 0 24 24" aria-hidden="true" focusable="false"><path d="M9 6l6 6-6 6"/></svg>';
  /** Expander: a head that opens and closes a body (aria-expanded). One part for every expandable record. */
  function Expander(head, body, open, cls) {
    const btn = h('button', { type: 'button', class: 'dn-p-x-head', 'aria-expanded': String(!!open), html: CHEVRON }, head);
    const el = h('span', { class: 'dn-p-x' + (cls ? ' ' + cls : ''), 'data-open': String(!!open) }, [btn, h('span', { class: 'dn-p-x-body' }, body)]);
    btn.addEventListener('click', () => { const o = el.dataset.open !== 'true'; el.dataset.open = String(o); btn.setAttribute('aria-expanded', String(o)); });
    return el;
  }
  const stepLine = (t) => h('span', { class: 'dn-p-step' + (t.error ? ' is-error' : '') }, [h('span', { text: t.text }), h('span', { class: 'dn-p-step-detail', text: t.detail || '' })]);
  const countText = (g) => { const bad = g.filter((t) => t.error).length; return [h('span', { text: g.length + (g.length === 1 ? ' step' : ' steps') })].concat(bad ? [h('span', { class: 'is-error', text: bad + ' error' })] : []); };
  function recordActions(ps, turns, o) {
    // groups: runs of action turns in a row (same task)
    const groups = [];
    ps.forEach((p, i) => {
      const t = turns[i]; if (!t || t.who !== 'action') return;
      const last = groups[groups.length - 1];
      if (last && last.end === i - 1 && last.turns[0].task === t.task) { last.ps.push(p); last.turns.push(t); last.end = i; }
      else groups.push({ start: i, end: i, ps: [p], turns: [t] });
    });
    groups.forEach((g) => {
      const first = g.ps[0];
      const clear = (keep) => g.ps.forEach((p) => { if (p !== keep) p.remove(); });
      if (o.actions === 'each') {
        g.ps.forEach((p, k) => { const t = g.turns[k]; p.dataset.rec = 'line'; p.classList.toggle('is-error', !!t.error);
          p.replaceChildren(Expander([h('span', { text: t.text })], [h('span', { class: 'dn-p-step-detail', text: t.detail || '' })], o.expanded)); });
      } else if (o.actions === 'task') {
        first.dataset.rec = 'line'; first.classList.toggle('is-error', g.turns.some((t) => t.error));
        first.replaceChildren(Expander([h('span', { text: g.turns[0].task || g.turns[0].text })].concat(countText(g.turns)), g.turns.map(stepLine), o.expanded));
        clear(first);
      } else if (o.actions === 'border') {
        let k = g.turns[0].attach != null ? turns.findIndex((t) => t.id === g.turns[0].attach) : g.start - 1;
        if (g.turns[0].attach == null) {
          while (k >= 0 && turns[k].who !== 'denice') k--;
          if (k < 0) { k = g.end + 1; while (k < turns.length && turns[k].who !== 'denice') k++; }
        }
        const host = ps[k];
        if (host) { host.classList.add('has-rec'); host.classList.toggle('is-rec-only', !turns[k].text); // one action: the pill names it and opens to its detail; several: the pill counts them and opens to the steps
          const one = g.turns.length === 1 ? g.turns[0] : null;
          host.append(Expander(one ? [h('span', { class: one.error ? 'is-error' : '', text: one.text })] : countText(g.turns),
            one ? [h('span', { class: 'dn-p-step-detail', text: one.detail || '' })] : g.turns.map(stepLine), o.expanded, 'dn-p-x-border')); }
        clear(null);
      } else if (o.actions === 'gutter') {
        first.dataset.rec = 'gutter';
        const dots = h('span', { class: 'dn-p-dots' }, g.turns.map((t) => h('i', { class: t.error ? 'is-error' : '' })));
        first.replaceChildren(Expander([dots], g.turns.map(stepLine), o.expanded, 'dn-p-x-gutter'));
        clear(first);
      }
    });
  }

  /** The follow rule (CONVERSATION.md 2.5) as the storyboards need it: newest at the bottom; while Denice speaks the
   *  lit word is kept in view, at least 8pt below the top (JARVIS MessageList READ_TOP = 8). */
  function follow(sc) {
    sc.scrollTop = sc.scrollHeight;
    const now = sc.querySelector('.dn-word.is-now');
    if (!now) return;
    const top = now.getBoundingClientRect().top - sc.getBoundingClientRect().top + sc.scrollTop;
    if (top < sc.scrollTop + 8) sc.scrollTop = Math.max(0, top - 8);
  }

  // ── The decided SpeechRegion (closed: the 112pt live window with the voice row on its bottom border, 136pt) ──
  /** ProposedSpeechRegion. props: transcript (Transcript props), view (speechView output), open bool (the full
   *  conversation is in the display), look 'bubbles'|'lines'|'sides', messageInput bool (decided: a box in the open conversation;
   *  shown only while open), input (TextField props), following bool (false = the user scrolled back: "Jump to
   *  latest" shows), onToggle, onStop, onJump.
   *  Parts, in DOM (= focus) order: conversation part [chip, Transcript, Jump, message input] | voice row
   *  [Conversation toggle, Stop, VoiceControls]. r.convo is the conversation part: ONE element that LayoutShell moves
   *  into the display while open and back when closed (placeConversation). */
  /*  Choices-page props (proposed): messageInput false | true (open only) | 'always' (also closed: the region grows by
   *  the field and its gap, 36 + 8 = 44), names 'never' | 'open' | 'always' (the name and time line), box (closed
   *  transcript box height, px; default the 96 token), squeeze (the meter narrows so the row fits 256), loadEarlier
   *  (a "Load earlier" pill at the top of the open log), thinking (three-dot bubble), groupGap (ms; 0 = by speaker),
   *  toggleDisabled (null, or the reason the conversation button is greyed: it becomes the button's label). */
  function ProposedSpeechRegion(props) {
    const p = Object.assign({ transcript: {}, view: speechView({ activity: 'idle', mic: 'listening', voiceOut: 'on' }), open: false,
      look: 'bubbles', messageInput: false, input: {}, following: true, onToggle: null, onStop: null, onJump: null,
      names: 'open', box: 0, squeeze: false, loadEarlier: false, thinking: false, groupGap: 0, onEarlier: null, toggleDisabled: null,
      integrated: false, actions: null, expanded: false }, props);
    const transcript = Transcript(p.transcript);
    const chip = StatusChip({});
    // Jump and Load earlier are the one pill look (dn-p-jump); only their place differs.
    const jump = h('button', { type: 'button', class: 'dn-p-jump', text: 'Jump to latest ↓', onclick: () => p.onJump && p.onJump() });
    const earlier = h('button', { type: 'button', class: 'dn-p-jump dn-p-earlier', text: 'Load earlier', onclick: () => p.onEarlier && p.onEarlier() });
    const twrap = h('div', { class: 'dn-p-twrap' }, [chip, transcript, jump, earlier]);
    const input = TextField(Object.assign({ variant: 'standard', label: 'Message Denice', placeholder: 'Type a message' }, p.input));
    input.el.classList.add('dn-p-input');
    const convo = h('div', { class: 'dn-p-convo' }, [twrap, input]);
    const toggle = IconButton({ size: 'small', icon: PIcons.conversation(), pressed: false, onClick: () => p.onToggle && p.onToggle() });
    const stop = IconButton({ size: 'small', icon: PIcons.stop(), label: 'Stop speaking', onClick: () => p.onStop && p.onStop() });
    const voice = VoiceControls({});
    const row = h('div', { class: 'dn-p-row' }, [toggle, stop, voice]);
    const el = h('section', { class: 'dn-speech dn-p-speech', 'aria-label': 'Speech' }, [convo, row, chip.status]);
    const id = 'dn-p-log-' + Math.random().toString(36).slice(2, 8);
    transcript.el.querySelector('.dn-transcript-scroll').id = id;
    toggle.el.setAttribute('aria-controls', id);   // proposed IconButton prop `controls`
    const r = { el, convo, transcript, chip, input, toggle, stop, voice, props: p };
    r.set = (np) => {
      Object.assign(p, np);
      el.dataset.open = String(!!p.open); convo.dataset.open = String(!!p.open);
      if (p.box) el.style.setProperty('--dn-p-closed-box', p.box + 'px'); else el.style.removeProperty('--dn-p-closed-box');
      row.dataset.squeeze = String(!!p.squeeze);
      // integrated (decided): the voice row sits IN the conversation's bottom border, always (open and closed).
      twrap.dataset.integrated = String(!!p.integrated);
      if (p.integrated && row.parentNode !== twrap) twrap.append(row);
      if (!p.integrated && row.parentNode !== el) el.insertBefore(row, chip.status);
      transcript.set(Object.assign({}, p.transcript, { speakerMuted: p.view.voice.saying === 'muted' }));
      applyLook(transcript, transcript.props.turns, { look: p.look, density: p.open ? 'comfortable' : 'compact',
        labels: p.names === 'always' || (p.names === 'open' && !!p.open), groupGap: p.groupGap, thinking: !!p.thinking,
        integrated: !!p.integrated, actions: p.actions, expanded: !!p.expanded });
      chip.set({ chip: p.view.chip });
      voice.set(p.view.voice);
      stop.el.hidden = !p.view.stop;
      toggle.set({ pressed: !!p.open, label: p.open ? 'Hide the conversation' : 'Show the conversation', disabled: !!p.toggleDisabled });
      if (p.toggleDisabled) toggle.set({ label: p.toggleDisabled });
      input.el.hidden = !((p.open && p.messageInput) || p.messageInput === 'always');
      input.set(p.input);
      jump.hidden = !!p.following;
      earlier.hidden = !(p.open && p.loadEarlier);
      return r;
    };
    r.set({});
    return r;
  }

  // ── Proposed: where things go when the full conversation opens (CONVERSATION.md section 9) ──
  /** The mode opening the display uses from None. Decided (SPEC.md 3): Tim chose "Golden Left". One constant, one place. */
  const DISPLAY_MODE_FROM_NONE = 'goldenLeft';
  /** Tim's decided design (SPEC.md and CONVERSATION.md): Golden Left with the conversation as the main display; voice
   *  controls, names and times, and the status label integrated into borders; closed live window 112pt (16 taller);
   *  names and times when open; actions and dictation recorded as the border pill; no thinking bubble. Every page that
   *  draws the decided design gets it from here (ProposedWindow.showDecided). */
  const DECIDED = Object.freeze({ mode: 'goldenLeft', openMode: 'goldenLeft', integrated: true, extra: 16,
    region: Object.freeze({ box: 112, names: 'open', actions: 'border', thinking: false, loadEarlier: true }) });
  /** Same as LayoutShell.compute, plus `open`: the full conversation is the DISPLAY's content (the page is suspended).
   *  ONE rule for all six modes:
   *   1. a mode with no display (None) opens the display the normal way: the layout becomes `o.fromNone` (default
   *      DISPLAY_MODE_FROM_NONE) and the display enters from the right (LayoutShell's existing mode change);
   *   2. the conversation part moves into the display; the speech region keeps only its voice row (24pt), so the 104pt
   *      it gave up goes back to its neighbour through the same formulas: the orb's area (under-orb modes) or the
   *      display (main-bottom modes). Nothing is covered and the display never gets smaller.
   *  o.openMode (decided: 'goldenLeft'): the layout every mode moves to while the conversation is open; closing returns
   *  to `mode`. Tim: "I want it Denice Orb placed in a Golden Left with the conversation as the main display on the right."
   *  o (Choices page, proposed): extra = points the CLOSED speech region grows by (a message box always shown: 44; a
   *  112pt live window: 16), taken from the same neighbour by the same rule; keepLive = the four lines stay under the
   *  orb while the conversation is open (the speech region keeps its closed height). */
  function conversationGeometry(mode, W, H, open, o) {
    o = o || {};
    const layoutMode = open && o.openMode ? o.openMode : open && mode === 'none' ? (o.fromNone || DISPLAY_MODE_FROM_NONE) : mode;
    const g = LayoutShell.compute(layoutMode, W, H);
    g.layoutMode = layoutMode; g.open = !!open; g.keepLive = !!(open && o.keepLive);
    // integrated (decided): the voice row sits centred on the box's bottom border instead of under it, so the closed
    // region loses the 8pt speech gap (the box grows by the row's upper half, so the log keeps its full height); the open
    // region keeps nothing (the row went with the conversation).
    const lift = o.integrated ? token('--dn-speech-gap') : 0;
    const closedH = g.speech.height + (o.extra || 0) - lift;
    resizeSpeech(g, open && !o.keepLive ? (o.integrated ? 0 : token('--dn-size-small')) : closedH);
    return g;
  }
  /** The one give-and-take rule: the speech region becomes `height` tall (still bottom-anchored); the difference goes
   *  to (or comes from) the orb's area in under-orb modes and the display in main-bottom modes. */
  function resizeSpeech(g, height) {
    const t = g.t, dy = g.speech.height - height;
    if (!dy) return g;
    g.speech = Object.assign({}, g.speech, { y: g.speech.y + dy, height });
    if (g.speechPlacement === 'under-orb') {
      const area = { x: g.orbArea.x, y: t.M, width: g.orbArea.width, height: g.speech.y - t.G - t.M };
      g.orbArea = area;
      g.orb = LayoutShell.orbIn(area, g.height, t);   // the same orb rule as LayoutShell.compute
    } else {
      g.display = Object.assign({}, g.display, { height: g.display.height + dy });
    }
    return g;
  }

  /** DESIGN PAGES ONLY: LayoutShell has no `conversation` input yet. After the shell is set to g.layoutMode (its own
   *  mode-change motion), the page re-places the speech region, orb and display from conversationGeometry and moves
   *  the ONE conversation part: open -> into the display (simulating BrowserDisplay content 'conversation' with the
   *  existing content 'empty' frame; the host hides the page's tab, so it stops painting), closed -> back into the
   *  speech region. The swap fades with the display's existing page-swap motion (--dn-motion-page). */
  function placeConversation(shell, region, g) {
    if (shell.props.mode !== g.layoutMode) shell.set({ mode: g.layoutMode });
    const q = (n) => shell.el.querySelector('[data-region="' + n + '"]');
    const sp = q('speech');
    if (sp.firstChild !== region.el) sp.replaceChildren(region.el);
    placeRect(sp, g.speech);
    placeRect(q('orb'), { x: g.orb.x, y: g.orb.y, width: g.orb.size, height: g.orb.size });
    shell.parts.orb.set({ size: g.orb.size });
    if (g.display) placeRect(q('display'), g.display);
    moveConvo(shell, region, g.open && !g.keepLive);
  }
  const placeRect = (node, r) => { node.style.left = r.x + 'px'; node.style.top = r.y + 'px'; node.style.width = r.width + 'px'; node.style.height = r.height + 'px'; };
  /** Moves one region's conversation part into the display (intoDisplay) or back into its region: the one move. */
  function moveConvo(shell, region, intoDisplay) {
    const display = shell.parts.display;
    const host = intoDisplay ? (display.set({ content: 'empty' }), display.el.querySelector('.dn-display-empty')) : region.el;
    if (region.convo.parentNode === host) return;
    if (intoDisplay) host.append(region.convo); else region.el.prepend(region.convo);
    if (!intoDisplay && display.props.content !== 'browser') display.set({ content: 'browser' });
    if (!reducedMotion(shell.el)) {
      region.convo.classList.add('dn-p-in');
      requestAnimationFrame(() => requestAnimationFrame(() => region.convo.classList.remove('dn-p-in')));
    }
  }

  // ── Proposed: LayoutMenu (the layout button's short list) ──
  /** LayoutMenu: a short list of the six layouts under the layout button. props: open bool, current mode id,
   *  hidden [mode ids not offered], onPick(id). A menu of radio items (WAI-ARIA menu pattern). */
  function LayoutMenu(props) {
    const el = h('div', { class: 'dn-p-menu', role: 'menu', 'aria-label': 'Layout' });
    const c = { props: Object.assign({ open: false, current: 'goldenRight', hidden: [], onPick: null }, props) };
    c.set = (p) => {
      Object.assign(c.props, p);
      const q = c.props;
      el.hidden = !q.open;
      el.replaceChildren(...LayoutShell.MODES.filter((m) => !q.hidden.includes(m.id)).map((m) => h('button', {
        type: 'button', class: 'dn-p-menu-item', role: 'menuitemradio', 'aria-checked': String(m.id === q.current), text: m.name,
        onclick: () => q.onPick && q.onPick(m.id) })));
      return c;
    };
    c.el = el; c.set({});
    return c;
  }

  // ── Proposed: EdgeTab (brings the display back from the right edge) ──
  /** EdgeTab: a thin tab on the window's right edge, shown only while the display is away. props: shown, onClick. */
  function EdgeTab(props) {
    const el = h('button', { type: 'button', class: 'dn-p-edgetab', 'aria-label': 'Bring the display back', title: 'Bring the display back', html: PIcons.bringBack() });
    const c = { props: Object.assign({ shown: false, onClick: null }, props) };
    el.addEventListener('click', () => c.props.onClick && c.props.onClick());
    c.set = (p) => { Object.assign(c.props, p); el.hidden = !c.props.shown; return c; };
    c.el = el; c.set({});
    return c;
  }

  /** DESIGN PAGES ONLY: run fn with some layout tokens set to other values (the compute formulas read the tokens from
   *  the document), then put them back. Used to draw a proposed token value (for example the compact orb at 25%). */
  function withTokens(tokens, fn) {
    if (!tokens) return fn();
    const st = document.documentElement.style, old = {};
    for (const k in tokens) { old[k] = st.getPropertyValue(k); st.setProperty(k, tokens[k]); }
    try { return fn(); } finally { for (const k in old) { if (old[k]) st.setProperty(k, old[k]); else st.removeProperty(k); } }
  }

  /** ProposedWindow: the one design-pages window. A LayoutShell with a sample page and the proposed speech region; every
   *  page draws through draw() (the conversation page's states) or show(spec) (the Choices page), so the placement
   *  code exists once. The add-ons (extra controls, layout menu, edge tab, a region under the orb, a second live
   *  region) are each made once per window and only shown or hidden.
   *  spec: { mode, W, H, state (a STATES id or a state object), open, look, region (extra ProposedSpeechRegion props),
   *          transcript (extra Transcript props), extra, keepLive, fromNone, diagnostics, showDisplayButton, layoutButton,
   *          menu (LayoutMenu props), edgeTab, underOrb ('subtitles' | null), orbOver, tokens, theme, pageTheme, page,
   *          dictation {dictation, interim, draft}, scrollTop, integrated } */
  function ProposedWindow(host, mode, W, H) {
    const s = LayoutShell.mount(host, { mode, width: W, height: H, labels: false });
    s.el.dataset.dnTheme = 'dark';
    const browser = window.DesignPages ? window.DesignPages.SampleBrowser(s.parts.display) : null;
    const r = ProposedSpeechRegion({});
    const w = { s, r, mode, W, H, g: null, browser };
    const controls = s.el.querySelector('[data-region="controls"]');
    const add = {};
    w.draw = (st, open, look, extra, o) => withTokens(o && o.tokens, () => {
      if (s.props.width !== w.W || s.props.height !== w.H) s.set({ width: w.W, height: w.H });
      s.set(Object.assign({}, o && o.shell, (!open || w.mode !== 'none') ? { mode: w.mode } : {}));
      const g = conversationGeometry(w.mode, w.W, w.H, open, o);
      placeConversation(s, r, g);
      const regionOpen = open && !(o && o.keepLive);   // "It stays too": the four lines stay closed under the orb
      r.set(Object.assign(stateProps(st, { open: regionOpen, look }), extra || {}));
      if (open && !regionOpen) r.toggle.set({ pressed: true, label: 'Hide the conversation' });
      settleScroll(r, st);
      w.g = g; return g;
    });
    w.show = (spec) => {
      const sp = Object.assign({ mode: w.mode, W: w.W, H: w.H, state: 'idle', open: false, look: 'bubbles' }, spec);
      w.mode = sp.mode; w.W = sp.W; w.H = sp.H;
      applyThemeOnce(s.el, sp.theme || 'dark');
      const st = typeof sp.state === 'string' ? STATES.find((x) => x.id === sp.state) : sp.state;
      // Every proposed prop is given each time (the region keeps props between sets), so one step never leaks into the next.
      const reg = Object.assign({ names: 'open', box: 0, squeeze: false, loadEarlier: false, thinking: false, groupGap: 0, toggleDisabled: null,
        integrated: !!sp.integrated, actions: null, expanded: false }, sp.region || {});
      reg.transcript = Object.assign({ turns: st.turns, spoken: st.spoken || null, highlight: 'glow', lines: 4, align: 'start', faded: false }, sp.transcript || {});
      const g = w.draw(st, !!sp.open, sp.look, reg, { extra: sp.extra, keepLive: sp.keepLive, fromNone: sp.fromNone, openMode: sp.openMode, tokens: sp.tokens, integrated: !!sp.integrated,
        shell: { display: { pageTheme: sp.pageTheme || 'system' } } });
      if (sp.scrollTop) r.transcript.el.querySelector('.dn-transcript-scroll').scrollTop = 0;
      // Second live region: the full conversation in the display while the four lines also stay (option "It stays too").
      if (g.keepLive) {
        if (!add.live) add.live = ProposedSpeechRegion({});
        add.live.set(Object.assign(stateProps(st, { open: true, look: sp.look }), reg, { open: true }));
        moveConvo(s, add.live, true);
        settleScroll(add.live, st);
      } else if (add.live && add.live.convo.parentNode !== add.live.el) moveConvo(s, add.live, false);
      // Diagnostics: the display shows the empty Diagnostics view unless the conversation is in it.
      // diagnostics: true = in the display; 'rightBar' = the button is on but the display keeps the page.
      // orbState: this window shows a specific state, so the orb shows that state's JARVIS look (else the plain sphere).
      const orbState = sp.orbState ? speechView(st.input).orb : null;
      s.parts.orb.set({ state: orbState, level: orbState === 'speaking' && window.DesignPages ? window.DesignPages.sampleSpeechLevel : 0 });
      s.parts.diagnostics.set({ pressed: !!sp.diagnostics });
      const diagInDisplay = sp.diagnostics === true;
      if (diagInDisplay && !g.open) s.parts.display.set({ content: 'empty' });
      if (!diagInDisplay && !g.open && s.parts.display.props.content !== 'browser') s.parts.display.set({ content: 'browser' });
      // Extra buttons in the controls row, leftward from Diagnostics (SPEC 3: "go leftward from it with 8pt gaps").
      const ctl = (key, icon, label, on) => {
        if (!on && !add[key]) return;
        if (!add[key]) add[key] = IconButton({ size: 'control', icon, label });
        if (on && !add[key].el.isConnected) controls.insertBefore(add[key].el, add.menu ? add.menu.el : null);
        if (!on) add[key].el.remove();
      };
      ctl('layoutButton', PIcons.layouts(), 'Layout', !!sp.layoutButton || !!sp.menu);
      ctl('showDisplay', PIcons.showDisplay(), 'Show the display', !!sp.showDisplayButton);
      if (add.layoutButton) add.layoutButton.set({ pressed: !!(sp.menu && sp.menu.open) });
      if (sp.menu || add.menu) {
        if (!add.menu) { add.menu = LayoutMenu({}); controls.append(add.menu.el); }
        add.menu.set(Object.assign({ open: false, current: g.layoutMode, hidden: [] }, sp.menu || {}));
      }
      if (sp.edgeTab || add.edge) {
        if (!add.edge) { add.edge = EdgeTab({}); s.el.append(add.edge.el); }
        add.edge.set({ shown: !!sp.edgeTab });
      }
      // A region under the orb (option "Subtitles under the orb"): the existing Transcript, 2 lines, centred.
      if (sp.underOrb || add.sub) {
        if (!add.sub) { add.sub = Transcript({ lines: 2, align: 'center' }); add.subRegion = h('div', { class: 'dn-region', 'data-region': 'underOrb' }, [add.sub]); s.el.append(add.subRegion); }
        const sw = Math.min(token('--dn-speech-max'), Math.max(token('--dn-speech-min'), g.orb.size)), x = g.orb.x + Math.floor((g.orb.size - sw) / 2);
        placeRect(add.subRegion, { x: Math.max(g.t.M, x), y: g.orb.y + g.orb.size + g.t.G, width: sw, height: 2 * token('--dn-line-transcript') + 16 });
        add.subRegion.hidden = !sp.underOrb;
        if (sp.underOrb) add.sub.set(sp.underOrb);
      }
      // The orb over the display's corner (option "Over the display's corner").
      s.el.querySelector('[data-region="orb"]').dataset.over = String(!!sp.orbOver);
      if (sp.orbOver) {
        const q = (n) => s.el.querySelector('[data-region="' + n + '"]');
        const d = { x: g.t.M, y: g.t.TOP, width: w.W - 2 * g.t.M, height: g.display.height };
        placeRect(q('display'), d);
        const cw = Math.max(g.t.CMIN, Math.min(g.t.CMAX, floor4(g.t.CR * w.W)));   // the compact orb's formula
        placeRect(q('orb'), { x: g.t.M, y: g.t.M, width: cw, height: cw }); s.parts.orb.set({ size: cw });
      }
      if (sp.page && browser && browser.tab.hist[browser.tab.i] !== sp.page) browser.go(sp.page);
      // pageContent: a one-off SAMPLE page (title, body, box) drawn into the view slot, only when it changes.
      const pc = sp.pageContent ? JSON.stringify(sp.pageContent) : '';
      if (pc && pc !== add.pageKey) { window.DesignPages.samplePage(s.parts.display.view, sp.pageContent, 'f'); s.parts.display.set({ url: sp.pageContent.url || 'https://example.com/' }); }
      add.pageKey = pc || add.pageKey;
      s.parts.display.set(Object.assign({ dictation: 'idle', interim: '', draft: null }, sp.dictation || {}));
      s.el.dataset.dnPGrid = sp.grid || '';
      w.add = add; w.g = g;
      return g;
    };
    /** The decided design plus this step's spec (its region props are added to the decided ones, not swapped). */
    w.showDecided = (spec) => w.show(Object.assign({}, DECIDED, spec, { region: Object.assign({}, DECIDED.region, spec && spec.region) }));
    return w;
  }
  const themeSet = new WeakMap();
  function applyThemeOnce(el, theme) { if (themeSet.get(el) !== theme) { themeSet.set(el, theme); UI.applyTheme(el, theme); } }

  // ── Sample conversation and the storyboard states (design pages only) ──
  const S = (t) => 'Sample: ' + t;
  const T0 = (() => { const d = new Date(); d.setHours(16, 40, 0, 0); return d.getTime(); })();   // sample times, local
  const at = (min) => T0 + min * 60000;
  /** Sample turn builders: a user turn, a Denice turn, and (proposed) a recorded action: something Denice DID, kept in
   *  the one conversation (task: the task it belongs to; error: it failed). st builds a storyboard state. */
  const U = (id, text, min, final) => ({ id, who: 'user', text: S(text), final: final !== false, at: at(min) });
  const D = (id, text, min) => ({ id, who: 'denice', text: S(text), final: true, at: at(min) });
  const A = (id, text, detail, min, more) => Object.assign({ id, who: 'action', text: S(text), detail: S(detail), final: true, at: at(min) }, more || {});
  const st = (activity, turns, more) => Object.assign({ input: { activity, mic: 'listening', voiceOut: 'on' }, turns, spoken: null, level: .01 }, more || {});
  const BASE = [
    { id: 1, who: 'user', text: S('what is on my calendar this afternoon?'), final: true, at: at(20) },
    { id: 2, who: 'denice', text: S('two meetings, one at three and one at four thirty.'), final: true, at: at(20) },
    { id: 21, who: 'denice', text: S('Nothing after that.'), final: true, at: at(20) },
  ];
  const ASK = { id: 3, who: 'user', text: S('move the second one to tomorrow.'), final: true, at: at(21) };
  const REPLY = { id: 4, who: 'denice', text: S('Done. The four thirty is now tomorrow at the same time. The word she is saying right now is the lit one.'), final: true, at: at(21) };
  function history(n) {
    const out = [];
    for (let i = 0; i < n; i++) {
      out.push({ id: 100 + 3 * i, who: 'user', text: S('earlier question ' + (i + 1) + ' from the user.'), final: true, at: at(2 * i) });
      out.push({ id: 101 + 3 * i, who: 'denice', text: S('earlier answer ' + (i + 1) + ' from Denice, long enough to wrap onto a second line at the narrower widths.'), final: true, at: at(2 * i) });
      if (i % 2) out.push({ id: 102 + 3 * i, who: 'user', text: S('and a follow-up in the same run.'), final: true, at: at(2 * i + 1) });
    }
    return out;
  }
  const STATES = [
    { id: 'idle', name: 'Idle', input: { activity: 'idle', mic: 'listening', voiceOut: 'on' }, turns: BASE, level: .01 },
    { id: 'hearing', name: 'User speaking', input: { activity: 'hearing', mic: 'listening', voiceOut: 'on' },
      turns: BASE.concat({ id: 3, who: 'user', text: S('words still being heard'), final: false, at: at(21) }), level: .09 },
    { id: 'thinking', name: 'Denice thinking', input: { activity: 'thinking', mic: 'listening', voiceOut: 'on' }, turns: BASE.concat(ASK), level: .005 },
    { id: 'speaking', name: 'Denice speaking', input: { activity: 'speaking', mic: 'listening', voiceOut: 'on' }, turns: BASE.concat(ASK, REPLY),
      spoken: { turn: 4, word: 6 }, level: .005 },
    { id: 'bargein', name: 'User interrupts (barge-in)', input: { activity: 'overlap', mic: 'listening', voiceOut: 'on' },
      turns: BASE.concat(ASK, REPLY, { id: 5, who: 'user', text: S('wait, one more thing'), final: false, at: at(22) }), spoken: { turn: 4, word: 9 }, level: .1 },
    { id: 'dictating', name: 'User dictating into a field', input: { activity: 'dictating', mic: 'listening', voiceOut: 'on', field: 'Address' },
      turns: BASE.concat({ id: 6, who: 'user', text: '', final: true, at: at(22) }, A(7, 'Dictated into Address', '"example dot com"', 22, { attach: 6 })), level: .07,
      note: 'The words go into the Address field (the field shows the listening mark and the interim words). The conversation records it as the border pill "Dictated into Address", waiting in a slim You bubble until you speak again; then it sits in the border of your next You bubble.' },
    { id: 'acted', name: 'Denice acted (actions recorded)', input: { activity: 'idle', mic: 'listening', voiceOut: 'on' },
      turns: BASE.concat(ASK, { id: 8, who: 'denice', text: S('Done. The four thirty is now tomorrow at the same time.'), final: true, at: at(21) },
        A(9, 'Opened your calendar', 'Calendar: today', 21), A(10, 'Moved the 4:30 meeting to tomorrow', 'Meeting: Sample meeting, 4:30', 21)), level: .01,
      note: 'Her actions are recorded in the one conversation as the border pill on her reply ("2 steps"); it opens inside the bubble.' },
    { id: 'typing', name: 'User typing a message (open conversation)', input: { activity: 'idle', mic: 'listening', voiceOut: 'on' },
      turns: history(3).concat(BASE), level: .01, open: true, messageInput: true, typed: S('a message being typed'),
      note: 'A box in the open conversation: the existing TextField (standard).' },
    { id: 'muted', name: 'Muted', input: { activity: 'idle', mic: 'muted', voiceOut: 'on' }, turns: BASE, level: 0 },
    { id: 'alloff', name: 'All audio off', input: { activity: 'idle', mic: 'off', voiceOut: 'muted' }, turns: BASE.concat(ASK, REPLY), level: 0,
      note: 'Her words still arrive as text (and are announced to screen readers, because her voice is off).' },
    { id: 'error', name: 'Error or health problem', input: { activity: 'idle', mic: 'listening', voiceOut: 'on', error: { text: S('Not connected'), bad: true } },
      turns: BASE, level: 0, note: 'One error at a time (JARVIS rule: the newest). The health dot opens Diagnostics.' },
    { id: 'open', name: 'Full conversation open', input: { activity: 'speaking', mic: 'listening', voiceOut: 'on' },
      turns: history(6).concat(BASE, ASK, REPLY), spoken: { turn: 4, word: 6 }, level: .005, open: true },
    { id: 'openBack', name: 'Full conversation open, scrolled back', input: { activity: 'speaking', mic: 'listening', voiceOut: 'on' },
      turns: history(6).concat(BASE, ASK, REPLY), spoken: { turn: 4, word: 6 }, level: .005, open: true, back: true,
      note: 'The user scrolled up: following stops and "Jump to latest" shows. Scrolling back to the bottom, or Jump, follows again.' },
  ];
  function stateProps(st, o) {
    o = o || {};
    const view = speechView(st.input);
    view.voice.level = st.level;
    return { transcript: { turns: st.turns, spoken: st.spoken || null }, view, open: o.open !== undefined ? o.open : !!st.open,
      look: o.look || 'bubbles', messageInput: st.messageInput !== undefined ? st.messageInput : !!o.messageInput,
      input: { value: st.typed || '' }, following: !st.back };
  }
  /** After a set: the storyboard's static scroll position for "scrolled back" (the app's follow rule does this). */
  function settleScroll(region, st) {
    const sc = region.transcript.el.querySelector('.dn-transcript-scroll');
    if (st.back) sc.scrollTop = Math.max(0, sc.scrollHeight * .3);
    else follow(sc);
  }

  window.DeniceProposed = { PIcons, speechView, StatusChip, ProposedSpeechRegion, conversationGeometry, resizeSpeech, placeConversation,
    moveConvo, applyLook, follow, DISPLAY_MODE_FROM_NONE, STATES, stateProps, settleScroll, S, at, U, D, A, st, LayoutMenu, EdgeTab, ProposedWindow,
    withTokens, Expander, DECIDED };
})();
