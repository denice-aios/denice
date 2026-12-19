// linux-speech-options.html: a briefing on where Linux page speech gets its voices (data/linux-speech-options.json).
// The question and the recommendation first; then the options in a comparison table (a row opens its full detail on the
// right) with the reason the system's speech service cannot be used; then tabs for the background, the work if the
// recommendation is chosen, and what is not confirmed.
(async function () {
  "use strict";

  const $ = id => document.getElementById(id);
  const { el } = ReportPage;
  const data = await fetch("data/linux-speech-options.json", { cache: "no-store" }).then(r => r.json());
  const options = data.options ?? [];
  const letterOf = o => (String(o.name).match(/^([A-Z])\./) ?? [null, ""])[1];
  const titleOf = o => String(o.name).replace(/^[A-Z]\.\s*/, "");
  // The first phrase of a long value, for the table; the detail shows it in full.
  const phrase = t => { const s = String(t ?? ""); const m = s.match(/^.*?(?=[.;(](\s|$)|\s\()/); return (m && m[0].length >= 2 ? m[0] : s).trim(); };
  const para = t => t ? el("p", null, t) : null;
  const list = items => { const ul = el("ul"); for (const i of items ?? []) ul.append(el("li", null, i)); return ul; };
  const rec = data.recommendation ?? {};
  const recLetter = (String(rec.choice ?? "").match(/^([A-Z])\b/) ?? [null, ""])[1];

  // The banner: the question, then the recommendation; the main reason and trade-offs behind a click.
  $("banner").querySelector("summary").append(el("span", "q", data.question ?? ""), el("b", null, "Recommendation: "), rec.choice ?? "", el("span", "more", "more"));
  $("bannerMore").append(para(rec.mainReason), ...(rec.tradeOffs?.length ? [el("p", null, "Trade-offs:"), list(rec.tradeOffs)] : []));
  $("banner").addEventListener("toggle", () => { $("banner").querySelector(".more").textContent = $("banner").open ? "less" : "more"; });

  // The comparison table.
  const COLS = [["Viable", o => o.viable], ["Licence", o => phrase(o.licence)], ["Size", o => phrase(o.size)], ["Quality", o => phrase(o.quality)],
    ["Word events", o => phrase(o.wordEvents)], ["User install", o => phrase(o.userInstall)], ["Maintenance", o => phrase(o.maintenance)]];
  let current = options.find(o => letterOf(o) === recLetter) ?? options[0];
  const head = el("tr"); head.append(el("th", null, "Option"), ...COLS.map(([h]) => el("th", null, h)));
  $("compare").append(head);
  const rows = options.map(o => {
    const tr = el("tr", "opt" + (letterOf(o) === recLetter ? " rec" : "")), name = el("td", "name", `${letterOf(o)}. ${phrase(titleOf(o))}`);
    if (letterOf(o) === recLetter) name.append(el("span", "recTag", "Recommended"));
    tr.append(name, ...COLS.map(([h, get]) => h === "Viable" ? el("td", o.viable ? "yes" : "no", o.viable ? "yes" : "no") : el("td", null, get(o))));
    tr.onclick = () => { current = o; draw(); };
    $("compare").append(tr);
    return [o, tr];
  });

  // The reason the system's speech service cannot be used: option A's own reason.
  const system = options.find(o => letterOf(o) === "A");
  if (system) $("systemWhy").append(el("b", null, "Why the system's speech service can't be used"), system.why);
  else $("systemWhy").hidden = true;

  function draw() {
    for (const [o, tr] of rows) tr.classList.toggle("on", o === current);
    const o = current, v = $("detail"), dl = el("dl");
    const add = (k, val) => { if (val == null || val === "") return; const dd = el("dd"); if (/^https?:\/\//.test(val)) { const a = el("a", null, val); a.href = val.split(" ")[0]; a.target = "_blank"; a.rel = "noopener"; dd.append(a); } else dd.append(String(val)); dl.append(el("dt", null, k), dd); };
    v.replaceChildren(el("h2", null, o.name), el("p", "verdict", o.viable ? "Viable" : "Not viable"));
    if (o.why) v.append(el("p", null, o.why));
    add("Source", o.source); add("Licence", o.licence); add("Licence risk", o.licenceRisk); add("Size", o.size); add("Quality", o.quality);
    add("Word events", o.wordEvents); add("Latency", o.latency); add("User install", o.userInstall); add("Maintenance", o.maintenance);
    v.append(el("h3", null, "In full"), dl);
    v.querySelector(".verdict").style.color = o.viable ? "#3fb950" : "#ff4d4f";
    v.scrollTop = 0;
  }
  draw();

  // Background.
  const bg = data.background ?? {}, LABELS = { issue: "The issue", whatExists: "What already exists", otherPlatforms: "On the other platforms", chromiumOnLinux: "What Chromium does on Linux" };
  for (const [k, val] of Object.entries(bg)) $("background").append(el("h3", null, LABELS[k] ?? k), Array.isArray(val) ? list(val) : para(String(val)));

  // Work if chosen.
  const cost = data.cost ?? {}, WORK = { newFiles: "New files", changedFiles: "Changed files", packaging: "Packaging", ciProof: "CI proof", sizeAdded: "Size added" };
  $("work").append(para(`The work if ${rec.choice ? `"${phrase(rec.choice)}"` : "the recommendation"} is chosen:`));
  for (const [k, val] of Object.entries(cost)) $("work").append(el("h3", null, WORK[k] ?? k), Array.isArray(val) ? list(val) : para(String(val)));

  // Not confirmed.
  const un = data.unconfirmed ?? [];
  $("unconfirmed").append(para(`${un.length} things this briefing could not confirm:`), (() => { const ol = el("ol"); for (const u of un) ol.append(el("li", null, u)); return ol; })());

  const tabs = [...$("tabs").children];
  tabs[3].textContent = `Not confirmed (${un.length})`;
  const show = t => { for (const b of tabs) { b.setAttribute("aria-selected", String(b.dataset.tab === t)); $(b.dataset.tab).hidden = b.dataset.tab !== t; } };
  for (const b of tabs) b.onclick = () => show(b.dataset.tab);
  show("options");
})();
