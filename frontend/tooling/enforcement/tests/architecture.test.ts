import path from 'node:path';
import { RuleTester } from '@typescript-eslint/rule-tester';
import { afterAll, describe, it } from 'vitest';
import parser from '@typescript-eslint/parser';
import plugin from '../src/plugin';

RuleTester.afterAll = afterAll;
RuleTester.describe = describe;
RuleTester.it = it;
const tester = new RuleTester({
  linterOptions: { reportUnusedDisableDirectives: 'off' },
  languageOptions: { parser, parserOptions: { ecmaFeatures: { jsx: true } } },
});
const application = path.resolve('apps/design-guide/src/page.tsx');

tester.run('shared-composition', plugin.rules['shared-composition'], {
  valid: [
    { filename: application, code: 'import { DocumentPage } from "@denice/ui"; export const page = <DocumentPage title="Regions" />;' },
    { filename: path.resolve('packages/ui/src/page.tsx'), code: 'export const DocumentPage = () => <main />;' },
  ],
  invalid: [
    { filename: application, code: 'export const page = <nav />;', errors: [{ messageId: 'component' }] },
    { filename: application, code: 'const LocalMenu = () => null; export const page = <LocalMenu />;', errors: [{ messageId: 'component' }] },
    { filename: application, code: 'import { DocumentPage } from "@denice/ui"; export const page = <DocumentPage className="copy" />;', errors: [{ messageId: 'override' }] },
    { filename: application, code: 'import { DocumentPage } from "@denice/ui"; export const page = <DocumentPage style={{ padding: 42 }} />;', errors: [{ messageId: 'override' }] },
    { filename: application, code: 'import { DocumentPage } from "@denice/ui"; const props = {}; export const page = <DocumentPage {...props} />;', errors: [{ messageId: 'spread' }] },
    { filename: application, code: 'import { DocumentPage } from "@denice/ui"; function wrong(DocumentPage) { return <DocumentPage />; }', errors: [{ messageId: 'component' }] },
  ],
});

tester.run('public-ui-imports', plugin.rules['public-ui-imports'], {
  valid: [
    { filename: application, code: 'import { DocumentPage } from "@denice/ui";' },
    { filename: path.resolve('packages/ui/src/Button.tsx'), code: 'import { root } from "./Button.css";' },
  ],
  invalid: [
    { filename: application, code: 'import { DocumentPage } from "@denice/ui/src/DocumentPage";', errors: [{ messageId: 'private' }, { messageId: 'dependency' }] },
    { filename: application, code: 'export { DocumentPage } from "../../../packages/ui/src/DocumentPage";', errors: [{ messageId: 'private' }, { messageId: 'dependency' }, { messageId: 'renderer' }] },
    { filename: application, code: 'import { createElement as make } from "react";', errors: [{ messageId: 'renderer' }] },
    { filename: application, code: 'import React from "react";', errors: [{ messageId: 'renderer' }] },
    { filename: application, code: 'import { jsx } from "react/jsx-runtime";', errors: [{ messageId: 'dependency' }, { messageId: 'renderer' }] },
    { filename: application, code: 'import { createRoot } from "react-dom/client";', errors: [{ messageId: 'dependency' }, { messageId: 'renderer' }] },
    { filename: application, code: 'import "./copy.css";', errors: [{ messageId: 'styles' }] },
    { filename: application, code: 'import { style } from "@vanilla-extract/css";', errors: [{ messageId: 'dependency' }, { messageId: 'styles' }] },
    { filename: application, code: 'const ui = import("@denice/ui/src/private");', errors: [{ messageId: 'dynamic' }] },
    { filename: path.resolve('packages/ui/src/Other.tsx'), code: 'import { root } from "./Button.css";', errors: [{ messageId: 'styles' }] },
  ],
});

tester.run('no-suppression', plugin.rules['no-suppression'], {
  valid: ['const explanation = "eslint-disable is prohibited";'],
  invalid: [
    { code: '// eslint-disable-next-line\nconst value = 1;', errors: [{ messageId: 'suppression' }] },
    { code: '// @ts-ignore\nconst value = 1;', errors: [{ messageId: 'suppression' }] },
    { code: '// @ts-nocheck\nconst value = 1;', errors: [{ messageId: 'suppression' }] },
  ],
});
