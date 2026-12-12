import { describe, expect, it } from 'vitest';
import { inventoryErrors } from '../src/inventory';

describe('source inventory', () => {
  it('accepts the declared reference owner and exact test fixture paths', () => {
    expect(inventoryErrors(['packages/ui/src/reference-page/ReferencePage.tsx', 'packages/ui/src/reference-page/ReferencePage.css.ts', 'packages/ui/tests/reference-fixtures.tsx', 'packages/ui/tests/reference-browser-entry.tsx'])).toEqual([]);
  });
  it('accepts TypeScript application source', () => {
    expect(inventoryErrors(['apps/design-guide/src/pages.tsx'])).toEqual([]);
  });
  it.each([
    'apps/production/src/bypass.js',
    'apps/design-guide/src/bypass.css',
    'apps/design-guide/src/bypass.css.ts',
    'apps/design-guide/public/bypass.html',
    'apps/design-guide/tsconfig.json',
    'packages/ui/src/DuplicateMenu.tsx',
    'packages/ui/src/reference-page/AlternatePage.tsx',
    'packages/ui/tests/unregistered-fixture.tsx',
    'apps/other/src/main.tsx',
    '.eslintignore',
  ])('rejects an unowned file: %s', file => {
    expect(inventoryErrors([file])).toEqual([`Unowned or unsupported source file: ${file}`]);
  });
});

// Generated output is excluded only at declared roots, not in arbitrary source directories.
describe('source inventory escape paths', () => {
  it.each([
    'apps/design-guide/src/dist/bypass.ts',
    'apps/design-guide/src/node_modules/bypass.ts',
    'packages/ui/src/application-shell/DuplicateMenu.tsx',
    'packages/ui/src/application-shell/extra.css.ts',
    'apps/design-guide/.eslintignore',
    'apps/design-guide/src/.env',
  ])('does not treat a source path as generated output: %s', file => {
    expect(inventoryErrors([file])).not.toEqual([]);
  });
});
