// The types browser, shared by assemblies.html (types grouped by assembly) and type-categories.html (grouped by category).
// It reads the build's one types file (eng/obj/types.yaml, which the types join writes): every type of production code
// with its category and facts, each assembly's out-of-date marks, and the report on the categories. Counts come first;
// a list opens when its count or group is clicked; a type's facts show when it is clicked.
(function () {
  "use strict";

  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  const label = n => n.replace(/^Denice\./, "");
  const NONE = { name: "No category", colour: "#8a8f98", meaning: "No built rule and no decision gives it a category yet." };

  // One YAML flow mapping or list as the types join writes it: plain values, double-quoted (JSON) strings, numbers.
  function flow(text) {
    let i = 0;
    const value = () => {
      while (text[i] === " ") i++;
      if (text[i] === "{" || text[i] === "[") {
        const map = text[i] === "{", close = map ? "}" : "]", out = map ? {} : [];
        i++;
        for (;;) {
          while (text[i] === " " || text[i] === ",") i++;
          if (text[i] === close) { i++; return out; }
          if (map) { const at = text.indexOf(": ", i), key = text.slice(i, at); i = at + 2; out[key] = value(); }
          else out.push(value());
        }
      }
      if (text[i] === '"') {
        const start = i++;
        while (text[i] !== '"') i += text[i] === "\\" ? 2 : 1;
        return JSON.parse(text.slice(start, ++i));
      }
      const start = i;
      while (i < text.length && !",]}".includes(text[i])) i++;
      const plain = text.slice(start, i).trim();
      return /^\d+$/.test(plain) ? Number(plain) : plain;
    };
    return value();
  }

  // The types file: complete, assemblies (name, facts none, outOfDate), types (one flow mapping each) and report.
  function parse(yaml) {
    const out = { complete: false, assemblies: [], types: [], report: { orphans: [], disagreements: [] } };
    let section = null, list = null;
    for (const line of yaml.split("\n")) {
      const top = line.match(/^(\w+):\s*(.*)$/);
      if (top) { section = top[1]; if (section === "complete") out.complete = top[2] === "true"; continue; }
      const item = line.match(/^\s*-\s*(\{.*\})\s*$/);
      if (section === "assemblies") {
        const n = line.match(/^\s*-\s*name:\s*(.+?)\s*$/), o = line.match(/^\s*outOfDate:\s*(\[.*\])\s*$/);
        if (n) out.assemblies.push({ name: n[1], outOfDate: [], none: false });
        else if (o) out.assemblies.at(-1).outOfDate = flow(o[1]);
        else if (/^\s*facts:\s*none\s*$/.test(line)) out.assemblies.at(-1).none = true;
      } else if (section === "types" && item) {
        out.types.push(flow(item[1]));
      } else if (section === "report") {
        const kv = line.match(/^ {2}(\w+):\s*(.*)$/);
        if (kv) { list = kv[2] === "" ? (out.report[kv[1]] = []) : null; if (kv[2] !== "") out.report[kv[1]] = kv[2] === "[]" ? [] : Number(kv[2]); }
        else if (item && list) list.push(flow(item[1]));
      }
    }
    return out;
  }

  // Fetches and parses the types file; null when there is none.
  async function load(url) {
    const r = await fetch(url, { cache: "no-store" });
    return r.ok ? parse(await r.text()) : null;
  }

  // What the file says is out of date for an assembly: in full, and short ("stale: linux, osx · never built: win").
  const staleText = a => (a.none ? "no facts: " : "") + a.outOfDate.join(" · ");
  const staleShort = a => {
    const by = new Map();
    for (const entry of a.outOfDate) {
      const [os, ...rest] = entry.split(" "), why = rest.join(" ").replace(/ \(.*$/, "");
      by.set(why, [...(by.get(why) ?? []), os]);
    }
    return (a.none ? "no facts · " : "") + [...by].map(([why, oses]) => `${why}: ${oses.join(", ")}`).join(" · ");
  };

  const MARKS = {
    "registered-by-contract": "Registered by contract",
    "registered-by-class": "Registered by class",
    "made-by-maker": "Made by a maker",
    "unregistered-service-work": "Unregistered service work",
  };

  // A type's name without its namespace (outer types kept, as "Outer+Inner").
  const shortName = t => t.namespace && t.namespace !== "-" && t.type.startsWith(t.namespace + ".") ? t.type.slice(t.namespace.length + 1) : t.type;

  // One type's facts, as the file holds them, into pane; a fact with nothing to say is left out. categories: the design
  // site's categories (names and colours).
  function renderFacts(pane, t, data, categories) {
    const c = categories.find(x => x.name === t.category) ?? NONE;
    const asm = data.assemblies.find(a => a.name === t.assembly);
    pane.style.setProperty("--m", c.colour); pane.replaceChildren();
    pane.append(el("h3", null, shortName(t)), el("div", "tv-small", `${t.type} · ${t.kind} · ${t.at}`));
    const dl = el("dl");
    const add = (name, ...content) => { if (!content.length) return; dl.append(el("dt", null, name)); const dd = el("dd"); dd.append(...content); dl.append(dd); };
    const lines = items => (items ?? []).map(x => el("div", null, x));
    const chips = o => Object.entries(o ?? {}).map(([k, v]) => { const s = el("span", "tv-chip", `${v} `); s.append(el("i", null, k)); return s; });
    const cat = el("span", "tv-chip tv-cat", c.name); cat.style.setProperty("--m", c.colour);
    add("Category", cat, ...(t.by ? [` by ${t.by}`] : []));
    add("Why", ...(t.why ? [el("div", null, t.why)] : []));
    add("Decision", ...(t.decision && t.decision !== t.category ? [el("div", null, `the decisions file says ${t.decision}`)] : []));
    add("Debt", ...(t.debt ? [el("div", null, t.debt)] : []));
    add("Assembly", el("div", null, label(t.assembly)), ...(asm && (asm.outOfDate.length || asm.none) ? [el("em", "tv-ood", staleText(asm))] : []));
    add("Namespace", el("div", null, t.namespace));
    add("Derives from", ...lines(t.derives));
    add("Implements", ...lines(t.implements));
    add("Attributes", ...lines(t.attributes));
    add("Native", ...lines(t.native));
    add("Mark", ...(t.mark ? [el("div", null, MARKS[t.mark])] : []));
    add("Made", ...lines(t.made));
    add("Reached by", ...lines(t.under));
    add("Get<> by class", ...(t.getsByClass ? [`${t.getsByClass} sites`] : []));
    add("Fields", ...chips(t.fields));
    add("Holds", ...lines(t.holds));
    add("Base", ...(t.base ? [el("div", null, `${t.base} (${t.baseFields} fields)`)] : []));
    add("Static mutable", ...lines(t.staticMutable));
    add("Lookups", ...(t.lookups ? [`${t.lookups} ServiceLookup.Get/All sites`] : []));
    add("new outside Register", ...lines(t.newAt));
    add("I/O and native", ...chips(t.io));
    pane.append(dl);
  }

  // Mounts the browser in root. options: data (parsed file), categories ([{name, colour, meaning, flag}] from the design
  // site's type-categories.json), groupBy ("assembly" or "category"), extra (more tile rows: [{title, tiles: [{n, text,
  // title, colour, types}]}]), first (the group shown first).
  function mount(root, options) {
    const { data, groupBy } = options;
    const cats = [...options.categories.filter(c => !c.flag), NONE];
    const flags = options.categories.filter(c => c.flag);
    const catOf = t => cats.find(c => c.name === t.category) ?? NONE;
    const asmOf = name => data.assemblies.find(a => a.name === name);
    const byName = new Map(data.types.map(t => [t.type, t]));
    const other = groupBy === "assembly" ? "category" : "assembly";
    const keyOf = (t, by) => by === "assembly" ? t.assembly : catOf(t).name;
    const state = { tile: null, type: null };

    root.replaceChildren();
    root.classList.add("tv");
    const stale = data.assemblies.filter(a => a.outOfDate.length || a.none);
    const band = el("div", "tv-band", "Types ");
    band.append(el("span", null, `${data.types.length} in ${data.assemblies.length} production assemblies · `),
      stale.length ? el("em", "tv-ood", `${stale.length} ${stale.length === 1 ? "assembly" : "assemblies"} out of date`) : el("span", null, "all up to date"));
    const top = el("div", "tv-top");
    const body = el("div", "tv-body");
    const groupsPane = el("div", "tv-pane"), listPane = el("div", "tv-pane"), factsPane = el("div", "tv-pane tv-facts");
    const listHead = el("div", "tv-h"), list = el("div", "tv-scroll"), groups = el("div", "tv-scroll");
    groupsPane.append(el("div", "tv-h", groupBy === "assembly" ? "Assemblies" : "Categories"), groups);
    listPane.append(listHead, list);
    body.append(groupsPane, listPane, factsPane);
    root.append(band, top, body);

    const tile = (n, text, title, colour, onclick) => {
      const t = el("button", "tv-tile"); t.title = title ?? text; t.style.setProperty("--m", colour ?? "var(--dn-divider)");
      t.append(el("b", null, n), el("span", null, text));
      t.onclick = () => onclick(t);
      return t;
    };
    const row = (title, tiles) => { const r = el("div", "tv-row"), all = el("div", "tv-tiles"); all.append(...tiles); r.append(el("div", "tv-rowh", title), all); top.append(r); };

    // The report: what the categories leave to do.
    const r = data.report;
    row("Categories", [
      tile(r.byRule ?? 0, "by a built rule", "Categorized by a built rule (Enum, Resource)", "var(--dn-secure)", t => showTypes(t, "Categorized by a built rule", data.types.filter(x => x.by === "rule"))),
      tile(r.byDecision ?? 0, "by a decision", "Categorized by an entry of the temporary decisions file", "var(--dn-accent)", t => showTypes(t, "Categorized by a decision", data.types.filter(x => x.by === "decision"))),
      tile(r.decisions ?? 0, "decisions: outstanding work", "Entries of eng/type-decisions.yaml: each is to become a built rule", "rgb(var(--dn-warn-rgb))", t => showDecided(t)),
      tile(r.decisionsARuleMakes ?? 0, "decisions a rule now makes", "Decisions a built rule makes the same way", "var(--dn-secure)", t => showTypes(t, "Decisions a built rule now makes the same way", data.types.filter(x => x.by === "rule" && x.decision === x.category))),
      tile(r.orphans.length, "decisions whose type is gone", "Decisions whose type no longer exists, with the likely new type", "#e5484d", t => showOrphans(t)),
      tile(r.disagreements.length, "rule and decision disagree", "Types where a built rule and a decision give different categories", "#e5484d", t => showDisagreements(t)),
    ]);
    row("Each category", [...cats, ...flags].map(c => {
      const these = c.flag ? data.types.filter(t => t.debt) : data.types.filter(t => catOf(t) === c);
      return tile(these.length, c.name, c.meaning, c.colour, t => showTypes(t, c.name, these));
    }));
    for (const extra of options.extra ?? []) row(extra.title, extra.tiles.map(x => tile(x.n, x.text, x.title, x.colour, t => showTypes(t, x.title ?? x.text, x.types))));

    // The groups: each with its count, a bar of the other dimension, and (assemblies) its out-of-date marks.
    const keys = groupBy === "assembly" ? data.assemblies.map(a => a.name) : cats.map(c => c.name);
    const max = Math.max(1, ...keys.map(k => data.types.filter(t => keyOf(t, groupBy) === k).length));
    for (const key of keys) {
      const these = data.types.filter(t => keyOf(t, groupBy) === key);
      if (!these.length && groupBy === "category") continue;
      const g = el("button", "tv-group"); g.title = key; g.dataset.key = key;
      const name = el("span", "tv-gname", groupBy === "assembly" ? label(key) : key);
      if (groupBy === "category") name.style.setProperty("--m", cats.find(c => c.name === key).colour);
      g.append(name, el("span", "tv-n", these.length));
      const bar = el("span", "tv-bar"); bar.style.width = `${Math.max(8, 56 * these.length / max)}px`;
      if (groupBy === "assembly") {
        for (const c of cats) { const n = these.filter(t => catOf(t) === c).length; if (n) { const i = el("i"); i.style.flex = n; i.style.background = c.colour; bar.append(i); } }
      } else {
        for (const [by, colour] of [["rule", "var(--dn-secure)"], ["decision", "var(--dn-accent)"]]) { const n = these.filter(t => t.by === by).length; if (n) { const i = el("i"); i.style.flex = n; i.style.background = colour; bar.append(i); } }
      }
      g.append(bar);
      const a = groupBy === "assembly" ? asmOf(key) : null;
      if (a && (a.outOfDate.length || a.none)) { g.append(el("span", "tv-ood", staleShort(a))); g.title += ` · out of date: ${staleText(a)}`; }
      g.onclick = () => showTypes(g, `${groupBy === "assembly" ? label(key) : key}`, these, a && (a.outOfDate.length || a.none) ? staleText(a) : "");
      groups.append(g);
    }

    function select(t) {
      root.querySelectorAll(".tv-top .sel, .tv-group.sel").forEach(e => e.classList.remove("sel"));
      t.classList.add("sel"); state.tile = t; list.replaceChildren();
    }
    function head(title, n, ood) {
      listHead.replaceChildren(`${title} `, el("span", null, n));
      if (ood) listHead.append(" · ", el("em", "tv-ood", `out of date: ${ood}`));
    }
    const typeButton = (t, text) => {
      const b = el("button", "tv-type"); b.title = t.type; b.dataset.type = t.type;
      b.style.setProperty("--m", catOf(t).colour);
      b.append(el("span", null, text ?? shortName(t)));
      if (t.kind !== "sealed") b.append(el("small", null, t.kind));
      if (t.debt) b.append(el("small", "tv-debt", "debt"));
      b.onclick = () => facts(t, b);
      return b;
    };

    // A list of types, in closed groups of the other dimension with their counts; a group opens on click. One group
    // opens at once.
    function showTypes(t, title, types, ood) {
      select(t); head(title, types.length, ood);
      const sub = [...new Set(types.map(x => keyOf(x, other)))].sort((a, b) => other === "category" ? cats.findIndex(c => c.name === a) - cats.findIndex(c => c.name === b) : a.localeCompare(b));
      for (const key of sub) {
        const these = types.filter(x => keyOf(x, other) === key).sort((a, b) => shortName(a).localeCompare(shortName(b)));
        const d = el("details", "tv-sub"); d.open = sub.length === 1;
        const s = el("summary"); s.style.setProperty("--m", other === "category" ? cats.find(c => c.name === key).colour : "var(--dn-secondary)");
        s.append(el("span", null, other === "assembly" ? label(key) : key), el("span", "tv-n", these.length));
        const cols = el("div", "tv-cols"); cols.append(...these.map(x => typeButton(x)));
        d.append(s, cols); list.append(d);
      }
      keep();
    }

    // The decisions file's entries: the types they categorize, then the ones whose type is gone.
    function showDecided(t) {
      showTypes(t, "Decisions: outstanding work", data.types.filter(x => x.by === "decision" || x.decision));
      head("Decisions: outstanding work", r.decisions);
      if (r.orphans.length) {
        const d = el("details", "tv-sub"), s = el("summary"); s.style.setProperty("--m", "#e5484d");
        s.append(el("span", null, "Whose type is gone"), el("span", "tv-n", r.orphans.length));
        d.append(s, ...r.orphans.map(orphan)); list.append(d);
      }
    }

    // A decision whose type is gone: its type, category and commit, and the likely new type.
    function orphan(o) {
      const row = el("div", "tv-item"); row.style.setProperty("--m", (cats.find(c => c.name === o.category) ?? NONE).colour);
      row.append(el("div", "tv-gone", o.type), el("div", "tv-small", `${o.category} · decided at ${o.commit}`));
      const likely = el("div", "tv-small");
      if (o.likely?.length) { likely.append("likely now: "); o.likely.forEach(n => byName.has(n) ? likely.append(typeButton(byName.get(n), n)) : likely.append(n)); }
      else likely.append(o.note ?? "no likely type found");
      row.append(likely);
      return row;
    }

    function showOrphans(t) {
      select(t); head("Decisions whose type is gone", r.orphans.length);
      list.append(...r.orphans.map(orphan));
    }

    function showDisagreements(t) {
      select(t); head("Rule and decision disagree", r.disagreements.length);
      for (const x of r.disagreements) {
        const row = el("div", "tv-item"); row.style.setProperty("--m", "#e5484d");
        const type = byName.get(x.type);
        row.append(type ? typeButton(type, x.type) : el("div", null, x.type));
        row.append(el("div", "tv-small", `rule: ${x.rule} · ${x.ruleWhy ?? ""}`), el("div", "tv-small", `decision: ${x.decision} · ${x.decisionWhy ?? ""}`));
        list.append(row);
      }
    }

    // Keeps the type shown when it is in the new list.
    function keep() {
      const b = state.type && [...list.querySelectorAll(".tv-type")].find(x => x.dataset.type === state.type.type);
      if (b) { const d = b.closest("details"); if (d) d.open = true; b.classList.add("sel"); }
    }

    // One type's facts, as the file holds them; a fact with nothing to say is left out.
    function facts(t, button) {
      state.type = t;
      root.querySelectorAll(".tv-type.sel").forEach(e => e.classList.remove("sel"));
      button?.classList.add("sel");
      renderFacts(factsPane, t, data, options.categories);
    }

    const first = [...groups.children].find(g => g.dataset.key === options.first) ?? groups.firstChild;
    first?.click();
    // Shows the type of the first group with the most facts.
    const richest = [...list.querySelectorAll(".tv-type")].sort((a, b) => Object.keys(byName.get(b.dataset.type)).length - Object.keys(byName.get(a.dataset.type)).length)[0];
    if (richest) { richest.closest("details").open = true; richest.click(); }
  }

  window.TypesView = { load, mount, parse, label, shortName, renderFacts, staleText, el, NONE, MARKS };
})();
