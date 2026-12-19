// pinvoke-markings.html: Tim's review of the PROPOSED ownership marking of each P/Invoke that hands back a native value
// (data/pinvoke-markings.json). Rule: a P/Invoke counts as creating something owned only when it is marked
// [return: Owned] or [Owned] out.
// Two tabs. "Decide": the decisions (three problems, and every row whose data carries an ambiguity note, merged where
// they overlap), one at a time in plain sentences. "All": one line per P/Invoke with Agree / Change, opening to details.
// Answers stay in this browser (localStorage, { id: { answer: "agree" | "change", marking, note } }); a problem decision
// is stored the same way under "decision:<key>", with marking = the chosen option. "Export my answers" downloads them.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el, short, plain } = ReportPage;
  const data = await fetch("data/pinvoke-markings.json", { cache: "no-store" }).then(r => r.json());
  const all = data.markings;

  const MARKINGS = {
    "Owned": { colour: "#4a90c2", says: "The declaration is marked [return: Owned]: whoever calls it must release what it hands back, and the rules check that they do." },
    "Not owned": { colour: "#6f9e4f", says: "The declaration stays unmarked: what it hands back is borrowed, and the caller must not release it." },
    "Not a handle": { colour: "#8a8f98", says: "The declaration stays unmarked: what it hands back is a plain number, not a native thing to release." },
    "Kept for the process": { colour: "#a58a5a", says: "What it hands back lives until the process ends; nothing releases it, on purpose." },
  };
  const colourOf = m => (MARKINGS[m] ?? { colour: "#8a8f98" }).colour;
  const idOf = m => `${m.class}.${m.method}|${m.entryPoint}`;
  const byEntry = ep => all.filter(m => m.entryPoint === ep);
  const byMethod = (ep, method) => all.find(m => m.entryPoint === ep && m.method === method);
  const ambiguous = m => /ambiguous/i.test(m.note ?? "");

  const whereLine = list => { const w = [...new Set(list)]; return w.length ? el("div", "where", `Where: ${w.join(" · ")}`) : null; };

  // Answers.
  const KEY = "denice.pinvoke-markings.answers";
  const answers = JSON.parse(localStorage.getItem(KEY) ?? "{}");
  const save = () => { localStorage.setItem(KEY, JSON.stringify(answers)); summary(); };

  // A sentence saying what a P/Invoke is, from the data only (the data does not say what each function does).
  // When the data has them, "does" (what the native function does) and "usedFor" (what our code uses it for) say it;
  // "usedAt" goes in the Where line.
  const described = m => !!(m?.does || m?.usedFor);
  const whatIs = m => described(m) ? [m.does, m.usedFor].filter(Boolean).map(t => t.trim().replace(/([^.])$/, "$1.")).join(" ")
    : `${m.entryPoint} (from ${m.library.replace(/^.*\//, "")}) hands back a native value (it ${m.handsBack}). Our class ${short(m.class)} declares it as ${m.method}.`;
  const usedAt = ms => ms.filter(m => m?.usedAt).flatMap(m => String(m.usedAt).split(/\s*[;,]\s*/));
  // The documentation quotes of some rows; one quote shared by several rows shows once, with a link per row.
  const docs = ms => [...new Set(ms.map(m => m.docQuote))].map(quote => {
    const q = el("blockquote", null, `“${quote}”`);
    for (const m of ms.filter(x => x.docQuote === quote)) { const a = el("a", null, `${m.entryPoint} documentation`); a.href = m.docUrl; a.target = "_blank"; a.rel = "noopener"; q.append(a); }
    return q;
  });

  // The three problems, in plain words (their wording is Tim's brief); then each row with an ambiguity note that no
  // problem already covers.
  const pulse = [byEntry("pa_context_get_module_info_list")[0], byEntry("pa_context_unload_module")[0]].filter(Boolean);
  const message = byMethod("objc_msgSend", "Message");
  const egl = [...byEntry("eglGetDisplay"), ...byEntry("EGL_GetPlatformDisplayEXT")];
  const problems = [
    { key: "decision:pulse-leak", title: "Leak in PulseSpeechCapture.Await (Linux proof code)", short: "Leak: PulseAudio operations", rows: pulse,
      what: pulse.every(described) ? pulse.map(whatIs) : [`${pulse.map(m => m.entryPoint).join(" and ")} (from libpulse) each hand back a PulseAudio operation. Our class PulseAudio declares them; PulseSpeechCapture in the Linux proof code calls them and waits for each operation to finish.`],
      code: ["The operations from pa_context_get_module_info_list and pa_context_unload_module are released only after the wait succeeds. When the wait times out after 5 seconds it throws, and they are never released."],
      where: [...usedAt(pulse), ...pulse.flatMap(m => [...plain(m.ourRelease).where, ...plain(m.note).where])],
      choices: [
        { label: "Fix: release in a finally block", says: "Each operation is released whether the wait succeeds or times out.", recommended: true, why: "The documentation says an operation must be unreferenced even if it is not used." },
        { label: "Leave it", says: "Each time the wait times out, the two operations stay unreleased." },
      ] },
    { key: "decision:objc-message", title: "One objc_msgSend declaration for two kinds of message", short: "objc_msgSend Message", rows: [message].filter(Boolean),
      what: [whatIs(message), "The objc_msgSend `Message` declaration is used both for messages that create objects we own (alloc, new, newCommandQueue) and for plain lookups, so one marking can't be right."],
      code: [plain(message?.ourRelease).text, plain(message?.note).text], where: [...usedAt([message]), ...plain(message?.ourRelease).where, ...plain(message?.note).where],
      choices: [
        { label: "Split into two declarations", says: "One declaration marked [return: Owned] for the messages that create objects, one unmarked for lookups.", recommended: true, why: "Ownership follows the message sent, not the function, so each kind needs its own declaration." },
        { label: "Mark it Owned", says: "Every result counts as owned, including plain lookups that must not be released." },
        { label: "Leave unmarked", says: "Every result counts as borrowed, including the objects we create (such as newCommandQueue's)." },
      ] },
    { key: "decision:egl-display", title: "eglGetDisplay / EGL_GetPlatformDisplayEXT: a shared display", short: "EGL display lookups", rows: egl,
      what: [...egl.map(whatIs), "Repeated calls return the same display. eglTerminate undoes eglInitialize, not the lookup."],
      code: egl.map(m => `${m.entryPoint}: ${plain(m.ourRelease).text}.`), where: [...usedAt(egl), ...egl.flatMap(m => plain(m.ourRelease).where)],
      choices: [
        { label: "Not owned", says: MARKINGS["Not owned"].says, recommended: true, why: "Repeated calls return the same display, so no caller owns it; eglTerminate pairs with eglInitialize." },
        { label: "Owned", says: MARKINGS["Owned"].says },
      ] },
  ].filter(p => p.rows.length);
  const covered = new Map(problems.flatMap(p => p.rows.map(m => [idOf(m), p])));
  // The one reason for a row's proposed marking: the last sentence of its ambiguity note, without the "Ambiguous:" lead.
  const reasonOf = note => {
    const last = note.split(/(?<=\.["”]?)\s+(?=[A-Z])/).map(x => x.trim()).filter(Boolean).at(-1) ?? note;
    return /^[^:]*ambiguous[^:]*:/i.test(last) ? last.replace(/^[^;]*;\s*/, "").replace(/^[^:]*ambiguous[^:]*:\s*/i, "").replace(/^./, c => c.toUpperCase()) : last;
  };
  const rowDecisions = all.filter(m => ambiguous(m) && !covered.has(idOf(m))).map(m => {
    const note = plain(m.note), ours = plain(m.ourRelease);
    return { key: idOf(m), row: m, title: `${m.entryPoint}: proposed ${m.proposed}`, short: m.entryPoint, rows: [m],
      what: [whatIs(m)], code: [`${ours.text}.`, `Release function: ${m.releaseFunction}.`], where: [...usedAt([m]), ...ours.where, ...note.where], amb: note.text,
      choices: Object.keys(MARKINGS).map(n => ({ label: n, says: MARKINGS[n].says, recommended: n === m.proposed, why: n === m.proposed ? reasonOf(note.text) : null })) };
  });
  const decisions = [...problems, ...rowDecisions];
  const decisionOf = m => covered.get(idOf(m)) ?? rowDecisions.find(d => d.key === idOf(m));

  // Choosing in a decision: a problem stores the option; a row stores a marking, "agree" when it is the proposed one.
  function choose(d, c) {
    const now = answers[d.key];
    if (now?.marking === c.label) { delete answers[d.key]; save(); return; }
    answers[d.key] = { answer: c.recommended ? "agree" : "change", marking: c.label, note: now?.note ?? "" };
    save();
  }

  // Tabs.
  let tab = "decide", current = decisions[0];
  function showTab(t) {
    tab = t;
    $("tabDecide").setAttribute("aria-selected", String(t === "decide")); $("tabAll").setAttribute("aria-selected", String(t === "all"));
    $("decide").hidden = t !== "decide"; $("all").hidden = t !== "all";
    if (t === "decide") renderDecide(); else renderAll();
  }
  $("tabDecide").textContent = `Decide (${decisions.length})`; $("tabAll").textContent = `All ${all.length}`;
  $("tabDecide").onclick = () => showTab("decide"); $("tabAll").onclick = () => showTab("all");
  const open = d => { current = d; showTab("decide"); };

  function summary() {
    const decided = decisions.filter(d => answers[d.key]).length;
    const reviewed = all.filter(m => answers[idOf(m)] || (covered.has(idOf(m)) && answers[covered.get(idOf(m)).key])).length;
    $("summary").replaceChildren("Decided ", el("b", null, `${decided} of ${decisions.length}`), " · rows reviewed ", el("b", null, `${reviewed} of ${all.length}`));
    if (tab === "decide") for (const b of $("dlist").children) b.lastChild.replaceWith(stateOf(b._d));
  }
  const stateOf = d => { const a = answers[d.key]; return el("span", a ? "done" : null, a ? `answered: ${a.marking}` : "not answered"); };

  function renderDecide() {
    $("dlist").replaceChildren(...decisions.map(d => {
      const b = el("button", (d.rows.length && covered.has(idOf(d.rows[0])) ? "problem" : "") + (d === current ? " on" : ""));
      b._d = d; b.append(el("b", null, d.short), stateOf(d)); b.onclick = () => { current = d; renderDecide(); };
      return b;
    }));
    const d = current, v = $("dview"), isProblem = covered.has(idOf(d.rows[0]));
    v.replaceChildren(el("div", "kind" + (isProblem ? "" : " amb"), isProblem ? "Problem" : "The data marks this ambiguous"), el("h2", null, d.title));
    v.append(el("h3", null, "What this is"), ...d.what.filter(Boolean).map(t => el("p", null, t)));
    v.append(el("h3", null, "What the documentation says"), ...docs(d.rows));
    v.append(el("h3", null, "What our code does with it today"), ...d.code.filter(Boolean).map(t => el("p", null, t)));
    if (d.amb) v.append(el("h3", null, "Why it is ambiguous"), el("p", null, d.amb));
    const w = whereLine(d.where); if (w) v.append(w);
    v.append(el("h3", null, "Your choice"));
    const box = el("div", "choices");
    for (const c of d.choices) {
      const b = el("button", answers[d.key]?.marking === c.label ? "on" : null);
      b.append(el("b", null, c.label), c.recommended ? el("span", "rec", "Recommended") : el("span"), el("span", "says", c.says));
      if (c.recommended && c.why) b.append(el("span", "why", `Why: ${c.why}`));
      b.onclick = () => { choose(d, c); renderDecide(); };
      box.append(b);
    }
    v.append(box, el("h3", null, "Your note"));
    const note = el("textarea"); note.placeholder = "anything to add (saved with your choice)"; note.value = answers[d.key]?.note ?? "";
    note.oninput = () => { if (!answers[d.key]) answers[d.key] = { answer: "change", marking: "", note: "" }; answers[d.key].note = note.value; save(); };
    v.append(note);
    v.scrollTop = 0;
  }

  // All: one line per P/Invoke; Agree / Change, or a link to the decision that covers it.
  const expanded = new Set();
  function renderAll() {
    const counts = Object.keys(MARKINGS).map(n => [n, all.filter(m => m.proposed === n).length]);
    const off = counts.filter(([n, c]) => (data.counts?.[n] ?? 0) !== c).map(([n, c]) => `${n}: file ${data.counts?.[n] ?? 0}, rows ${c}`);
    $("countsLine").replaceChildren(`${all.length} P/Invokes · proposed: `, ...counts.flatMap(([n, c], i) => [...(i ? [" · "] : []), `${n} `, el("b", null, c)]),
      ...(off.length ? [el("span", "warn", ` · does not match the file: ${off.join("; ")}`)] : []));
    $("rows").replaceChildren(...all.map(line));
  }
  function line(m) {
    const id = idOf(m), d = decisionOf(m), problem = covered.get(id), box = el("div", "line"); box.style.setProperty("--m", colourOf(m.proposed));
    const l = el("div", "l"), tw = el("span", "tw", expanded.has(id) ? "▾" : "▸");
    const ctl = el("span", "ctl");
    if (problem) {
      const a = el("a", "dec", "open decision →"); a.title = problem.title; a.href = "#"; a.onclick = e => { e.preventDefault(); e.stopPropagation(); open(problem); };
      ctl.append(answers[problem.key] ? el("span", null, `${answers[problem.key].marking}`) : el("span", null, "not answered"), a);
    } else {
      const a = answers[id], agree = el("button", a?.answer === "agree" ? "on" : null, "Agree"), change = el("button", "chg" + (a?.answer === "change" ? " on" : ""), "Change");
      agree.onclick = e => { e.stopPropagation(); a?.answer === "agree" ? delete answers[id] : (answers[id] = { answer: "agree", marking: m.proposed, note: a?.note ?? "" }); save(); box.replaceWith(line(m)); };
      change.onclick = e => { e.stopPropagation(); a?.answer === "change" ? delete answers[id] : (answers[id] = { answer: "change", marking: Object.keys(MARKINGS).find(n => n !== m.proposed), note: a?.note ?? "" }); expanded.add(id); save(); box.replaceWith(line(m)); };
      ctl.append(agree, change);
      if (a?.answer === "change") {
        const pick = el("select"); for (const n of Object.keys(MARKINGS)) { const o = el("option", null, n); o.value = n; pick.append(o); }
        pick.value = a.marking; pick.onclick = e => e.stopPropagation(); pick.onchange = () => { answers[id].marking = pick.value; save(); };
        ctl.append(pick);
      }
      if (d) { const link = el("a", "dec", "decision →"); link.href = "#"; link.onclick = e => { e.preventDefault(); e.stopPropagation(); open(d); }; ctl.append(link); }
    }
    l.append(tw, el("b", null, `${short(m.class)}.${m.method}`), el("span", "fn", `${m.entryPoint} · ${m.library.replace(/^.*\//, "")}`), el("span", "pm", m.proposed), ctl);
    l.onclick = () => { expanded.has(id) ? expanded.delete(id) : expanded.add(id); box.replaceWith(line(m)); };
    box.append(l);
    if (expanded.has(id)) {
      const det = el("div", "details"), dl = el("dl"), add = (k, v) => { if (v) dl.append(el("dt", null, k), el("dd", null, v)); };
      const ours = plain(m.ourRelease), note = plain(m.note);
      const q = el("dd"); q.append(`“${m.docQuote}” `); const a = el("a", null, "documentation"); a.href = m.docUrl; a.target = "_blank"; a.rel = "noopener"; q.append(a);
      dl.append(el("dt", null, "Documentation"), q);
      add("What it does", m.does); add("Our code uses it for", m.usedFor);
      add("Hands back", m.handsBack); add("Release function", m.releaseFunction); add("Our code today", ours.text);
      add("Leak", m.leak ? "yes" : null); add(ambiguous(m) ? "Ambiguity" : "Note", note.text); add("Recognizer", m.recognizerRelease);
      det.append(dl);
      const w = whereLine([...usedAt([m]), ...ours.where, ...note.where]); if (w) det.append(w);
      if (!problem && answers[id]?.answer === "change") {
        const t = el("textarea"); t.placeholder = "your note"; t.value = answers[id].note ?? ""; t.oninput = () => { answers[id].note = t.value; save(); };
        det.append(t);
      }
      box.append(det);
    }
    return box;
  }

  $("export").onclick = () => {
    const out = { exported: new Date().toISOString(), data: { title: data.title, computed: data.computed, source: data.source },
      decisions: decisions.filter(d => answers[d.key]).map(d => ({ id: d.key, title: d.title, ...answers[d.key] })),
      answers: all.filter(m => answers[idOf(m)]).map(m => ({ id: idOf(m), os: m.os, class: m.class, method: m.method,
        entryPoint: m.entryPoint, proposed: m.proposed, ...answers[idOf(m)] })) };
    const a = el("a"); a.href = URL.createObjectURL(new Blob([JSON.stringify(out, null, 1)], { type: "application/json" }));
    a.download = "pinvoke-markings-answers.json"; a.click(); URL.revokeObjectURL(a.href);
  };

  showTab("decide");
  summary();
})();
