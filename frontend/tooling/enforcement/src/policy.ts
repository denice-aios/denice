import path from 'node:path';

/** This is the single source for ownership. Changes require owner approval. */
export const policy = {
  uiPackage: '@denice/ui',
  globalStyles: 'packages/ui/src/foundations/theme.css.ts',
  tokens: 'packages/ui/src/foundations/tokens.css.ts',
  runtime: 'packages/ui/src/runtime.tsx',
  publicEntry: 'packages/ui/src/index.ts',
  components: [
    { name: 'ApplicationShell', directory: 'packages/ui/src/application-shell', entry: 'ApplicationShell.tsx' },
    { name: 'ReferencePage', directory: 'packages/ui/src/reference-page', entry: 'ReferencePage.tsx' },
    { name: 'DocumentPage', directory: 'packages/ui/src/document-page', entry: 'DocumentPage.tsx' },
  ],
  entryHtml: {
    'apps/design-guide/index.html': '94aebc8f575e983673ebb41221b9fb882f47e6c252d88d6f4f85d22cc8aabd43',
    'apps/production/index.html': '784033e1a8826d6e7c3bdc0da1a5b1edbc9a8d8db716ccd0d1b8efff31429be6',
  },
  structuralStyles: { isolation: ['isolate'] },
  // These constants apply only to the reference owner's stylesheet, never to consumers or foundations.
  componentStyles: {
    'packages/ui/src/application-shell/ApplicationShell.css.ts': {
      display: ['grid'], gridTemplateColumns: ['minmax(12rem, 16rem) minmax(0, 1fr)', 'minmax(0, 1fr)'],
      gap: ['2rem', '1rem'], alignItems: ['start'], position: ['sticky', 'static'], top: ['1rem'],
      maxHeight: ['calc(100dvh - 2rem)', 'none'], overflowY: ['auto'], overflowWrap: ['anywhere'],
      marginBlock: ['0 0.5rem'], fontWeight: ['normal', 'bold'], margin: [0], paddingInlineStart: ['1.5rem'], lineHeight: [1.6], minWidth: [0], scrollMarginBlockStart: ['1rem'],
    },
    'packages/ui/src/reference-page/ReferencePage.css.ts': {
      minWidth: [0], overflowWrap: ['anywhere'], marginBlock: ['1rem', '0 0.5rem', '0 1rem'],
      display: ['grid'], gridTemplateColumns: ['minmax(0, 1fr) minmax(12rem, 16rem)', 'minmax(0, 1fr)'], gridColumn: ['1', '2', 'auto'], gridRow: ['1', 'auto'],
      gap: ['2rem', '1rem'], alignItems: ['start'], position: ['sticky', 'static'], top: ['1rem'],
      maxHeight: ['calc(100dvh - 2rem)', 'none'], overflowY: ['auto'], fontWeight: ['bold'],
      margin: [0], paddingInlineStart: ['1.5rem'], lineHeight: [1.6], marginBlockEnd: ['2rem'], scrollMarginBlockStart: ['1rem'],
    },
  },
  testFixtures: ['packages/ui/tests/reference-fixtures.tsx', 'packages/ui/tests/reference-browser-entry.tsx'],
  requiredTests: ['tooling/enforcement/tests/architecture.test.ts', 'tooling/enforcement/tests/inventory.test.ts', 'tooling/enforcement/tests/integration.test.ts', 'tooling/enforcement/tests/artifacts.test.ts', 'packages/ui/tests/application.test.tsx', 'packages/ui/tests/reference-page.test.tsx'],
  screens: [
    { application: 'design-guide', id: 'screen-organization', composition: 'ReferencePage' },
    { application: 'design-guide', id: 'regions-and-composed-patterns', composition: 'ReferencePage' },
    { application: 'design-guide', id: 'components', composition: 'ReferencePage' },
    { application: 'design-guide', id: 'foundations', composition: 'ReferencePage' },
  ],
} as const;

export function relativeFile(filename: string, root = process.cwd()): string {
  return path.relative(root, filename).split(path.sep).join('/');
}

export function isApplication(file: string): boolean {
  return file.startsWith('apps/');
}

export function styleOwner(file: string): string {
  return file.replace(/\.css\.ts$/, '.tsx');
}
