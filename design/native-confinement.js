// native-confinement.html: the DN0113 findings (data/native-confinement.json, made by tools/native-confinement.py from
// the overnight findings). Rule: a native value (nint, nuint, a pointer or a function pointer) may exist only as a
// private field of the one class that creates it and releases it in Dispose. Problems first, then a card per reason, an
// assembly x kind table and the findings grouped by class (the #234 cleanup list). Cards, table cells, problems and the
// class search filter the list.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el, label, assemblyLink, fitList } = ReportPage;
  const data = await fetch("data/native-confinement.json", { cache: "no-store" }).then(r => r.json());
  const items = data.items;

  const REASONS = {
    "not a private field": { colour: "#4a90c2", note: "in a signature, property or non-private field" },
    "callback signature": { colour: "#e6b450", note: "open question: [UnmanagedCallersOnly]" },
    "not released in Dispose": { colour: "#d65a4a", note: "a field" },
    "not created by its own native call": { colour: "#9a7fc4", note: "a field" },
  };
  const colourOf = r => REASONS[r]?.colour ?? "#8a8f98";
  const KINDS = ["field", "property", "parameter", "return", "record member", "interface member", "base type"].filter(k => items.some(f => f.kind === k));
  const assemblies = [...new Set(items.map(f => f.assembly))];

  // Problems.
  const callbacks = items.filter(f => f.reasons.includes("callback signature"));
  const outside = items.filter(f => !/\.Native$/.test(f.assembly));
  const outsideBy = [...new Set(outside.map(f => f.assembly))].map(a => `${label(a).replace(/^CrossPlatform\./, "")} ${outside.filter(f => f.assembly === a).length}`);
  const problems = [
    { these: callbacks, html: [el("b", null, `${callbacks.length} callback signatures ([UnmanagedCallersOnly]) are counted as findings`),
      " because the rule's exceptions name only P/Invoke declarations. Open question for Tim: are they exceptions too?"] },
    { these: outside, html: [el("b", null, `${outside.length} findings outside the .Native assemblies: `), outsideBy.join(", ")] },
  ];

  const filter = { reason: null, assembly: null, kind: null, problem: null, text: "" };
  const clear = () => Object.assign(filter, { reason: null, assembly: null, kind: null, problem: null });
  const shown = () => (filter.problem ? filter.problem.these : items.filter(f => (!filter.reason || f.reasons.includes(filter.reason))
    && (!filter.assembly || f.assembly === filter.assembly) && (!filter.kind || f.kind === filter.kind)))
    .filter(f => !filter.text || f.class.toLowerCase().includes(filter.text) || f.member.toLowerCase().includes(filter.text));

  for (const p of problems) {
    const li = el("li"); li.append(...p.html);
    li.onclick = () => { const on = filter.problem === p; clear(); filter.problem = on ? null : p; render(); };
    p.li = li; $("problemList").append(li);
  }

  // A card per reason. A field can carry two reasons, so the cards add up to more than the findings.
  const cards = new Map();
  for (const [r, d] of Object.entries(REASONS)) {
    const btn = el("button"); btn.style.setProperty("--m", d.colour);
    btn.append(el("b", null, items.filter(f => f.reasons.includes(r)).length), el("span", null, r), el("i", r === "callback signature" ? "sub" : null, d.note));
    btn.onclick = () => { const on = filter.reason === r; clear(); filter.reason = on ? null : r; render(); };
    cards.set(r, btn); $("reasons").append(btn);
  }
  $("reasons").append(el("span", "note", `${items.length} findings in ${new Set(items.map(f => `${f.assembly}|${f.class}`)).size} classes; a field can have two reasons`));

  // Assembly x kind table.
  const cellButtons = [];
  const cell = (assembly, kind) => {
    const n = items.filter(f => (!assembly || f.assembly === assembly) && (!kind || f.kind === kind)).length;
    const b = el("button", null, String(n)); b.disabled = !n;
    b.dataset.assembly = assembly ?? ""; b.dataset.kind = kind ?? "";
    b.onclick = () => { clear(); Object.assign(filter, { assembly, kind }); render(); };
    cellButtons.push(b); const td = el("td"); td.append(b); return td;
  };
  const SHORT = { "property": "prop.", "parameter": "param.", "record member": "record", "interface member": "interface", "base type": "base" };
  const head = el("tr"); head.append(el("th", null, "Assembly"), ...KINDS.map(k => { const th = el("th", null, SHORT[k] ?? k); th.title = k; return th; }), el("th", null, "All"));
  $("matrix").append(head);
  for (const a of assemblies) {
    const tr = el("tr"), name = el("td"), b = el("button", "asm", label(a));
    b.onclick = () => { clear(); filter.assembly = a; render(); };
    name.append(b); tr.append(name, ...KINDS.map(k => cell(a, k)), cell(a, null)); $("matrix").append(tr);
  }
  const total = el("tr", "total"); total.append(el("td", null, "All"), ...KINDS.map(k => cell(null, k)), cell(null, null));
  $("matrix").append(total);

  $("about").textContent = `${items.length} findings · rule ${data.rule}`;
  $("about").title = data.source ?? "";

  function row(f) {
    const r = el("div", "f"); r.style.setProperty("--m", colourOf(f.reasons[0]));
    const top = el("div", "top");
    top.append(el("span", "chip", f.kind), el("span", "field", f.member), el("span", "type", f.type));
    for (const why of f.reasons) { const c = el("span", "chip", why); c.style.setProperty("--m", colourOf(why)); top.append(c); }
    top.append(el("span", "at", f.fileLine));
    r.append(top);
    return r;
  }

  function render() {
    for (const [r, b] of cards) b.setAttribute("aria-pressed", String(filter.reason === r));
    for (const b of cellButtons) b.classList.toggle("on", !filter.problem && !filter.reason && (b.dataset.assembly || null) === filter.assembly && (b.dataset.kind || null) === filter.kind && !!(filter.assembly || filter.kind));
    for (const p of problems) p.li.classList.toggle("on", filter.problem === p);
    const list = shown();
    const groups = new Map();
    for (const f of list) { const k = `${f.assembly}|${f.class}`; if (!groups.has(k)) groups.set(k, []); groups.get(k).push(f); }
    const what = filter.problem ? "Problem" : [filter.reason, filter.assembly && label(filter.assembly), filter.kind].filter(Boolean).join(" · ") || "All findings";
    const search = el("input"); search.id = "search"; search.placeholder = "find class or member"; search.value = filter.text;
    search.oninput = () => { filter.text = search.value.trim().toLowerCase(); render(); $("search").focus(); };
    $("listHead").replaceChildren(el("span", null, `${what}: ${list.length} in ${groups.size} classes`), search);
    if (filter.reason || filter.assembly || filter.kind || filter.problem || filter.text) {
      const all = el("button", null, "show all"); all.onclick = () => { clear(); filter.text = ""; render(); }; $("listHead").append(all);
    }
    // Small lists open every class; large ones show the classes with their counts, opened by a click.
    const open = list.length <= 80;
    $("list").replaceChildren(...[...groups.values()].map(fs => {
      const g = el("details", "grp"); g.open = open;
      const s = el("summary");
      s.append(assemblyLink(fs[0].class, fs[0].assembly), el("span", "n", `${fs.length}`), el("span", "asm", label(fs[0].assembly)));
      g.append(s);
      g.addEventListener("toggle", () => { if (g.open && g.children.length === 1) g.append(...fs.map(row)); }, { once: false });
      if (open) g.append(...fs.map(row));
      return g;
    }));
  }

  render();
  fitList();
})();
