// borrowed-fields.html: the fields that keep a native thing their class does not own (data/borrowed-fields.json), with
// a verdict each. Problems first, then the verdict cards, an assembly x verdict table and the field list; cards, table
// cells and problems filter the list. Every count is computed from the fields; a count the file states differently
// shows as a warning.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el, short, label, assemblyLink, fitList } = ReportPage;

  const data = await fetch("data/borrowed-fields.json", { cache: "no-store" }).then(r => r.json());
  const fields = data.fields;

  const VERDICTS = {
    "needed": { name: "Needed", short: "Needed", colour: "#4a90c2" },
    "owner-hands-it-out": { name: "Owner can hand it out", short: "Hand out", colour: "#9a7fc4" },
    "parameter": { name: "Parameter", short: "Param.", colour: "#6f9e4f" },
    "owned": { name: "Owned", short: "Owned", colour: "#a58a5a" },
    "dead": { name: "Dead", short: "Dead", colour: "#8a8f98" },
  };
  const verdictOf = f => VERDICTS[f.verdict] ?? { name: f.verdict, colour: "#8a8f98" };
  const id = f => `${short(f.class)}.${f.field}`;

  // The problems: each is a predicate over the fields plus what to say. The words for the two leaks are hand-kept (the
  // file's reasons say more); a named field that the data does not mark the same way shows as a warning.
  const LEAK_WORDS = {
    "X11SettingsState.Display": "X11Settings.OpenWatch opens an X11 display and never closes it",
    "ShapeBase.Curves": "the SKPath is never disposed",
  };
  const leaks = fields.filter(f => /\bLEAK\b/.test(f.reason));
  const unchecked = fields.filter(f => f.verdict === "dead" && /unchecked/i.test(f.reason));
  const mistakes = fields.filter(f => f.verdict === "owned" && f.alreadyOwnedByThisClass);
  const problems = [
    { these: leaks, html: () => [el("b", null, `${leaks.length} leaks: `), ...leaks.flatMap((f, i) => [...(i ? ["; "] : []), el("code", null, id(f)), ` — ${LEAK_WORDS[id(f)] ?? f.reason}`])] },
    { these: unchecked, html: () => [el("b", null, `${unchecked.length} 'dead' verdicts rest on unchecked COM reference-keeping: `), ...unchecked.flatMap((f, i) => [...(i ? [", "] : []), el("code", null, id(f))])] },
    { these: mistakes, html: () => [el("b", null, `${mistakes.length} 'owned' fields are the rule's mistake: `), "the class already creates and releases them; the value comes through its own constructor."] },
  ];
  const warnings = Object.keys(LEAK_WORDS).filter(k => !leaks.some(f => id(f) === k)).map(k => `${k} is not marked as a leak in the data`);

  // Filter: a verdict, an assembly, or a problem; the list shows what matches.
  const filter = { verdict: null, assembly: null, problem: null };
  const shown = () => filter.problem ? filter.problem.these
    : fields.filter(f => (!filter.verdict || f.verdict === filter.verdict) && (!filter.assembly || f.assembly === filter.assembly));

  // Problems.
  for (const p of problems) {
    const li = el("li"); li.append(...p.html());
    li.onclick = () => { const on = filter.problem === p; Object.assign(filter, { verdict: null, assembly: null, problem: on ? null : p }); render(); };
    p.li = li;
    $("problemList").append(li);
  }

  // Verdict cards.
  const verdictKeys = data.verdicts ?? Object.keys(VERDICTS);
  const cards = new Map();
  for (const v of verdictKeys) {
    const these = fields.filter(f => f.verdict === v), d = VERDICTS[v];
    const btn = el("button"); btn.style.setProperty("--m", d.colour);
    btn.append(el("b", null, these.length), el("span", null, d.name));
    const already = these.filter(f => f.alreadyOwnedByThisClass).length;
    btn.append(already ? el("i", "sub", `${already} already owned`) : el("i", null, "verdict"));
    if (data.counts && data.counts[v] !== these.length) warnings.push(`the file says ${data.counts[v]} ${d.name}, the fields hold ${these.length}`);
    btn.onclick = () => { filter.verdict = filter.verdict === v ? null : v; filter.problem = null; render(); };
    cards.set(v, btn);
    $("verdicts").append(btn);
  }
  if (data.alreadyOwnedByThisClass != null && data.alreadyOwnedByThisClass !== mistakes.length) warnings.push(`the file says ${data.alreadyOwnedByThisClass} already owned, the fields hold ${mistakes.length}`);

  // Assembly x verdict table.
  const assemblies = [...new Set(fields.map(f => f.assembly))].sort();
  const cellButtons = [];
  const head = el("tr"); head.append(el("th", null, "Assembly"), ...verdictKeys.map(v => { const th = el("th", null, VERDICTS[v].short); th.title = VERDICTS[v].name; return th; }), el("th", null, "All"));
  $("matrix").append(head);
  const cell = (assembly, verdict) => {
    const n = fields.filter(f => (!assembly || f.assembly === assembly) && (!verdict || f.verdict === verdict)).length;
    const b = el("button", null, String(n)); b.disabled = !n;
    b.dataset.assembly = assembly ?? ""; b.dataset.verdict = verdict ?? "";
    b.onclick = () => { Object.assign(filter, { assembly, verdict, problem: null }); render(); };
    cellButtons.push(b);
    const td = el("td"); td.append(b); return td;
  };
  for (const a of assemblies) {
    const tr = el("tr"), name = el("td"), b = el("button", "asm", label(a));
    b.title = `All borrowed fields of ${a}`;
    b.onclick = () => { Object.assign(filter, { assembly: a, verdict: null, problem: null }); render(); };
    name.append(b); tr.append(name, ...verdictKeys.map(v => cell(a, v)), cell(a, null));
    $("matrix").append(tr);
    for (const v of verdictKeys) {
      const n = fields.filter(f => f.assembly === a && f.verdict === v).length, said = data.countsByAssembly?.[a]?.[v] ?? 0;
      if (said !== n) warnings.push(`${label(a)}: the file says ${said} ${VERDICTS[v].name}, the fields hold ${n}`);
    }
  }
  const total = el("tr", "total"); total.append(el("td", null, "All"), ...verdictKeys.map(v => cell(null, v)), cell(null, null));
  $("matrix").append(total);

  $("about").textContent = `${fields.length} fields that keep a native thing their class does not own · ${data.generated ?? ""}`;
  $("about").title = data.source ?? "";
  if (warnings.length) { const w = el("div", "warn", `Data does not match: ${warnings.join("; ")}`); $("problems").append(w); }

  function fieldRow(f) {
    const d = verdictOf(f), row = el("div", "f"); row.style.setProperty("--m", d.colour);
    const top = el("div", "top"), a = assemblyLink(short(f.class), f.assembly, `${f.class} — open ${f.assembly} in Types by category`);
    top.append(a, el("span", "field", `.${f.field}`), el("span", "type", f.type), el("span", "v", d.name));
    if (f.alreadyOwnedByThisClass) top.append(el("span", "own", "already owned by this class"));
    top.append(el("span", "at", f.fileLine));
    row.append(top, el("div", "why", f.reason));
    if (f.pointsTo) row.append(el("div", "to", `→ ${f.pointsTo}`));
    return row;
  }

  function render() {
    for (const [v, b] of cards) b.setAttribute("aria-pressed", String(filter.verdict === v && !filter.assembly && !filter.problem));
    for (const b of cellButtons) b.classList.toggle("on", !filter.problem && (b.dataset.assembly || null) === filter.assembly && (b.dataset.verdict || null) === filter.verdict && !!(filter.assembly || filter.verdict));
    for (const p of problems) p.li.classList.toggle("on", filter.problem === p);
    const list = shown();
    const what = filter.problem ? "Problem" : [filter.assembly && label(filter.assembly), filter.verdict && VERDICTS[filter.verdict].name].filter(Boolean).join(" · ") || "All fields";
    $("listHead").replaceChildren(el("span", null, `${what}: ${list.length}`));
    // The data holds no reason groups for the needed fields, so each needed field shows its own reason.
    if (!filter.problem && filter.verdict === "needed" && !fields.some(f => f.group)) $("listHead").append(el("span", "note", "no reason groups in the data: each field shows its reason"));
    if (filter.verdict || filter.assembly || filter.problem) {
      const clear = el("button", null, "show all"); clear.onclick = () => { Object.assign(filter, { verdict: null, assembly: null, problem: null }); render(); };
      $("listHead").append(clear);
    }
    $("list").replaceChildren(...list.map(fieldRow));
  }

  render();
  fitList();
})();
