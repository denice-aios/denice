// Checks that the counts of assemblies-types.html add up, using the page's own parser (types-view.js) and counting
// (assemblies-types-count.js), and prints each assembly's totals.
// Run: node design/tools/check-assemblies-types.mjs [types.yaml]   (default: design/data/types.yaml)
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { createRequire } from "node:module";
import { fileURLToPath } from "node:url";

const design = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const at = f => path.join(design, f);
const source = process.argv[2] ?? at("data/types.yaml");

const sandbox = { window: {} };
vm.runInNewContext(fs.readFileSync(at("types-view.js"), "utf8"), sandbox);
const { parse } = sandbox.window.TypesView;
const { count, counts, inError, PROVISIONAL, SERVICE_LIKE, NO_CATEGORY, IN_ERROR, HIDDEN_WORK, DEBT } = createRequire(import.meta.url)(at("assemblies-types-count.js"));

const data = parse(fs.readFileSync(source, "utf8"));
const map = JSON.parse(fs.readFileSync(at("subsystem-map.json"), "utf8"));
const categories = JSON.parse(fs.readFileSync(at("type-categories.json"), "utf8")).categories.filter(c => !c.flag).map(c => c.name);
const names = [IN_ERROR, HIDDEN_WORK, ...categories, SERVICE_LIKE, ...PROVISIONAL.filter(r => !r.existing).map(r => r.name), DEBT, NO_CATEGORY];
const bare = fs.readFileSync(at("assemblies-architecture-proposed-bare.html"), "utf8");

let failures = 0;
const assert = (ok, msg) => { if (!ok) { failures++; console.error("FAIL: " + msg); } };
const sum = xs => xs.reduce((a, b) => a + b, 0);

const { assemblies } = count(data, map);
// A type may have several categories, so the category cards add up to more than the types. What must hold instead:
// No category is 0, In error is exactly the types with 2 or more, Service-like is 76.
console.log(`${data.types.length} types (${source}); each card counts every type whose category set holds it:`);
for (const n of names) console.log(`  ${n.padEnd(40)} ${data.types.filter(counts(n)).length}`);
// No category is 0: the provisional rules (library calls are not service work, method-group registrations are services,
// native callback and Interop rules) give every type a category.
const left = data.types.filter(t => !t.categories.length);
console.log(`  left with no category: ${left.length}`);
for (const t of left) console.log(`    ${t.type} (${t.kind}${t.mark ? ", " + t.mark : ""}) ${t.at}`);
assert(left.length === 0, `${left.length} type(s) have no category`);
assert(data.types.filter(counts(NO_CATEGORY)).length === 0, "the No category card is not 0");
// The 15 types that had no category before these rules, and where they go now.
const HOMES = {
  "Denice.Desktop.Frames.OrbAmber": "Static helper", "Denice.Desktop.Frames.SceneDrawing": "Static helper",
  "Denice.Desktop.Recording.EncoderSize": "Static helper", "Denice.Desktop.Frames.OrbJerk": "Data",
  "Denice.Desktop.Frames.OrbScene+Frame": "Data", "Denice.Desktop.Frames.OrbMark": "Helper class",
  "Denice.Desktop.Frames.OrbStripBuilder": "Helper class", "Denice.Desktop.Frames.FrameStatistics": "Helper class",
  "Denice.Desktop.Frames.OrbWorkers": "Helper class",
  // A native value in any collection is native (the owner's answer to case 5 on native-definition-differences.html), so
  // the built Resource rule takes these two: each keeps nint handles in a dictionary.
  "Denice.CrossPlatform.Linux.Native.AlsaEngineRedirection": "Resource",
  "Denice.CrossPlatform.Windows.Native.WaveOutStreams": "Resource",
  "Denice.CrossPlatform.Windows.Native.Hardware.Recording.SampleRelease": "Callback",
  "Denice.CrossPlatform.Linux.Native.Hardware.Recording.Mp4AudioPriming": "Service",
  // Asked for as Interop; no fact tells their native calls apart from OrbAmber's, so the facts make them Static helper.
  "Denice.Desktop.Browser.ChromiumFrames": "Static helper", "Denice.CrossPlatform.Linux.Browser.LinuxDmaBufAttributes": "Static helper",
};
for (const [type, home] of Object.entries(HOMES)) {
  const t = data.types.find(x => x.type === type);
  assert(t && t.categories.length === 1 && t.categories[0] === home, `${type}: ${t ? t.categories.join(", ") || NO_CATEGORY : "missing"}, expected ${home}`);
}
// The hidden-work check: static classes that call ServiceLookup or do file, network, process or thread I/O.
const hidden = data.types.filter(counts(HIDDEN_WORK));
console.log(`${HIDDEN_WORK}: ${hidden.length}`);
for (const t of hidden) console.log(`  ${t.type}: ${t.hiddenWork}`);
assert(hidden.every(t => t.kind === "static" && !/(^|\.)(Registration|PlatformServices)$/.test(t.type) && t.assembly !== "Denice.Composition"), "the hidden-work check caught a type it must not");
assert(data.types.filter(t => t.kind === "static" && t.lookups != null && t.assembly !== "Denice.Composition" && !/(^|\.)(Registration|PlatformServices)$/.test(t.type)).every(counts(HIDDEN_WORK)), "a static ServiceLookup caller is not caught");
const errors = data.types.filter(t => t.categories.length >= 2);
assert(data.types.filter(counts(IN_ERROR)).length === errors.length && errors.every(inError), "In error is not the types with 2+ categories");
assert(data.types.filter(counts(SERVICE_LIKE)).length === 76, `Service-like is ${data.types.filter(counts(SERVICE_LIKE)).length}, expected 76`);
assert(data.types.every(t => !t.categories.includes(DEBT)), "Debt counted as a category");
assert(errors.every(t => t.categories.filter(c => c !== DEBT).length >= 2), "Debt made a type In error");
assert(data.types.filter(t => !t.category).filter(t => (t.derives ?? []).includes("System.Attribute") && t.categories.length === 1).every(t => t.provisional === "Attribute"),
  "a type without a category that derives from System.Attribute is not under Attribute");
const pairs = new Map();
for (const t of errors) { const k = [...t.categories].sort().join(" + "); pairs.set(k, (pairs.get(k) ?? 0) + 1); }
console.log(`In error: ${errors.length}`);
for (const [k, n] of [...pairs].sort((a, b) => b[1] - a[1])) console.log(`  ${k}: ${n}`);

assert(sum([...assemblies.values()].map(a => a.types.length)) === data.types.length, "assembly totals do not add up to all types");
console.log("assembly".padEnd(36) + "types  tagged  noTag  unmapped");
for (const [name, a] of assemblies) {
  const short = name.replace(/^Denice\./, "");
  assert(bare.includes(`class="an">${name}<`) || bare.includes(`class="an">${short}<`), `${name} has no box on the bare page`);
  for (const c of a.types.flatMap(t => t.categories)) assert(names.includes(c), `${name}: unknown category ${c}`);
  const tagged = sum([...a.tags.values()].map(x => x.length));
  assert(tagged + a.noTag.length + a.unmapped.length === a.types.length, `${name}: tags + no tag + unmapped != total`);
  for (const c of names) {
    const parts = [...a.tags.values(), a.noTag, a.unmapped].map(list => list.filter(counts(c)).length);
    assert(sum(parts) === a.types.filter(counts(c)).length, `${name}: ${c} split over tags does not add up`);
  }
  console.log(name.padEnd(36) + String(a.types.length).padStart(5) + String(tagged).padStart(8) + String(a.noTag.length).padStart(7)
    + String(a.unmapped.length).padStart(10));
}
if (failures) { console.error(`${failures} check(s) failed`); process.exit(1); }
console.log("all counts add up");
