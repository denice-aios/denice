import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { sourceFiles } from './files.ts';

export const applications = ['design-guide', 'production'] as const;
export type Application = typeof applications[number];
export const manifestName = 'frontend-build.json';
export async function artifactHashes(directory: string) {
  const result: Record<string, string> = {};
  for (const file of await sourceFiles(directory)) {
    if (file !== manifestName) result[file] = createHash('sha256').update(await readFile(path.join(directory, file))).digest('hex');
  }
  return result;
}
export async function validateProductionBundle(directory: string): Promise<void> {
  const manifest: unknown = JSON.parse(await readFile(path.join(directory, manifestName), 'utf8'));
  if (typeof manifest !== 'object' || manifest === null || !('application' in manifest) || manifest.application !== 'production' || !('files' in manifest) || !('sharedEntry' in manifest) || manifest.sharedEntry !== 'packages/ui/src/index.ts') throw new Error('Expected a production frontend build from the shared UI entry. Guide assets cannot be packaged.');
  const hashes = await artifactHashes(directory);
  if (!('index.html' in hashes) || !Object.keys(hashes).some(file => file.endsWith('.js')) || !Object.keys(hashes).some(file => file.endsWith('.css'))) throw new Error('Incomplete production build');
  if (JSON.stringify(hashes) !== JSON.stringify(manifest.files)) throw new Error('Build artifact inventory or hash mismatch');
}
