// pinvokes.html: the P/Invoke census (data/pinvokes.json): every production P/Invoke, whether it hands back a native
// value (group a) or only acts on values (group b), and for group a whether a release call ends what it made. Problems
// first, then the cards, an OS x group table and the list. Cards, table cells, problems and the search filter the list.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el, short, label, assemblyLink, fitList } = ReportPage;
  const data = await fetch("data/pinvokes.json", { cache: "no-store" }).then(r => r.json());
  const all = data.pinvokes;

  // The selections: each card and each table column is one of these.
  const pct = n => `${Math.round(100 * n / all.length)}%`;
  const SELECTIONS = [
    { key: "all", name: "All", colour: "#8a8f98", test: () => true },
    { key: "a", name: "Returns a native value", colour: "#d98a3f", test: p => p.group === "a", note: n => pct(n), title: data.groups?.a },
    { key: "b", name: "Only acts", colour: "#6f9e4f", test: p => p.group === "b", note: n => pct(n), title: data.groups?.b },
    { key: "paired", name: "Paired", colour: "#4a90c2", test: p => p.release === "paired", note: () => "a release call ends it" },
    { key: "never", name: "Never released", colour: "#d65a4a", test: p => p.release === "never released", note: () => "lower bound: see problems" },
  ];
  const sel = k => SELECTIONS.find(s => s.key === k);

  // Problems: the pairing note is the data's own words; the lookups are the never-released calls that create nothing.
  const LOOKUPS = /^(GetProcAddress|_dyld_get_image_\w+|XRootWindow)$/;
  const lookups = all.filter(p => p.release === "never released" && LOOKUPS.test(p.entryPoint));
  const never = all.filter(sel("never").test);
  const problems = [
    { these: all.filter(p => p.group === "a"), html: [el("b", null, "Pairing is matched by release-call names and is a lower bound. "), "The data's note: ", el("span", "quote", data.pairing ?? "")] },
    { these: lookups, html: [el("b", null, `Many of the ${never.length} 'never released' are lookups that create nothing: `), lookups.map(p => p.entryPoint).join(", "), "."] },
  ];

  const filter = { sel: null, os: null, problem: null, text: "" };
  const clear = () => Object.assign(filter, { sel: null, os: null, problem: null });
  const shown = () => (filter.problem ? filter.problem.these : all.filter(p => (!filter.sel || sel(filter.sel).test(p)) && (!filter.os || p.os === filter.os)))
    .filter(p => !filter.text || [p.entryPoint, p.method, p.class, p.library].some(x => String(x).toLowerCase().includes(filter.text)));

  for (const p of problems) {
    const li = el("li"); li.append(...p.html);
    li.onclick = () => { const on = filter.problem === p; clear(); filter.problem = on ? null : p; render(); };
    p.li = li; $("problemList").append(li);
  }

  const cards = new Map();
  for (const s of SELECTIONS) {
    const n = all.filter(s.test).length, btn = el("button"); btn.style.setProperty("--m", s.colour);
    btn.append(el("b", null, n), el("span", null, s.name), el("i", null, s.note ? s.note(n) : "P/Invokes"));
    if (s.title) btn.title = s.title;
    btn.onclick = () => { const on = filter.sel === s.key && !filter.os; clear(); filter.sel = on || s.key === "all" ? null : s.key; render(); };
    cards.set(s.key, btn); $("groups").append(btn);
  }

  // OS x group table.
  const oses = [...new Set(all.map(p => p.os))];
  const cols = SELECTIONS.filter(s => s.key !== "all").concat(sel("all"));
  const cellButtons = [];
  const cell = (os, key) => {
    const n = all.filter(p => (!os || p.os === os) && sel(key).test(p)).length;
    const b = el("button", null, String(n)); b.disabled = !n; b.dataset.os = os ?? ""; b.dataset.sel = key;
    b.onclick = () => { clear(); Object.assign(filter, { os, sel: key === "all" ? null : key }); render(); };
    cellButtons.push(b); const td = el("td"); td.append(b); return td;
  };
  const head = el("tr"); head.append(el("th", null, "OS"), ...cols.map(s => el("th", null, s.name)));
  $("matrix").append(head);
  for (const os of oses) {
    const tr = el("tr"), name = el("td"), b = el("button", "asm", os);
    b.title = [...new Set(all.filter(p => p.os === os).map(p => p.assembly))].join(", ");
    b.onclick = () => { clear(); filter.os = os; render(); };
    name.append(b); tr.append(name, ...cols.map(s => cell(os, s.key))); $("matrix").append(tr);
  }
  const total = el("tr", "total"); total.append(el("td", null, "All"), ...cols.map(s => cell(null, s.key)));
  $("matrix").append(total);

  $("about").textContent = `${all.length} P/Invokes · ${data.computed?.split(",")[0] ?? ""}`;
  $("about").title = data.computed ?? "";

  function row(p) {
    const s = p.group === "a" ? (p.release === "paired" ? sel("paired") : sel("never")) : sel("b");
    const r = el("div", "f"); r.style.setProperty("--m", s.colour);
    const top = el("div", "top");
    top.append(el("span", "field", p.entryPoint), el("span", "type", p.library));
    const g = el("span", "chip", p.group === "a" ? `a: ${p.handsBack || "hands back a native value"}` : "b: only acts"); g.style.setProperty("--m", sel(p.group).colour); top.append(g);
    if (p.release) { const c = el("span", "chip", p.release); c.style.setProperty("--m", s.colour); top.append(c); }
    const how = el("div", "top to"); const name = el("span"); name.append(assemblyLink(short(p.class), p.assembly, `${p.class} — open ${p.assembly} in Types by category`), `.${p.method}`);
    how.append(name, el("span", "at", `${p.os} · ${label(p.assembly)}`));
    r.append(top, how);
    return r;
  }

  function render() {
    for (const [k, b] of cards) b.setAttribute("aria-pressed", String(!filter.problem && !filter.os && (filter.sel === k || (k === "all" && !filter.sel && !filter.text))));
    for (const b of cellButtons) b.classList.toggle("on", !filter.problem && !!filter.os && (b.dataset.os || null) === filter.os && (b.dataset.sel === "all" ? !filter.sel : b.dataset.sel === filter.sel));
    for (const p of problems) p.li.classList.toggle("on", filter.problem === p);
    const list = shown();
    const what = filter.problem ? "Problem" : [filter.os, filter.sel && sel(filter.sel).name].filter(Boolean).join(" · ") || "All P/Invokes";
    const search = el("input"); search.id = "search"; search.placeholder = "search"; search.title = "entry point, method, class or library"; search.value = filter.text;
    search.oninput = () => { filter.text = search.value.trim().toLowerCase(); render(); $("search").focus(); };
    $("listHead").replaceChildren(el("span", null, `${what}: ${list.length}`), search);
    if (filter.sel || filter.os || filter.problem || filter.text) {
      const b = el("button", null, "show all"); b.onclick = () => { clear(); filter.text = ""; render(); }; $("listHead").append(b);
    }
    $("list").replaceChildren(...list.map(row));
  }

  render();
  fitList();
})();
