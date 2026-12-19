// Small helpers shared by the report pages (borrowed-fields.html, native-confinement.html).
(function () {
  "use strict";
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  // A type's or class's name without its namespace; an assembly's name without "Denice.".
  const short = n => n.replace(/^.*\./, "");
  const label = a => a.replace(/^Denice\./, "");
  // Link to assemblies-types.html opened on an assembly's side panel.
  const assemblyLink = (text, assembly, title) => {
    const a = el("a", null, text); a.href = `assemblies-types.html?assembly=${encodeURIComponent(assembly)}`;
    a.title = title ?? `open ${assembly} in Types by category`; return a;
  };
  // Lets the scrolling list (#list) fill the rest of the window.
  function fitList() {
    const fit = () => document.documentElement.style.setProperty("--list-h", `${Math.max(240, innerHeight - document.getElementById("list").getBoundingClientRect().top - 10)}px`);
    fit(); addEventListener("resize", fit);
  }
  // Plain text: file references move out of a sentence into a separate "where" list.
  const FILE = /[\w.\/-]+\.(?:cs|h|rs|md|toml|json|props|targets|html|js|css|ya?ml|sh|ps1):\d+(?:-\d+)?|(?<=[\s,(]):\d+(?:-\d+)?/g;
  function plain(text) {
    const where = (text ?? "").match(FILE) ?? [];
    const s = (text ?? "").replace(FILE, "").replace(/\(\s*(and)?\s*\)/g, "").replace(/\(\s*/g, "(").replace(/\s*\)/g, ")")
      .replace(/\s+,/g, ",").replace(/,+/g, ",").replace(/,\s*(?=[;).—]|$)/g, "").replace(/ -- /g, " — ").replace(/ -> /g, " → ")
      .replace(/\s{2,}/g, " ").replace(/\s+([.;])/g, "$1").replace(/,\s*—/g, " —").trim();
    return { text: s.charAt(0).toUpperCase() + s.slice(1), where };
  }
  window.ReportPage = { el, short, label, assemblyLink, fitList, plain };
})();
