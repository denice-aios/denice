# Denice frontend setup

This workspace contains a React design guide, a production React frontend and one public shared UI package. The guide has four outline reference pages whose sections are not yet defined. Product screens, visual tokens, screen-region responsibilities, inspection controls and the native loading interface await design decisions.

Use Node 22, at least 22.12.0 and below 23. Local validation uses 22.16.0; that patch is not a required pin. `.nvmrc` selects major 22 and `engine-strict` checks the tooling minimum. Dependencies are exact versions in package.json and package-lock.json. There are no user-facing `.env` settings.

```sh
cd frontend
nvm use
npm ci
npm run check
npm run dev:guide
# Or: npm run dev:production
```

`check` inventories source and check coverage, typechecks all applications/UI/tooling/configuration, lints with no warnings, runs rule/integration tests and shared component behaviour/accessibility tests, builds both apps, validates generated CSS and stages production-only assets. Required builds do not use `--if-present`. A required-tests reporter fails absent suites and skipped, pending or failed tests; focused runs are rejected. The CI frontend job runs this command and is a dependency of the repository's existing `gate`.

Both applications import `@denice/ui` through its only public export. The shared ApplicationShell owns the persistent left page navigation and mounts one selected content item. ReferencePage owns the guide reference outline and local navigation; DocumentPage remains available for bootstrap prose. These components establish dependency/ownership examples, not an approved product layout. The guide uses ReferencePage with empty content, without a second preview imitation, animation or automatic resizing. Viewport inspection, region overlays and ownership labels await their controls and approved screen designs.

Before introducing a concept, inspect `packages/ui/src/index.ts`, the declared owners in `tooling/enforcement/src/policy.ts`, guide usage and behaviour tests. Reuse an owner when its API fits. A capability change updates its implementation, public API, examples and tests together. A new owner or screen requires approval and a policy entry; applications supply its typed content rather than local markup or styles. Private modules/styles are not consumer APIs. New product visual values need approved foundations. ReferencePage has owner-scoped neutral document layout measurements; those are not foundation tokens or product guidance.

The enforcement tests include lexical aliases, shadowing, imperative React APIs, private imports/re-exports, local controls, styling overrides, CSS creation, DOM injection, registry bypass and inline suppression. Inventory rejects alternate JS/CSS/public asset/config paths, undeclared UI files and files omitted from effective TypeScript/ESLint coverage. Review still decides semantic equivalence; these checks are not a sandbox for hostile code or protection against an administrator rewriting the gate.

`apps/design-guide/dist` and `apps/production/dist` are separate build outputs. Each carries an application identity, shared-entry provenance and file hashes. `npm run package:production` verifies production provenance and stages only that build at `dist/production`; CI retains it as `production-frontend`. It does not yet enter the native install layout. The remaining integration decision is where assets live inside Denice's versioned install and which native API/URL loads them. Once approved, `eng/build-install-layout.sh` must consume this verified production output and test the resulting installed package. The native build was inspected and is unchanged during setup.

Owner review routing and the pending external activation plan are in `tooling/enforcement/PROTECTION.md`. The original approved structure presentation is archived at `../docs/history/frontend-structure-proposal.html`; it is history, not a UI styling template.

Reference pages supply `title` and `sections` only. `ReferenceSections` maps the fixed section names to readonly arrays of plain-text paragraphs; absent, empty or whitespace-only content renders “Not defined.” ReferencePage owns its heading order, unique fragment IDs, anchor links, responsive spacing and desktop sticky local navigation. Native links and focusable heading targets provide keyboard navigation without browser-event or DOM-ref capabilities. At narrow widths both navigation regions flow above the content. The shell owns four live page destinations; ReferencePage keeps its separate section menu to the right on desktop. Native global links select a page and restore focus/scroll to the content start without DOM-ref capabilities.

Synthetic short and long pages live in `packages/ui/tests/reference-fixtures.tsx`. To inspect them separately, run `node --import tsx tooling/enforcement/src/reference-browser-server.ts` from this directory and open `http://127.0.0.1:4182/__reference-fixtures`. This finite-lived test server is independent of both application builds. It imports the same shared component fixtures used by the required component/accessibility suite; live guide content remains undefined.
