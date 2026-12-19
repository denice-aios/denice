// The counts behind assemblies-types.html, shared by the page and its check (tools/check-assemblies-types.mjs).
// Every type of the types file lands in exactly one bucket of its assembly: a drawn subsystem tag, "no tag drawn" (its
// file is in the namespace map but its namespace has no tag in the diagram: plumbing, or a subsystem the diagram does
// not draw there) or "unmapped" (its file is not in the namespace map, or the map puts it in another assembly).
(function (root) {
  "use strict";

  const NO_CATEGORY = "No category";
  const IN_ERROR = "In error: 2+ categories";
  const HIDDEN_WORK = "Static class doing hidden work";
  const DEBT = "Debt: service work, not registered";
  const SERVICE_LIKE = "Service-like";
  const fileOf = t => String(t.at ?? "").replace(/:\d+$/, "");

  // A type's category SET (t.categories), built in this order:
  //  1. its category in the types file (by rule or by decision);
  //  2. when the file's report lists it under disagreements, both the rule's and the decision's category;
  //  3. Service-like (provisional) when it has the lookups fact (ServiceLookup.Get/All outside Register) and is not
  //     registered (marked unregistered service work, and not made by a registration through a method group); added
  //     without removing anything;
  //  4. only when the set is still empty, the first PROVISIONAL rule that matches. A rule may name an existing category
  //     (Locator, Callback, Interop): the type then counts there, marked provisional.
  // A type whose set has 2 or more categories is in error. Debt (t.serviceWorkDebt) is a mark, not a category, and never
  // counts toward the set, so never toward In error: the type has no category in the file, is marked unregistered service
  // work, is not made by a registration, and does more than call into a library (see libraryCallsOnly).
  const REGISTERED = new Set(["registered-by-contract", "registered-by-class", "made-by-maker"]);
  const UNREGISTERED = "unregistered-service-work";
  // Made by a registration through a method group (made: [Shared method-group ...]): a registered service.
  const madeByMethodGroup = t => (t.made ?? []).some(m => / method-group /.test(m));
  const registered = t => REGISTERED.has(t.mark) || madeByMethodGroup(t);
  // Calls into a library (Skia, CEF value types, EGL attribute building) are not service work: the only service-work fact
  // is io native, with no native or I/O handle field, no lookups, no other I/O and no sync.
  const libraryCallsOnly = t => Object.keys(t.io ?? {}).length > 0 && Object.keys(t.io).every(k => k === "native")
    && !(t.native ?? []).length && !t.fields?.native && t.lookups == null && !t.fields?.sync;
  const nativeAssembly = t => /\.Native$/.test(t.assembly);
  const SERVICE_LIKE_RULE = { name: SERVICE_LIKE, colour: "#d9822b", rule: "calls ServiceLookup.Get/All outside Register and is not registered in the lookup", test: t => t.lookups != null && t.mark === UNREGISTERED && !madeByMethodGroup(t) };
  const PROVISIONAL = [
    { name: "Service", colour: "#4a90c2", rule: "registered by contract or by class, made by a maker, or made by a registration through a method group", test: registered },
    { name: "Service contract", colour: "#7d8fd6", rule: "an interface a registered type is reached by", test: (t, reached) => t.kind === "interface" && reached.has(t.type) },
    { name: "Interface", colour: "#9a7fc4", rule: "any other interface", test: t => t.kind === "interface" },
    { name: "Callback", existing: true, rule: "implements a native callback interface (I…Callback) or derives from a callback base", test: t => (t.implements ?? []).some(i => /\.I\w*Callback$/.test(i)) || (t.derives ?? []).some(b => /\.CallbackBase$/.test(b)) },
    { name: "Interop", existing: true, rule: "a static or sealed class in a *.Native assembly holding a native field", test: t => ["static", "sealed"].includes(t.kind) && nativeAssembly(t) && ((t.native ?? []).length > 0 || !!t.fields?.native) },
    { name: "Data", colour: "#6f9e4f", rule: "a record, record struct or struct", test: t => ["record", "record-struct", "struct"].includes(t.kind) },
    { name: "Locator", existing: true, rule: "a static class named Registration", test: t => t.kind === "static" && /(^|\.)Registration$/.test(t.type) },
    { name: "Static helper", colour: "#a58a5a", rule: "any other static class", test: t => t.kind === "static" },
    { name: "Attribute", colour: "#b0894f", rule: "derives from System.Attribute", test: t => (t.derives ?? []).includes("System.Attribute") },
    { name: "Helper class", colour: "#8c7a9e", rule: "a sealed or abstract class or a delegate", test: t => ["sealed", "abstract", "delegate"].includes(t.kind) },
  ];

  // A provisional CHECK, not a category: a static class (not Registration or PlatformServices, not in Denice.Composition)
  // that calls ServiceLookup or does file, network, process or thread I/O. The types file has no fact for native calls
  // that are not on value types, nor for calls into other static classes, so those are not caught. Returns what tripped it.
  const HIDDEN_IO = ["file", "network", "process", "thread"];
  function hiddenWork(t) {
    if (t.kind !== "static" || /(^|\.)(Registration|PlatformServices)$/.test(t.type) || t.assembly === "Denice.Composition") return undefined;
    const why = [...(t.lookups != null ? [`ServiceLookup calls: ${t.lookups}`] : []),
      ...HIDDEN_IO.filter(k => t.io?.[k]).map(k => `${k} I/O: ${t.io[k]}`)];
    return why.length ? why.join(", ") : undefined;
  }

  // Builds every type's category set (t.categories), its provisional category (t.provisional), its Debt mark and its
  // hidden-work check (t.hiddenWork).
  function assign(data) {
    const reached = new Set(data.types.filter(registered).flatMap(t => t.under ?? []));
    const disagree = new Map((data.report?.disagreements ?? []).map(d => [d.type, d]));
    for (const t of data.types) {
      const set = new Set(t.category ? [t.category] : []);
      const d = disagree.get(t.type);
      if (d) { set.add(d.rule); set.add(d.decision); }
      if (SERVICE_LIKE_RULE.test(t)) set.add(SERVICE_LIKE);
      t.provisional = undefined;
      t.serviceWorkDebt = !t.category && t.mark === UNREGISTERED && !madeByMethodGroup(t) && !libraryCallsOnly(t);
      if (!set.size) {
        const rule = PROVISIONAL.find(r => r.test(t, reached));
        if (rule) { set.add(rule.name); t.provisional = rule.name; }
      }
      t.categories = [...set];
      t.hiddenWork = hiddenWork(t);
    }
  }

  const inError = t => t.categories.length >= 2;
  // Whether a type counts under a card: a category (its set holds it), In error, the hidden-work check, Debt or No
  // category. Debt never counts toward In error.
  const counts = name => name === IN_ERROR ? inError : name === HIDDEN_WORK ? (t => !!t.hiddenWork)
    : name === DEBT ? (t => t.serviceWorkDebt) : name === NO_CATEGORY ? (t => !t.categories.length)
    : (t => t.categories.includes(name));

  // data: the parsed types file (TypesView.parse); map: subsystem-map.json. Returns
  // { assemblies: Map(name -> { types, tags: Map(label -> types), noTag: types, unmapped: types }) }.
  function count(data, map) {
    assign(data);
    const assemblies = new Map(data.assemblies.map(a => [a.name, { types: [], tags: new Map(), noTag: [], unmapped: [] }]));
    for (const t of data.types) {
      if (!assemblies.has(t.assembly)) assemblies.set(t.assembly, { types: [], tags: new Map(), noTag: [], unmapped: [] });
      const a = assemblies.get(t.assembly), m = map.files[fileOf(t)];
      a.types.push(t);
      if (!m || m.assembly !== t.assembly) a.unmapped.push(t);
      else if (!m.tag) a.noTag.push(t);
      else { if (!a.tags.has(m.tag)) a.tags.set(m.tag, []); a.tags.get(m.tag).push(t); }
    }
    return { assemblies };
  }

  const api = { count, counts, inError, fileOf, PROVISIONAL, SERVICE_LIKE_RULE, NO_CATEGORY, IN_ERROR, HIDDEN_WORK, DEBT, SERVICE_LIKE };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.AssembliesTypesCount = api;
})(typeof window !== "undefined" ? window : globalThis);
