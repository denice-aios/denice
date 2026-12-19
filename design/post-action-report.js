// post-action-report.html: an independent reviewer's report on one agent's finished work.
// ?run=<id> shows data/post-action/<id>.json: a verdict banner, the seven checks in their fixed order on the left (status
// colour and finding count), the selected check's findings on the right, and Tim's decisions (options, the
// recommendation, a note) under check 7. Answers stay in this browser (localStorage) and "Export my answers" downloads
// them. Without ?run the page lists every report in data/post-action/, newest first, with its verdict.
// Report shape: { id, agent, work, verdict: clean|problems, checks: [{ order, name, status: problem|clean|unverifiable,
// findings: [{ what, where, evidence, fix }] }], decisions: [{ question, background, options, recommendation }] }.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el } = ReportPage;
  const DIR = "data/post-action/";
  const CHECKS = ["Works in production end to end", "Did what was asked, all of it, and only that", "Rule breaks", "Claims checked", "CI", "Leftovers and side effects", "What Tim must decide"];
  const STATUS = { problem: { colour: "#ff4d4f", say: "problems" }, unverifiable: { colour: "#e6b450", say: "could not be checked" }, clean: { colour: "#3fb950", say: "clean" }, missing: { colour: "#8a8f98", say: "not in the report" } };
  const VERDICT = { clean: { colour: "#3fb950", say: "Clean" }, problems: { colour: "#ff4d4f", say: "Problems" } };
  const localTime = d => d ? d.toLocaleString([], { dateStyle: "medium", timeStyle: "short", hour12: true }) : "";
  const run = new URLSearchParams(location.search).get("run");

  if (!run) return showIndex();

  const res = await fetch(`${DIR}${encodeURIComponent(run)}.json`, { cache: "no-store" });
  if (!res.ok) { $("about").textContent = `No report named ${run}.`; return; }
  const report = await res.json();
  const when = res.headers.get("Last-Modified") ? new Date(res.headers.get("Last-Modified")) : null;
  document.title = `Denice: post-action report ${report.id}`;
  $("title").textContent = `Post-action report: ${report.agent ?? report.id}`;
  $("about").textContent = `${report.id}${when ? " · " + localTime(when) : ""}`;

  // The banner.
  const v = VERDICT[report.verdict] ?? { colour: "#8a8f98", say: report.verdict };
  $("banner").style.setProperty("--m", v.colour);
  $("banner").append(el("b", null, v.say), report.work ?? "", " ", el("span", null, report.agent ? `(${report.agent})` : ""));
  $("banner").hidden = false;

  // The seven checks, in their fixed order; one the report lacks shows as not in the report.
  const checks = CHECKS.map((name, i) => {
    const c = (report.checks ?? []).find(x => x.order === i + 1);
    return c ? { ...c, name: c.name || name, findings: c.findings ?? [] } : { order: i + 1, name, status: "missing", findings: [] };
  });
  const decisions = report.decisions ?? [];

  // Answers to the decisions: { index: { answer: "agree" | "change", marking: option, note } }.
  const KEY = `denice.post-action.${report.id}.answers`;
  const answers = JSON.parse(localStorage.getItem(KEY) ?? "{}");
  const save = () => { localStorage.setItem(KEY, JSON.stringify(answers)); renderList(); };
  const optionsOf = d => (d.options ?? []).map(o => typeof o === "string" ? { label: o } : { label: o.label ?? o.name ?? String(o), says: o.says ?? o.effect ?? o.description });
  const isRecommended = (d, o, i) => d.recommendation != null && (d.recommendation === o.label || d.recommendation === i
    || (typeof d.recommendation === "object" && (d.recommendation.option === o.label || d.recommendation.label === o.label))
    || (typeof d.recommendation === "string" && d.recommendation.startsWith(o.label)));
  const reasonOf = d => typeof d.recommendation === "object" ? d.recommendation.reason ?? d.recommendation.why : null;

  let current = checks.find(c => c.status === "problem") ?? checks[0];
  function renderList() {
    $("checks").replaceChildren(...checks.map(c => {
      const s = STATUS[c.status] ?? STATUS.missing, b = el("button", c === current ? "on" : null);
      b.style.setProperty("--m", s.colour);
      const extra = c.order === 7 && decisions.length ? ` · ${decisions.filter((_, i) => answers[i]).length} of ${decisions.length} decided` : "";
      b.append(el("b", null, `${c.order}. ${c.name}`), el("span", "st", `${s.say} · ${c.findings.length} ${c.findings.length === 1 ? "finding" : "findings"}${extra}`));
      b.onclick = () => { current = c; renderList(); renderView(); };
      return b;
    }));
  }

  function finding(f, colour) {
    const box = el("div", "finding"); box.style.setProperty("--m", colour);
    box.append(el("p", null, f.what ?? ""));
    if (f.evidence) { const p = el("p"); p.append(el("span", "lbl", "Evidence: "), f.evidence); box.append(p); }
    if (f.fix) { const p = el("p"); p.append(el("span", "lbl", "Fix: "), f.fix); box.append(p); }
    if (f.where) box.append(el("div", "where", `Where: ${Array.isArray(f.where) ? f.where.join(" · ") : f.where}`));
    return box;
  }

  function decision(d, i) {
    const box = el("div", "decision"), a = answers[i];
    box.append(el("h4", null, d.question ?? `Decision ${i + 1}`));
    if (d.background) box.append(el("p", null, d.background));
    const opts = el("div", "options");
    optionsOf(d).forEach((o, k) => {
      const rec = isRecommended(d, o, k), b = el("button", a?.marking === o.label ? "on" : null);
      b.append(el("b", null, o.label)); if (rec) b.append(el("span", "rec", "Recommended")); if (o.says) b.append(el("span", null, o.says));
      b.onclick = () => {
        if (answers[i]?.marking === o.label) delete answers[i];
        else answers[i] = { answer: rec ? "agree" : "change", marking: o.label, note: answers[i]?.note ?? "" };
        save(); renderView();
      };
      opts.append(b);
    });
    box.append(opts);
    const why = reasonOf(d) ?? (typeof d.recommendation === "string" && !optionsOf(d).some(o => o.label === d.recommendation) ? d.recommendation : null);
    if (why) box.append(el("div", "why", `Recommendation: ${why}`));
    const note = el("textarea"); note.placeholder = "your note (saved with your choice)"; note.value = a?.note ?? "";
    note.oninput = () => { if (!answers[i]) answers[i] = { answer: "change", marking: "", note: "" }; answers[i].note = note.value; save(); };
    box.append(note);
    return box;
  }

  function renderView() {
    const c = current, s = STATUS[c.status] ?? STATUS.missing, view = $("view");
    view.replaceChildren(el("h2", null, `${c.order}. ${c.name}`), el("p", null, `Status: ${s.say}.`));
    if (c.findings.length) view.append(...c.findings.map(f => finding(f, s.colour)));
    else if (!(c.order === 7 && decisions.length)) view.append(el("p", "none", "No findings."));
    if (c.order === 7 && decisions.length) view.append(el("h3", null, "Decisions"), ...decisions.map(decision));
    view.scrollTop = 0;
  }

  $("export").hidden = !decisions.length;
  $("export").onclick = () => {
    const out = { exported: new Date().toISOString(), report: report.id, work: report.work,
      answers: decisions.map((d, i) => answers[i] ? { question: d.question, ...answers[i] } : null).filter(Boolean) };
    const a = el("a"); a.href = URL.createObjectURL(new Blob([JSON.stringify(out, null, 1)], { type: "application/json" }));
    a.download = `post-action-${report.id}-answers.json`; a.click(); URL.revokeObjectURL(a.href);
  };

  $("report").hidden = false;
  renderList(); renderView();

  // The list of reports: the files the folder listing names, newest first by file time.
  async function showIndex() {
    const listing = await fetch(DIR, { cache: "no-store" }).then(r => r.ok ? r.text() : "");
    const files = [...new DOMParser().parseFromString(listing, "text/html").querySelectorAll("a")].map(a => a.getAttribute("href")).filter(h => /\.json$/.test(h ?? ""));
    const reports = (await Promise.all(files.map(async f => {
      const r = await fetch(DIR + f, { cache: "no-store" }); if (!r.ok) return null;
      const j = await r.json().catch(() => null); if (!j) return null;
      return { ...j, id: j.id ?? f.replace(/\.json$/, ""), when: r.headers.get("Last-Modified") ? new Date(r.headers.get("Last-Modified")) : null };
    }))).filter(Boolean).sort((x, y) => (y.when ?? 0) - (x.when ?? 0));
    $("about").textContent = `${reports.length} ${reports.length === 1 ? "report" : "reports"}, newest first`;
    const t = el("table"), head = el("tr"); head.append(...["Verdict", "Work", "Agent", "When", "Report"].map(h => el("th", null, h))); t.append(head);
    for (const r of reports) {
      const tr = el("tr"), vd = VERDICT[r.verdict] ?? { colour: "#8a8f98", say: r.verdict ?? "" }, vt = el("td", "verdict", vd.say), link = el("a", null, r.id);
      vt.style.setProperty("--m", vd.colour); link.href = `post-action-report.html?run=${encodeURIComponent(r.id)}`;
      const lt = el("td"); lt.append(link);
      tr.append(vt, el("td", null, r.work ?? ""), el("td", null, r.agent ?? ""), el("td", null, localTime(r.when)), lt);
      t.append(tr);
    }
    $("index").append(reports.length ? t : el("p", null, "No reports yet."));
    $("index").hidden = false;
  }
})();
