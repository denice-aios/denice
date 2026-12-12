import { policy } from './policy';

const rootFiles = new Set([
  'package.json', 'package-lock.json', '.npmrc', '.nvmrc', 'tsconfig.json',
  'eslint.config.ts', 'vitest.config.ts', 'README.md', 'AGENTS.md',
]);

export function inventoryErrors(files: readonly string[]): string[] {
  const errors: string[] = [];
  for (const file of files) {
    if (file.split('/').some(segment => ['node_modules', 'dist', 'coverage'].includes(segment))) {
      errors.push(`Generated-directory name inside source inventory: ${file}`);
      continue;
    }
    if (rootFiles.has(file)) continue;
    if (file.startsWith('tooling/enforcement/') && /\.(?:ts|md|json)$/u.test(file)) continue;
    if (/^apps\/(?:design-guide|production)\/(?:package\.json|index\.html|vite\.config\.ts)$/u.test(file)) continue;
    if (/^apps\/(?:design-guide|production)\/src\/.*\.(?:ts|tsx)$/u.test(file) && !file.endsWith('.css.ts')) continue;
    if (file === 'packages/ui/package.json' || file === policy.runtime || file === policy.publicEntry) continue;
    if (policy.testFixtures.some(fixture => fixture === file)) continue;
    if (/^packages\/ui\/tests\/.*\.test\.tsx$/u.test(file)) continue;
    if (file === policy.tokens || file === policy.globalStyles) continue;
    if (policy.components.some(component => (file === `${component.directory}/${component.entry}` || file === `${component.directory}/${component.entry.replace('.tsx', '.css.ts')}`))) continue;
    errors.push(`Unowned or unsupported source file: ${file}`);
  }
  return errors;
}
