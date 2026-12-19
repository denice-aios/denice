# Type classification report: shared presentation spec

This spec says what a type classification report must contain and how it is laid out, so that reports from different authors can be read and compared side by side. It says nothing about which categories to use or how to classify any type: those are each author's own findings.

## Scope

- Code: the Denice repository at `origin/working` commit `1b577196`.
- Types covered: every class, record, struct, interface, enum and delegate declared in a `.cs` file under `src/`, including nested types. Leave out generated code under `obj/`.
- Every type in that set appears in the full classification list (section 7), with no type left out. A type the author can't place is listed as unresolved, with the reason.

## Files

Each author writes two files into `denice-design-site/design/`:

1. `<author>-type-classification-report.html`: the report, one self-contained HTML file (inline CSS and SVG, no external libraries or fonts).
2. `<author>-type-classification.json`: the full classification list as data, in the schema below, so the reports can be compared type by type.

`<author>` is the author's own name in lower case.

## JSON schema

```json
{
  "author": "<name>",
  "commit": "1b577196",
  "categories": [
    { "name": "<category>", "meaning": "<one plain sentence>" }
  ],
  "types": [
    {
      "type": "<full type name, e.g. Denice.Engine.SystemServices>",
      "kind": "class | record | struct | interface | enum | delegate",
      "assembly": "<assembly name>",
      "file": "<repo-relative path>",
      "line": 0,
      "category": "<one category name from categories, or 'unresolved'>",
      "reason": "<one short sentence: the fact in the code that decided it>",
      "confident": true
    }
  ]
}
```

Rules:
- Exactly one `category` per type.
- `reason` names a fact in the code, such as "registered with r.Shared in Engine.Registration", "only static members", or "made by ApplicationSessionMaker on each call". It is not an opinion.
- `confident` is false when the author would want a second look.

## Report order (top to bottom)

1. **Answer.** Two or three plain sentences: the author's conclusion.
2. **Category overview.** One coloured tile per category, plus one for unresolved, each with its type count. The counts must match the JSON.
3. **Category guide.** One card per category, containing:
   - its meaning in one plain sentence;
   - the simplest real example: type name, file, and a 3–8 line code snippet;
   - one line starting "You can tell because".
4. **Decisions for Tim.** One card per decision, ordered by how much depends on the answer. Each card contains:
   - the question, worded so it can be understood with no other context;
   - the options side by side, each with a small picture or code example;
   - the author's recommendation and one reason;
   - what changes in the code under each option.
5. **Rules per category.** A table with one row per category: membership test, how it is created and who owns it, whether it needs an interface, how it is tested, and which analyzer rule enforces it (existing rule id, or "new").
6. **Problems in today's code.** One card per problem, each with: a before/after picture, the count of affected types, and two or three named examples.
7. **Full classification list.** Every type in scope, in a table grouped by category, then by assembly. Columns: type, kind, assembly, file:line, reason, confident. Each category group can be opened and closed, and shows its count in its header. The table must have the same content as the JSON.
8. **Assemblies × categories.** A grid with one row per assembly and one column per category, showing the counts.
9. **Evidence.** Folded away: the commands and queries run, and key file references.

## Visual rules

- Pictures (inline SVG or HTML/CSS boxes and arrows) wherever they can carry the point. Prose only as short captions.
- Each category has one colour, used everywhere: tiles, guide cards, the table, pictures, the list and the grid.
- Readable at 1344×760 CSS pixels: body text at least 15px, code at least 13px. No small text carrying meaning.
- Each section except the full list fits about one screen. The full list relies on its open/close groups.
- The author's name is visible at the top and in the footer.

## Writing rules

- Short everyday sentences. Say what the code does and what would change.
- A term that isn't plain English is explained where it first appears, with an example.
- No grading words such as "significant", "clean", "simple" or "robust". Give the fact or the number.
- Code shown names its type and file.

## Check before finishing

- The tile counts, the grid totals, the list and the JSON all agree, and every type in scope is listed exactly once.
- The page renders at 1344×760 with nothing overlapping or cut off (check with a browser or headless Chromium).
