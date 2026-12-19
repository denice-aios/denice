// callback-handoffs.html: rule DN0117 (data/callback-handoffs.json, from design/tools/callback-handoffs.py). Tim's
// requirement: every native callback ([UnmanagedCallersOnly]) converts its native parameters into safe managed values
// before handing anything to managed code; the managed code it calls never receives a native value. Three tabs:
// Problems (the headline, the open question, the receivers that get a raw value), By class, Counts. Every count is
// computed from the items; a count the file states differently shows as a warning.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el } = ReportPage;
  const data = await fetch("data/callback-handoffs.json", { cache: "no-store" }).then(r => r.json());
  const items = data.items;

  const CLS = {
    a: { colour: "#4a7f5a", plain: "fine: stays at the boundary" },
    b: { colour: "#4a90c2", plain: "fine: converted to a managed value" },
    c: { colour: "#c9822b", plain: "passed raw within the owner class" },
    d: { colour: "#d65a4a", plain: "passed raw to managed code" },
    "?": { colour: "#8a8f98", plain: "not classified" },
  };
  const chip = c => { const s = el("span", "cls", c); s.style.setProperty("--m", CLS[c]?.colour ?? "#8a8f98"); s.title = data.classifications?.[c] ?? CLS[c]?.plain ?? ""; return s; };
  const n = (list, c) => list.filter(x => x.classification === c).length;
  const callbacksOf = list => new Set(list.map(x => x.callback)).size;

  // Data checks: the file's own counts against the items.
  const warnings = [];
  const check = (what, said, got) => { if (said != null && said !== got) warnings.push(`${what}: the file says ${said}, the items hold ${got}`); };
  const checkBlock = (what, block, list) => {
    if (!block) return;
    check(`${what} values`, block.values, list.length); check(`${what} callbacks`, block.callbacks, callbacksOf(list));
    for (const c of Object.keys(CLS)) check(`${what} (${c})`, block.byClassification?.[c], n(list, c));
  };
  checkBlock("all", data.all, items);
  const oses = [...new Set(items.map(x => x.os))];
  for (const os of oses) checkBlock(os, data.perOs?.[os], items.filter(x => x.os === os));
  const dLinks = (data.receiversOutsideOwner ?? []).reduce((s, r) => s + r.from.length, 0);
  const shownWarnings = () => warnings.length ? [el("p", "warn", `Data does not match: ${warnings.join("; ")}`)] : [];

  // Tabs.
  const tabs = [...$("tabs").children];
  const show = t => { for (const b of tabs) { b.setAttribute("aria-selected", String(b.dataset.tab === t)); $(b.dataset.tab).hidden = b.dataset.tab !== t; } };
  for (const b of tabs) b.onclick = () => show(b.dataset.tab);

  // Problems: the headline, the open question, then the receivers outside the owner (d), grouped.
  const bad = n(items, "c") + n(items, "d"), fine = n(items, "a") + n(items, "b");
  const GROUPS = [
    { name: "Interfaces", test: r => /^I[A-Z]\w*\./.test(r) },
    { name: "AlsaEngineRedirection", test: r => r.startsWith("AlsaEngineRedirection.") },
    { name: "PulseEngineRedirection", test: r => r.startsWith("PulseEngineRedirection.") },
    { name: "Wrapper objects built around the raw value", test: r => r.startsWith("new ") },
    { name: ".NET collections keyed by a native value", test: r => /^(Dictionary|HashSet|List|CollectionExtensions)\b/.test(r) },
    { name: "Other classes", test: () => true },
  ];
  const receivers = data.receiversOutsideOwner ?? [];
  const grouped = GROUPS.map(g => ({ ...g, receivers: [] }));
  for (const r of receivers) grouped.find(g => g.test(r.receiver)).receivers.push(r);
  const wrappers = grouped.find(g => g.name.startsWith("Wrapper"));
  const wrapperValues = wrappers.receivers.reduce((s, r) => s + r.from.length, 0);
  const multi = items.filter(x => x.classification === "d" && (x.receivers ?? []).filter(r => r.classification === "d").length > 1);

  $("problemsTab").append(
    el("p", "headline", `${bad} of the ${items.length} native callback values break the rule: ${n(items, "c")} are passed raw within their owner class (c), and ${n(items, "d")} are passed raw to other classes, interfaces, wrapper objects or collections (d). The other ${fine} are fine.`),
    el("p", "rule", "The rule: every native callback ([UnmanagedCallersOnly]) must convert its native parameters into safe managed values before handing anything to managed code; the managed code it calls must never receive a native value."),
  );
  const q = el("div", "question");
  q.append(el("b", null, "Open question for Tim: "), `wrapper records such as AudioUnitReference (a Handle<nint>) and PulseCallback are counted as (d), because they are managed objects that hold the raw value. Whether a wrapper counts as "converted" is your call. ${wrapperValues} raw values go into wrapper objects today.`);
  $("problemsTab").append(q, ...shownWarnings());
  $("problemsTab").append(el("p", "rule", `Who receives a raw value outside the owner class (d): ${receivers.length} receivers, fed ${dLinks} times by the ${n(items, "d")} values (${multi.length} values go to two receivers each).`));
  const groups = el("div", "groups");
  for (const g of grouped.filter(g => g.receivers.length)) {
    const box = el("div", "group"), feeds = g.receivers.reduce((s, r) => s + r.from.length, 0);
    const h = el("h3", null, g.name + " "); h.append(el("span", null, `${g.receivers.length} ${g.receivers.length === 1 ? "receiver" : "receivers"} · ${feeds} raw ${feeds === 1 ? "value" : "values"}`));
    const ul = el("ul");
    for (const r of g.receivers) {
      const li = el("li"); li.append(el("b", null, r.receiver), el("span", null, " ← "),
        ...r.from.flatMap((f, i) => { const s = el("span", null, `${i ? ", " : ""}${f.callback} ${f.parameter.startsWith("(") ? f.parameter : `(${f.parameter})`}`); s.title = f.fileLine; s.style.color = "var(--dn-text)"; return [s]; }));
      ul.append(li);
    }
    box.append(h, ul); groups.append(box);
  }
  $("problemsTab").append(groups);

  // By class: the owner classes on the left; the selected one's callbacks, each native parameter with its classification.
  const classes = [...new Set(items.map(x => `${x.assembly}|${x.class}`))].map(k => { const [assembly, cls] = k.split("|"); return { assembly, cls, items: items.filter(x => x.assembly === assembly && x.class === cls) }; })
    .sort((x, y) => (n(y.items, "c") + n(y.items, "d")) - (n(x.items, "c") + n(x.items, "d")));
  let current = classes[0];
  function renderClasses() {
    $("classList").replaceChildren(...classes.map(c => {
      const b = el("button", c === current ? "on" : null);
      b.append(el("b", null, c.cls), el("span", null, `${c.items[0].os} · ${c.items.length} values · c ${n(c.items, "c")} · d ${n(c.items, "d")}`));
      b.onclick = () => { current = c; renderClasses(); };
      return b;
    }));
    const v = $("classView"), c = current;
    v.replaceChildren(el("h2", null, c.cls), el("p", null, `${c.assembly} (${c.items[0].os}): ${callbacksOf(c.items)} callbacks, ${c.items.length} native values — ${["a", "b", "c", "d"].map(k => `${k} ${n(c.items, k)}`).join(", ")}.`));
    const key = el("div", "key"); for (const k of ["a", "b", "c", "d"]) { const s = el("span"); s.append(chip(k), ` ${CLS[k].plain}`); key.append(s); }
    v.append(key);
    for (const cb of [...new Set(c.items.map(x => x.callback))]) {
      const these = c.items.filter(x => x.callback === cb), box = el("div", "cb"), t = el("table");
      box.append(el("h4", null, cb));
      for (const x of these) {
        const tr = el("tr"), who = el("td"); who.append(el("b", null, x.parameter), ` : ${x.type}`);
        const cl = el("td"); cl.append(chip(x.classification));
        const rec = el("td", null, (x.receivers ?? []).filter(r => r.classification === x.classification || x.classification === "d").map(r => r.name).join(", ") || x.receiver || "");
        tr.append(who, cl, rec, el("td", "uses", (x.uses ?? []).join("; ")));
        t.append(tr);
      }
      box.append(t, el("div", "where", `Where: ${[...new Set(these.map(x => x.fileLine))].join(" · ")}`));
      v.append(box);
    }
    v.scrollTop = 0;
  }
  renderClasses();

  // Counts: OS x classification.
  const table = el("table"), head = el("tr");
  head.append(el("th", null, "OS"), el("th", null, "callbacks"), ...["a", "b", "c", "d"].map(k => { const th = el("th"); th.append(chip(k)); th.title = CLS[k].plain; return th; }), el("th", null, "fine (a+b)"), el("th", null, "break it (c+d)"), el("th", null, "values"));
  table.append(head);
  const rowOf = (name, list, cls) => { const tr = el("tr", cls); tr.append(el("td", null, name), el("td", null, callbacksOf(list)), ...["a", "b", "c", "d"].map(k => el("td", null, n(list, k))), el("td", null, n(list, "a") + n(list, "b")), el("td", null, n(list, "c") + n(list, "d")), el("td", null, list.length)); return tr; };
  for (const os of oses) table.append(rowOf(os, items.filter(x => x.os === os)));
  table.append(rowOf("All", items, "total"));
  const key = el("div", "key"); for (const k of ["a", "b", "c", "d"]) { const s = el("span"); s.append(chip(k), ` ${CLS[k].plain}`); key.append(s); }
  $("counts").append(key, table, ...shownWarnings());

  show("problemsTab");
})();
