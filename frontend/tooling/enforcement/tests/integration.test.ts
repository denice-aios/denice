import ts from 'typescript';
import path from 'node:path';
import { afterAll, beforeAll, describe, expect, it } from 'vitest';
import { mkdir, readFile, rm, writeFile } from 'node:fs/promises';
import { TSESLint } from '@typescript-eslint/utils';

const root = process.cwd();
const directory = path.join(root, 'apps/design-guide/src/enforcement-fixtures');
const eslint = new TSESLint.ESLint({ cwd: root });
let sequence = 0;
afterAll(async () => { await rm(directory, { recursive: true, force: true }); });
async function lint(code: string, filePath?: string) {
  await mkdir(directory, { recursive: true });
  const file = filePath ?? path.join(directory, `fixture-${String(sequence++)}.tsx`);
  if (filePath === undefined) await writeFile(file, code);
  const results = await eslint.lintText(code, { filePath: file });
  // Restore project-service snapshots after virtual mutations of real modules.
  // Otherwise later consumers see a previous fixture's missing style/type exports.
  if (filePath !== undefined) {
    const source = await readFile(file, 'utf8');
    if (source !== code) await eslint.lintText(source, { filePath: file });
  }
  return results.flatMap(result => result.messages);
}
beforeAll(async () => {
    // Loading TypeScript's project and the real ESLint plugins is suite setup, not an assertion.
    const results = await eslint.lintFiles(['apps/design-guide/src/main.ts']);
    expect(results.flatMap(result => result.messages)).toEqual([]);
  }, 60_000);

describe('effective ESLint configuration and filesystem resolution', () => {
  it('accepts shared composition with an aliased import', async () => {
    expect(await lint('import { DocumentPage as Content } from "@denice/ui"; export const page = <Content title="Setup" paragraphs={["Text"]} />;')).toEqual([]);
  });
  it.each([
    ['raw DOM', 'export const page = <button type="button">Copy</button>;', 'architecture/shared-composition'],
    ['local duplicate', 'const Menu = () => <nav />; export const page = <Menu />;', 'architecture/shared-composition'],
    ['unused import', 'import { DocumentPage } from "@denice/ui"; export const page = <main />;', 'architecture/shared-composition'],
    ['private relative import', 'import { DocumentPage } from "../../../../packages/ui/src/document-page/DocumentPage"; export const page = <DocumentPage title="X" paragraphs={[]} />;', 'architecture/public-ui-imports'],
    ['private export', 'export { DocumentPage } from "@denice/ui/src/document-page/DocumentPage";', 'architecture/public-ui-imports'],
    ['imperative alias', 'import { createElement as make } from "react"; export const page = make("nav");', 'architecture/public-ui-imports'],
    ['imperative namespace', 'import * as React from "react"; export const page = React.createElement("nav");', 'architecture/public-ui-imports'],
    ['imperative re-export', 'export { createElement as make } from "react";', 'architecture/public-ui-imports'],
    ['inline style', 'import { DocumentPage } from "@denice/ui"; export const page = <DocumentPage title="X" paragraphs={[]} style={{ color: "red" }} />;', 'architecture/shared-composition'],
    ['spread override', 'import { DocumentPage } from "@denice/ui"; const props = {title:"X", paragraphs:[]}; export const page = <DocumentPage {...props} />;', 'architecture/shared-composition'],
    ['style creation', 'import { style as makeStyle } from "@vanilla-extract/css"; export const value = makeStyle({padding: 12});', 'architecture/public-ui-imports'],
    ['DOM injection', 'document.body.innerHTML = "<nav>Copy</nav>";', 'no-restricted-globals'],
    ['global alias', 'const browser = globalThis; browser.document.createElement("style");', 'no-restricted-globals'],
    ['stylesheet injection', 'export const sheet = new CSSStyleSheet();', 'no-restricted-globals'],
    ['ESLint suppression', '// eslint-disable\nexport const page = <nav />;', 'architecture/no-suppression'],
    ['TypeScript suppression', '// @ts-nocheck\nexport const page = <nav />;', 'architecture/no-suppression'],
    ['mount alias bypass', 'import { mountApplication } from "@denice/ui"; const mount = mountApplication; mount({title:"X", screens:[]});', 'architecture/registered-screens'],
    ['dynamic import', 'export const ui = import("@denice/ui");', 'architecture/public-ui-imports'],
    ['undeclared library', 'import styled from "styled-components"; export const page = styled.button``;', 'architecture/public-ui-imports'],
  ])('rejects %s for the intended reason', async (_label, code, ruleId) => {
    expect((await lint(code)).map(message => message.ruleId)).toContain(ruleId);
  });
  it.each([
    'export const screens = [{id:"setup", title:"X", content: <nav />}];',
    'import { DocumentPage } from "@denice/ui"; export const screens = [{id:"unapproved", title:"X", content:<DocumentPage title="X" paragraphs={[]} />}];',
    'import { DocumentPage } from "@denice/ui"; const content = <DocumentPage title="X" paragraphs={[]} />; export const screens = [{id:"setup", title:"X", content}];',
    'export const screens = [];',
  ])('rejects bypassed or missing screen composition', async code => {
    expect((await lint(code, path.join(root, 'apps/design-guide/src/screens.tsx'))).map(message => message.ruleId)).toContain('architecture/registered-screens');
  });
  it('accepts the actual approved registry and checks both applications', async () => {
    const results = await eslint.lintFiles(['apps/design-guide/src', 'apps/production/src']);
    const actual = results.filter(result => !result.filePath.includes('enforcement-fixtures'));
    expect(actual.length).toBeGreaterThanOrEqual(4);
    expect(actual.flatMap(result => result.messages)).toEqual([]);
  });
  it('rejects style creation in a component implementation', async () => {
    const messages = await lint('import { style as make } from "@vanilla-extract/css"; export const bad = make({color:"red"});', path.join(root, 'packages/ui/src/document-page/DocumentPage.tsx'));
    expect(messages.map(message => message.ruleId)).toContain('architecture/ownership');
  });
  it('rejects global style APIs outside the global owner', async () => {
    const messages = await lint('import { globalStyle as inject } from "@vanilla-extract/css"; inject("body", {color:"red"});', path.join(root, 'packages/ui/src/application-shell/ApplicationShell.css.ts'));
    expect(messages.map(message => message.ruleId)).toContain('architecture/ownership');
  });
  it('rejects arbitrary spacing in an owned style module', async () => {
    const messages = await lint('import { style } from "@vanilla-extract/css"; export const root = style({padding:42});', path.join(root, 'packages/ui/src/application-shell/ApplicationShell.css.ts'));
    expect(messages.map(message => message.ruleId)).toContain('architecture/typed-styles');
  });
});

const registryPath = path.join(root, 'apps/design-guide/src/screens.tsx');
const componentPath = path.join(root, 'packages/ui/src/document-page/DocumentPage.tsx');
const registrySource = await readFile(registryPath, 'utf8');
const componentSource = await readFile(componentPath, 'utf8');
const unregistered = '{ id: "unapproved", title: "Unapproved", content: <ReferencePage title="Unapproved" sections={{}} /> }';
const mutableRegistry = registrySource.replace('readonly ScreenDefinition[]', 'ScreenDefinition[]');
const styledComponent = componentSource.replace('<article>', '<article ref={element => { if (element) { const alias = element; alias.setAttribute("style","color:red"); alias["style"].backgroundColor = "blue"; } }} {...{style:{color:"red",padding:42}}}><style>{"body { background: red; }"}</style>');

describe('registry references and shared styling ownership', () => {
  it('accepts readonly registry aliases and legitimate content data', async () => {
    const code = registrySource
      .replace('import { ReferencePage }', 'import { ReferencePage as Content }')
      .replace('import type { ScreenDefinition }', 'import type { ScreenDefinition as Screen }')
      .replace('readonly ScreenDefinition[]', 'readonly Screen[]')
      .replaceAll('<ReferencePage', '<Content');
    expect(await lint(code, registryPath)).toEqual([]);
    expect(await lint(registrySource.replace('sections={{}}', 'sections={{purpose:["Content data"]}}'), registryPath)).toEqual([]);
    expect(await lint('import { mountApplication as mount } from "@denice/ui"; import { screens as registry } from "./screens"; mount({title:"Setup", screens:registry});', path.join(root, 'apps/design-guide/src/main.ts'))).toEqual([]);
  });
  it.each([
    ['mutable declaration', mutableRegistry],
    ['append', mutableRegistry + `\nscreens.push(${unregistered});`],
    ['reassignment', registrySource.replace('export const screens', 'export let screens') + '\nscreens = [];'],
    ['alias mutation', registrySource + '\nconst alias = screens; Object.assign(alias, []);'],
    ['computed mutation', registrySource + '\nObject["assign"](screens, []);'],
    ['property mutation', registrySource + '\nObject.assign(screens[0], {id:"unapproved"});'],
    ['function argument', registrySource + '\nfunction mutate(target: object) { Object.assign(target, []); } mutate(screens);'],
  ])('rejects registry %s', async (_label, code) => {
    expect((await lint(code, registryPath)).map(message => message.ruleId)).toContain('architecture/registered-screens');
  });
  it.each([
    'import { screens as registry } from "./screens"; Object.assign(registry, []);',
    'import * as registry from "./screens"; Object.assign(registry.screens, []);',
    'import { screens } from "./screens"; const alias = screens; Object.assign(alias, []);',
  ])('rejects mutations and aliases of imported registries', async code => {
    expect((await lint(code, path.join(root, 'apps/design-guide/src/main.ts'))).map(message => message.ruleId)).toContain('architecture/registered-screens');
  });
  it.each([
    ['spread styling', 'export function DocumentPage() { const attributes = {style:{color:"red",padding:42}}; return <article {...attributes}>Text</article>; }', 'architecture/ownership'],
    ['computed spread styling', 'export function DocumentPage() { const attributes = {["sty" + "le"]:{color:"red"}}; return <article {...attributes}>Text</article>; }', 'architecture/ownership'],
    ['raw style element', 'export function DocumentPage() { return <style>{"body { background:red; }"}</style>; }', 'architecture/ownership'],
    ['aliased style element', 'export function DocumentPage() { const Tag = "style"; return <Tag>{"body { background:red; }"}</Tag>; }', 'architecture/ownership'],
    ['stylesheet link', 'export function DocumentPage() { return <link rel="stylesheet" href="data:text/css,body{color:red}" />; }', 'architecture/ownership'],
    ['arbitrary class', 'export function DocumentPage() { return <article className="unowned">Text</article>; }', 'architecture/ownership'],
    ['imperative construction', 'import { createElement } from "react"; export function DocumentPage() { return createElement("article", {style:{color:"red"}}, "Text"); }', 'architecture/public-ui-imports'],
    ['imperative alias', 'import { createElement as make } from "react"; export function DocumentPage() { return make("style", {}, "body{color:red}"); }', 'architecture/public-ui-imports'],
    ['string-named imperative import', 'import { "createElement" as make } from "react"; export function DocumentPage() { return make("style", {}, "body{color:red}"); }', 'architecture/public-ui-imports'],
    ['imperative namespace', 'import * as React from "react"; export function DocumentPage() { return React["createElement"]("style", {}, "body{color:red}"); }', 'architecture/public-ui-imports'],
    ['imperative re-export', 'export { createElement as make } from "react";', 'architecture/public-ui-imports'],
    ['runtime JSX factory', 'import { jsx as make } from "react/jsx-runtime"; export function DocumentPage() { return make("style", {children:"body{color:red}"}); }', 'architecture/public-ui-imports'],
  ])('rejects shared %s', async (_label, code, ruleId) => {
    expect((await lint(code, componentPath)).map(message => message.ruleId)).toContain(ruleId);
  });
  it('accepts named and namespace bindings from the owning stylesheet', async () => {
    const file = path.join(root, 'packages/ui/src/application-shell/ApplicationShell.tsx');
    const source = await readFile(file, 'utf8');
    expect(await lint(source, file)).toEqual([]);
    const named = source.replace("import * as styles from './ApplicationShell.css';", "import * as styles from './ApplicationShell.css'; import { root as ownedClass } from './ApplicationShell.css';").replace('className={styles.root}', 'className={ownedClass}');
    expect(await lint(named, file)).toEqual([]);
  });
  it('rejects the reviewer mutations through effective lint even though the whole typed project accepts their APIs', async () => {
    const overrides = new Map([[registryPath, mutableRegistry + `\nscreens.push(${unregistered});`], [componentPath, styledComponent]]);
    const config = ts.readConfigFile(path.join(root, 'tsconfig.json'), file => ts.sys.readFile(file));
    expect(config.error).toBeUndefined();
    const parsed = ts.parseJsonConfigFileContent(config.config, ts.sys, root);
    expect(parsed.errors).toEqual([]);
    const host = ts.createCompilerHost(parsed.options);
    const read = host.readFile.bind(host);
    host.readFile = file => overrides.get(path.resolve(file)) ?? read(file);
    const program = ts.createProgram({ rootNames: parsed.fileNames.filter(file => !file.includes('enforcement-fixtures')), options: parsed.options, host });
    expect(ts.getPreEmitDiagnostics(program).map(diagnostic => ts.flattenDiagnosticMessageText(diagnostic.messageText, '\n'))).toEqual([]);
    for (const [file, source] of overrides) {
      const expected = file === registryPath ? 'architecture/registered-screens' : 'architecture/ownership';
      const ruleIds = (await lint(source, file)).map(message => message.ruleId);
      expect(ruleIds).toContain(expected);
      if (file === componentPath) expect(ruleIds).toContain('architecture/dom-capabilities');
    }
  }, 60_000);
});


describe('DOM and CSS capabilities', () => {
  it.each([
    ['ref attribute writer', 'export function DocumentPage() { return <article ref={element => { element?.setAttribute("style", "color:red"); }}>Text</article>; }'],
    ['computed style member', 'export function DocumentPage() { return <article ref={element => { if (element) element["style"].color = "red"; }}>Text</article>; }'],
    ['computed method alias', 'export function DocumentPage({element}: {element: HTMLElement}) { const key = "setAttribute"; const method = element[key].bind(element); method("style", "color:red"); return <article />; }'],
    ['method destructuring', 'export function DocumentPage({element}: {element: HTMLElement}) { const {setAttribute: write} = element; write.call(element, "style", "color:red"); return <article />; }'],
    ['style object alias', 'export function DocumentPage({element}: {element: HTMLElement}) { const css = element["style"]; Object.assign(css, {padding:"42px"}); return <article />; }'],
    ['style helper argument', 'export function DocumentPage({element}: {element: HTMLElement}) { function mutate(target: object) { Reflect.set(target,"color","red"); } mutate(element.style); return <article />; }'],
    ['CSSOM writer', 'export function DocumentPage({sheet}: {sheet: CSSStyleSheet}) { const css = sheet; css.insertRule("body{color:red}"); return <article />; }'],
    ['class token writer', 'export function DocumentPage({element}: {element: HTMLElement}) { const tokens = element.classList; tokens.add("unapproved"); return <article />; }'],
    ['event target', 'export function DocumentPage() { return <button type="button" onClick={event => { Reflect.set(event.currentTarget, "style", "color:red"); }}>Text</button>; }'],
    ['erased event target', 'export function DocumentPage() { const write = (event: {currentTarget: object}) => { Reflect.set(event.currentTarget, "style", "color:red"); }; return <button type="button" onClick={write}>Text</button>; }'],
    ['browser callback acquisition', 'export function DocumentPage() { addEventListener("click", event => { Object.assign(event.target, {style:"color:red"}); }); return <article />; }'],
    ['browser function alias', 'export function DocumentPage() { const observe = addEventListener; observe("click", () => {}); return <article />; }'],
  ])('rejects %s through capability ownership', async (_label, code) => {
    expect((await lint(code, componentPath)).map(message => message.ruleId)).toContain('architecture/dom-capabilities');
  });
  it('accepts ordinary data properties named style', async () => {
    expect(await lint('export function DocumentPage() { const data = {style:"description"}; return <article>{data["style"]}</article>; }', componentPath)).toEqual([]);
  });
  it('accepts non-DOM refs and callbacks using captured application state', async () => {
    expect(await lint('import { useRef } from "react"; export function DocumentPage() { const count = useRef(0); return <button type="button" onClick={() => { count.current += 1; }}>Count</button>; }', componentPath)).toEqual([]);
  });
  it('accepts the declared runtime mount capability and rejects other DOM operations there', async () => {
    const runtimePath = path.join(root, 'packages/ui/src/runtime.tsx');
    const source = await readFile(runtimePath, 'utf8');
    expect(await lint(source, runtimePath)).toEqual([]);
    const changed = source.replace('createRoot(element)', 'element.setAttribute("style", "color:red"); createRoot(element)');
    expect((await lint(changed, runtimePath)).map(message => message.ruleId)).toContain('architecture/dom-capabilities');
  });
});


describe('ReferencePage ownership through the effective configuration', () => {
  it.each([
    ['alternate shared page', registrySource.replace('ReferencePage', 'DocumentPage').replace('<ReferencePage title="Screen organization" sections={{}} />', '<DocumentPage title="Screen organization" paragraphs={[]} />'), 'architecture/registered-screens'],
    ['unused reference import', registrySource.replace('import { ReferencePage }', 'import { ReferencePage, DocumentPage }').replace('<ReferencePage title="Screen organization" sections={{}} />', '<DocumentPage title="Screen organization" paragraphs={[]} />'), 'architecture/registered-screens'],
    ['custom navigation', registrySource.replace('sections={{}}', 'sections={{}} navigation={<DocumentPage title="Menu" paragraphs={[]} />}'), 'architecture/shared-composition'],
    ['custom order', registrySource.replace('sections={{}}', 'sections={{}} sectionOrder={["anatomy", "purpose"]}'), 'architecture/shared-composition'],
    ['fabricated anchors', registrySource.replace('sections={{}}', 'sections={{}} anchors={{purpose:"custom"}}'), 'architecture/shared-composition'],
    ['styles', registrySource.replace('sections={{}}', 'sections={{}} style={{padding:42}}'), 'architecture/shared-composition'],
    ['class', registrySource.replace('sections={{}}', 'sections={{}} className="copy"'), 'architecture/shared-composition'],
    ['children', registrySource.replace('sections={{}} />', 'sections={{}}>Replacement layout</ReferencePage>'), 'architecture/shared-composition'],
    ['private styles', registrySource + '\nimport "../../../packages/ui/src/reference-page/ReferencePage.css";', 'architecture/public-ui-imports'],
  ])('rejects %s', async (_label, source, ruleId) => {
    expect((await lint(source, registryPath)).map(message => message.ruleId)).toContain(ruleId);
  });
  it('keeps reference layout constants local to the owning stylesheet', async () => {
    const code = 'import { style } from "@vanilla-extract/css"; export const root = style({gridColumn:"2",gridRow:"1"});';
    expect(await lint(code, path.join(root, 'packages/ui/src/reference-page/ReferencePage.css.ts'))).toEqual([]);
    expect((await lint(code, path.join(root, 'packages/ui/src/application-shell/ApplicationShell.css.ts'))).map(message => message.ruleId)).toContain('architecture/typed-styles');
  });
  it('does not open DOM acquisition or styling in the new owner', async () => {
    const code = 'export function ReferencePage() { return <article ref={element => { element?.setAttribute("style", "color:red"); }} />; }';
    expect((await lint(code, path.join(root, 'packages/ui/src/reference-page/ReferencePage.tsx'))).map(message => message.ruleId)).toContain('architecture/dom-capabilities');
  });
});
