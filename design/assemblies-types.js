// assemblies-types.html: the proposed-bare architecture diagram with live type counts. Types come from the build's types
// file (default data/types.yaml, a copy of the CI types job's artifact, or ?source=), parsed by types-view.js; the subsystem of a type comes from its
// file in subsystem-map.json (tools/subsystem-map.py); the counting is assemblies-types-count.js, which
// tools/check-assemblies-types.mjs checks adds up. ?assembly=<name> opens that assembly's side panel.
(async function () {
  "use strict";

  const PARAMS = new URLSearchParams(location.search);
  const SOURCE = PARAMS.get("source") ?? "data/types.yaml";
  const { el, shortName } = TypesView;
  const { count, counts, inError, PROVISIONAL, SERVICE_LIKE_RULE, NO_CATEGORY, IN_ERROR, HIDDEN_WORK, DEBT } = AssembliesTypesCount;
  const $ = id => document.getElementById(id);

  const [data, map, defs] = await Promise.all([
    TypesView.load(SOURCE),
    fetch("subsystem-map.json", { cache: "no-store" }).then(r => r.json()),
    fetch("type-categories.json", { cache: "no-store" }).then(r => r.json()),
  ]);
  if (!data) { $("srcline").replaceChildren(el("em", null, `no types file at ${SOURCE}`)); return; }

  // The cards: In error first, the design site's categories (not its Debt flag; Enum approved, the others proposed), the
  // provisional ones (assemblies-types-count.js), the Debt mark, then No category. A type counts under every category of
  // its set, so the category cards add up to more than the types.
  const provisional = r => ({ name: r.name, colour: r.colour, status: "provisional", rule: r.rule });
  const own = PROVISIONAL.filter(r => !r.existing);
  const cats = [{ name: IN_ERROR, colour: "#ff4d4f", status: "error" }, { name: HIDDEN_WORK, colour: "#ff4d4f", status: "check" },
    ...defs.categories.filter(c => !c.flag).map(c => ({ name: c.name, colour: c.colour, status: c.settled ? "approved" : "proposed" })),
    provisional(own[0]), provisional(SERVICE_LIKE_RULE), ...own.slice(1).map(provisional),
    { name: DEBT, colour: "#b5523b", status: "mark" },
    { name: NO_CATEGORY, colour: "#8a8f98", status: null }];
  const LABEL = { approved: "approved", proposed: "proposed", provisional: "provisional", error: "a type in 2 or more categories", check: "provisional check, not a category", mark: "a mark, not a category" };
  const catDef = n => cats.find(c => c.name === n);
  const { assemblies } = count(data, map);

  // The diagram's boxes and tags. A box's name drops "Denice." for the CrossPlatform family; Rust boxes have no types.
  const fullName = n => n.startsWith("Denice.") || n.startsWith("denice-") ? n : "Denice." + n;
  const boxes = [...document.querySelectorAll("#stage .asm")].map(box => {
    const an = box.querySelector(":scope>.an"), name = fullName(an.textContent.trim());
    const rust = box.classList.contains("rust"), counts = assemblies.get(name) ?? null;
    const badge = el("span", "cnt"), um = el("span", "cnt um");
    an.append(badge, um);
    return { box, an, name, rust, counts, badge, um };
  });
  const tags = [...document.querySelectorAll("#stage .sx")].map(sx => {
    const owner = boxes.find(b => b.box === sx.closest(".asm")), label = sx.textContent.trim();
    const types = owner.counts?.tags.get(label) ?? [];
    const badge = el("span", "cnt");
    sx.append(badge);
    return { sx, owner, label, types, badge };
  });
  const missing = [...assemblies.keys()].filter(n => !boxes.some(b => b.name === n));

  let picked = null, selected = null;
  const ofCat = types => picked ? types.filter(counts(picked)) : types;

  function paint() {
    document.body.classList.toggle("picked", !!picked);
    if (picked) document.body.style.setProperty("--cat", catDef(picked).colour);
    for (const b of boxes) {
      if (b.rust || !b.counts) {
        b.badge.className = "cnt none"; b.badge.textContent = "no .NET types"; b.um.textContent = ""; continue;
      }
      const n = ofCat(b.counts.types).length, u = ofCat(b.counts.unmapped).length;
      b.badge.className = "cnt"; b.badge.textContent = n;
      b.um.textContent = u ? `${u} unmapped` : "";
      b.box.classList.toggle("zero", n === 0);
    }
    for (const t of tags) {
      if (t.owner.rust || !t.owner.counts) { t.badge.className = "cnt none"; t.badge.textContent = ""; continue; }
      const n = ofCat(t.types).length;
      t.badge.textContent = n;
      t.sx.classList.toggle("zero", n === 0);
    }
    for (const btn of $("cats").children) btn.setAttribute("aria-pressed", String(btn.dataset.cat === picked));
  }

  // The bar: one selector per category with its count over all types.
  for (const c of cats) {
    const btn = el("button"); btn.dataset.cat = c.name; btn.style.setProperty("--m", c.colour);
    const these = data.types.filter(counts(c.name)), extra = these.filter(t => t.provisional === c.name).length;
    const more = extra && (c.status === "approved" || c.status === "proposed") ? ` · ${extra} provisional` : "";
    btn.title = c.status === "provisional" ? `${c.name}: provisional: ${c.rule}` : c.status === "error" ? "Types whose category set has 2 or more categories"
      : c.status === "check" ? "Static classes (not Registration or PlatformServices, not in Denice.Composition) that call ServiceLookup or do file, network, process or thread I/O"
      : c.status === "mark" ? "Debt is a mark, not a category: no category in the types file, marked unregistered service work"
      : c.status ? `${c.name}: ${c.status} category${more}` : "Types no rule, decision or provisional rule gives a category";
    btn.append(el("b", null, these.length), el("span", null, c.name));
    if (c.status) btn.append(el("i", c.status === "approved" ? "ok" : null, LABEL[c.status] + more));
    if (c.status) btn.classList.add(c.status);
    btn.onclick = () => { picked = picked === c.name ? null : c.name; paint(); if (selected) show(selected); };
    $("cats").append(btn);
  }
  $("cats").after(el("span", "key", "dashed = proposed · dotted = provisional · a type counts under each category it has"));
  const unmappedAll = [...assemblies.values()].reduce((s, a) => s + a.unmapped.length, 0);
  $("srcline").append(`${data.types.length} types · ${unmappedAll} unmapped · ${SOURCE.replace(/^.*\//, "")}`);
  if (!data.complete) $("srcline").append(" · ", el("em", null, "types file incomplete"));
  if (missing.length) $("srcline").append(" · ", el("em", null, `no box for ${missing.join(", ")}`));

  // The side panel: counts per category of a box or tag; a count lists its types.
  function typeRow(t) {
    const d = el("div", "t" + (inError(t) ? " err" : ""));
    if (inError(t)) d.append(el("i", "errmark", "in error"));
    d.append(el("b", null, shortName(t)), el("span", "cats", ` — ${t.categories.join(", ") || NO_CATEGORY}${t.provisional ? " (provisional)" : ""}`),
      el("span", null, ` · ${t.kind} · ${t.at}`));
    if (t.hiddenWork) d.append(el("span", "hw", ` · hidden work: ${t.hiddenWork}`));
    d.title = t.type;
    return d;
  }
  function show(sel) {
    selected = sel;
    for (const x of document.querySelectorAll(".sel-on")) x.classList.remove("sel-on");
    (sel.tag ? sel.tag.sx : sel.box.an).classList.add("sel-on");
    const body = $("panelBody"), b = sel.tag ? sel.tag.owner : sel.box;
    body.replaceChildren();
    const list = el("div"); list.id = "list";
    const title = sel.tag ? sel.tag.label : b.name;
    body.append(el("h2", null, title), el("div", "sub2", sel.tag ? `subsystem tag in ${b.name}` : b.rust ? "Rust" : "assembly"));
    if (b.rust || !b.counts) { body.append(el("div", "note", "no .NET types")); $("panel").hidden = false; return; }
    const types = sel.tag ? sel.tag.types : b.counts.types;
    body.append(el("div", null, `${types.length} types`));
    const table = el("table");
    let on = null;
    const row = (label, colour, list_, cls) => {
      const tr = el("tr", cls), name = el("td"), n = el("td", "n"), btn = el("button", null, String(list_.length));
      if (colour) { const sw = el("span", "sw"); sw.style.setProperty("--m", colour); name.append(sw); }
      name.append(label);
      btn.disabled = !list_.length;
      btn.onclick = () => {
        if (on) on.classList.remove("on"); on = btn; btn.classList.add("on");
        list.replaceChildren(el("h3", null, `${title} · ${typeof label === "string" ? label : label.textContent}: ${list_.length}`), ...list_.map(typeRow));
      };
      n.append(btn); tr.append(name, n); table.append(tr);
      return btn;
    };
    const per = new Map(cats.map(c => [c.name, types.filter(counts(c.name))]));
    const buttons = new Map(cats.map(c => [c.name, row(c.name + (c.status === "approved" || c.status === "provisional" ? ` (${c.status})` : ""), c.colour, per.get(c.name))]));
    if (sel.tag) {
      row("Unmapped", null, [], "sep");
      body.append(table, el("div", "note", `Unmapped types have no tag; ${b.name} lists them (${b.counts.unmapped.length}).`));
    } else {
      row(el("span", "warn", "Unmapped (file not in the namespace map)"), null, b.counts.unmapped, "sep");
      row("No tag in the diagram (plumbing, or a subsystem not drawn here)", null, b.counts.noTag);
      body.append(table);
    }
    body.append(list);
    if (picked && per.get(picked).length) buttons.get(picked).click();
    $("panel").hidden = false;
  }
  for (const b of boxes) b.an.onclick = e => { e.stopPropagation(); show({ box: b }); };
  for (const t of tags) t.sx.onclick = e => { e.stopPropagation(); show({ tag: t }); };
  const close = () => { $("panel").hidden = true; selected = null; for (const x of document.querySelectorAll(".sel-on")) x.classList.remove("sel-on"); };
  $("close").onclick = close;
  document.addEventListener("keydown", e => { if (e.key === "Escape") close(); });

  paint();
  // ?assembly=<name> (borrowed-fields.html links here): opens that assembly's side panel.
  const opened = boxes.find(b => b.name === PARAMS.get("assembly"));
  if (opened) { show({ box: opened }); opened.an.scrollIntoView({ block: "center" }); }
})();
