// unfinished-features.html: features built but not working in production (data/unfinished-features.json), worst first,
// and the candidates dropped as working with the reason each was dropped. The left list holds the cases (OS, a "never
// told" badge where the data says Tim was not informed, the issue number); the right pane says what users lose, what
// was built, what is missing, the switch or stub and where, what deferred it and when, and what finishing needs.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el } = ReportPage;
  const data = await fetch("data/unfinished-features.json", { cache: "no-store" }).then(r => r.json());
  const cases = [...data.entries].sort((a, b) => a.rank - b.rank), dropped = data.dropped ?? [];
  const issueOf = c => (String(c.tracked ?? "").match(/#\d+/) ?? [null])[0];
  const notTold = cases.filter(c => c.timKnows === false);

  // Counts the file states, against the entries.
  const off = [];
  const check = (what, said, got) => { if (said != null && said !== got) off.push(`${what}: the file says ${said}, the entries hold ${got}`); };
  check("confirmed", data.counts?.confirmed, cases.length); check("Tim not told", data.counts?.confirmedTimNotTold, notTold.length);
  check("Tim knows", data.counts?.confirmedTimKnows, cases.filter(c => c.timKnows).length); check("dropped as working", data.counts?.droppedAsWorking, dropped.length);

  // The headline: problems first.
  $("headline").append(`${cases.length} features are built but do not work in production. `,
    notTold.length ? `Tim was never told about ${notTold.length === 1 ? "one of them" : notTold.length}: ${notTold.map(c => c.feature).join("; ")}.` : "Tim knows about all of them.",
    el("span", "src", `Checked ${data.checkedOn ?? ""} on ${data.source ?? ""}.`));
  if (off.length) $("headline").append(el("span", "warn", `Data does not match: ${off.join("; ")}`));

  // Tabs.
  const tabs = [...$("tabs").children];
  tabs[0].textContent = `Not working (${cases.length})`; tabs[1].textContent = `Dropped as working (${dropped.length})`;
  const show = t => { for (const b of tabs) { b.setAttribute("aria-selected", String(b.dataset.tab === t)); $(b.dataset.tab).hidden = b.dataset.tab !== t; } };
  for (const b of tabs) b.onclick = () => show(b.dataset.tab);

  // The switch or stub: "path:lines (what it says)" items separated by ";"; each shows its note, then its place.
  function switches(text) {
    return String(text ?? "").split(/;\s+/).filter(Boolean).map(item => {
      const m = item.match(/^(\S+(?:\s+and\s+:\S+)?)\s*(?:\((.*)\))?\s*$/s), box = el("div", "sw");
      if (m && /[/.:]/.test(m[1])) { if (m[2]) box.append(el("div", null, m[2])); box.append(el("div", "where", `Where: ${m[1]}`)); }
      else box.append(el("div", null, item));
      return box;
    });
  }

  let current = cases[0];
  function render() {
    $("caseList").replaceChildren(...cases.map(c => {
      const b = el("button", c === current ? "on" : null), badges = el("div", "badges");
      badges.append(el("span", "badge", (c.os ?? []).join(", ")));
      if (c.timKnows === false) badges.append(el("span", "badge told", "never told"));
      if (issueOf(c)) badges.append(el("span", "badge issue", issueOf(c)));
      b.append(el("b", null, `${c.rank}. ${c.feature}`), badges);
      b.onclick = () => { current = c; render(); };
      return b;
    }));
    const c = current, v = $("caseView");
    v.replaceChildren(el("h2", null, `${c.rank}. ${c.feature}`), el("p", null, `${(c.os ?? []).join(", ")} · ${c.timKnows === false ? "Tim was never told" : "Tim knows"} · ${c.tracked ?? "not tracked"}`));
    const section = (title, ...content) => { if (content.some(Boolean)) v.append(el("h3", null, title), ...content.filter(Boolean)); };
    const para = t => t ? el("p", null, t) : null;
    section("What users lose", para(c.userSees));
    section("What was built", para(c.built));
    section("What is missing", para(c.missing));
    section("The switch or stub, and where", ...switches(c.switch));
    section("What deferred it, and when", para(c.deferredBy));
    section("What finishing needs (and any decision for Tim)", para(c.finish));
    if (c.decision) section("Decision for Tim", para(c.decision));
    v.scrollTop = 0;
  }
  render();

  // Dropped candidates, each with the reason it was dropped as working.
  $("dropped").append(el("p", null, `${dropped.length} candidates were checked and dropped because they work as intended:`),
    ...dropped.map(d => { const box = el("div", "drop"); box.append(el("b", null, d.candidate), el("span", null, d.why)); return box; }));

  show("cases");
})();
