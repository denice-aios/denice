import { readdir } from 'node:fs/promises';
import path from 'node:path';

const generated = new Set(['node_modules', 'apps/design-guide/dist', 'apps/production/dist', 'dist', 'coverage']);

export async function sourceFiles(root: string, directory = ''): Promise<string[]> {
  const files: string[] = [];
  for (const entry of await readdir(path.join(root, directory), { withFileTypes: true })) {
    const relative = path.posix.join(directory, entry.name);
    if (entry.isSymbolicLink()) throw new Error(`Source symlinks are not permitted: ${relative}`);
    if (entry.isDirectory()) {
      if (!generated.has(relative)) files.push(...await sourceFiles(root, relative));
    } else files.push(relative);
  }
  return files.sort();
}
