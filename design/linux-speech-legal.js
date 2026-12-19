// linux-speech-legal.html: research on the legal side of the Linux speech helper (data/linux-speech-legal.json), to
// inform counsel; not legal advice. The verdict first (with the summary behind it), then four tabs: Risks (by
// severity), Recommendations (in order), Questions answered, and For counsel.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el } = ReportPage;
  const data = await fetch("data/linux-speech-legal.json", { cache: "no-store" }).then(r => r.json());

  const SEVERITY = { high: { colour: "#ff4d4f", rank: 0 }, medium: { colour: "#e6b450", rank: 1 }, low: { colour: "#3fb950", rank: 2 } };
  const sev = s => SEVERITY[String(s).toLowerCase()] ?? { colour: "#8a8f98", rank: 3 };
  const firstSentence = t => (String(t ?? "").match(/^.*?[.!?](?=\s|$)/) ?? [t])[0];
  const para = t => t ? el("p", null, t) : null;

  document.title = `Denice: ${data.title}`;
  $("title").textContent = data.title;
  if (data.notLegalAdvice === false) $("notAdvice").textContent = "Research to inform counsel";

  // The verdict: its first sentence always shown; the rest, the summary and the scope behind a click.
  const go = /^go ahead/i.test(data.verdict ?? "") ? "#3fb950" : /^(do not|stop|no)\b/i.test(data.verdict ?? "") ? "#ff4d4f" : "#e6b450";
  $("banner").style.setProperty("--m", go);
  const head = firstSentence(data.verdict);
  $("banner").querySelector("summary").append(el("b", null, "Verdict: "), head, el("span", "more", "more"));
  $("bannerMore").append(para(String(data.verdict ?? "").slice(head.length).trim()), el("h3", null, "Summary"), para(data.summary), el("h3", null, "Scope"), para(data.scope));
  for (const h of $("bannerMore").querySelectorAll("h3")) Object.assign(h.style, { fontSize: "15px", margin: "8px 0 2px", color: "var(--dn-muted)" });
  $("banner").addEventListener("toggle", () => { $("banner").querySelector(".more").textContent = $("banner").open ? "less" : "more"; });

  const sources = list => {
    if (!list?.length) return null;
    const ul = el("ul", "sources");
    for (const s of list) { const li = el("li"); if (/^https?:\/\//.test(s)) { const a = el("a", null, s); a.href = s; a.target = "_blank"; a.rel = "noopener"; li.append(a); } else li.append(s); ul.append(li); }
    return ul;
  };

  // A two-pane tab: items on the left, the selected one on the right.
  function twoPane(id, items, label, colour, render) {
    const list = $(id).querySelector(".pane-list"), view = $(id).querySelector(".pane-view");
    let current = items[0];
    const draw = () => {
      list.replaceChildren(...items.map(it => {
        const b = el("button", it === current ? "on" : null); b.style.setProperty("--m", colour(it));
        b.append(...label(it)); b.onclick = () => { current = it; draw(); };
        return b;
      }));
      view.replaceChildren(...render(current).filter(Boolean)); view.scrollTop = 0;
    };
    draw();
  }
  const section = (title, ...content) => content.some(Boolean) ? [el("h3", null, title), ...content] : [];

  const risks = [...(data.risks ?? [])].sort((a, b) => sev(a.severity).rank - sev(b.severity).rank);
  twoPane("risks", risks, r => [el("b", null, firstSentence(r.risk)), el("span", null, `${r.severity} severity`)], r => sev(r.severity).colour, r => {
    const s = el("span", "sev", `${r.severity} severity`); s.style.setProperty("--m", sev(r.severity).colour);
    return [s, el("h2", null, r.risk), ...section("Why", para(r.why)), ...section("Mitigation", para(r.mitigation)), ...section("Sources", sources(r.sources))];
  });

  const recs = [...(data.recommendations ?? [])].sort((a, b) => a.order - b.order);
  twoPane("recs", recs, r => [el("b", null, `${r.order}. ${firstSentence(r.change)}`), el("span", null, `Effort: ${r.effort ?? "not given"}`)], () => "#4a90c2",
    r => [el("h2", null, `${r.order}. ${r.change}`), ...section("Why", para(r.why)), ...section("Effort", para(r.effort))]);

  const qs = data.questions ?? [];
  twoPane("questions", qs, q => [el("b", null, q.question), el("span", null, `Confidence: ${firstSentence(q.confidence)}`)], () => "#9a7fc4",
    q => [el("h2", null, q.question), ...section("Answer", para(q.answer)), ...section("Confidence", para(q.confidence)), ...section("Sources", sources(q.sources))]);

  const ol = el("ol"); for (const q of data.questionsForCounsel ?? []) ol.append(el("li", null, q));
  const ul = el("ul"); for (const f of data.codeFindings ?? []) ul.append(el("li", null, f));
  $("counsel").append(el("h3", null, `Questions for counsel (${(data.questionsForCounsel ?? []).length})`), ol);
  if ((data.codeFindings ?? []).length) $("counsel").append(el("h3", null, "What the code shows"), ul);
  if (data.sourcesNote) $("counsel").append(el("h3", null, "About the sources"), para(data.sourcesNote));
  if (data.researched) $("counsel").append(para(`Researched ${data.researched}.`));

  const tabs = [...$("tabs").children];
  const show = t => { for (const b of tabs) { b.setAttribute("aria-selected", String(b.dataset.tab === t)); $(b.dataset.tab).hidden = b.dataset.tab !== t; } };
  for (const b of tabs) b.onclick = () => show(b.dataset.tab);
  show("risks");
})();
