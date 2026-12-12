// @vitest-environment node
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { applicationConfig } from '../src/vite-config';
import { artifactHashes, manifestName, validateProductionBundle } from '../src/build-artifacts';

describe('production artifact handoff', () => {
  it('accepts intact production assets and rejects guide substitution, altered assets and missing assets', async () => {
    const directory = await mkdtemp(path.join(os.tmpdir(), 'denice-artifact-test-'));
    try {
      await writeFile(path.join(directory, 'index.html'), '<html lang="en"></html>');
      await writeFile(path.join(directory, 'app.js'), 'export {};');
      await writeFile(path.join(directory, 'app.css'), '.root{isolation:isolate}');
      const manifest = { application: 'production', sharedEntry: 'packages/ui/src/index.ts', files: await artifactHashes(directory) };
      const manifestPath = path.join(directory, manifestName);
      await writeFile(manifestPath, JSON.stringify(manifest));
      await expect(validateProductionBundle(directory)).resolves.toBeUndefined();
      await writeFile(manifestPath, JSON.stringify({ ...manifest, application: 'design-guide' }));
      await expect(validateProductionBundle(directory)).rejects.toThrow('Guide assets cannot be packaged');
      await writeFile(manifestPath, JSON.stringify(manifest));
      const original = await readFile(path.join(directory, 'app.js'), 'utf8');
      await writeFile(path.join(directory, 'app.js'), original + '// changed');
      await expect(validateProductionBundle(directory)).rejects.toThrow('hash mismatch');
      await rm(path.join(directory, 'index.html'));
      await expect(validateProductionBundle(directory)).rejects.toThrow('Incomplete production build');
    } finally { await rm(directory, { recursive: true, force: true }); }
  });
});


describe('application development cache ownership', () => {
  it('anchors both application roots and caches independently of the caller working directory', () => {
    const workspace = path.resolve(import.meta.dirname, '../../..');
    for (const application of ['design-guide', 'production']) {
      const root = path.join(workspace, 'apps', application);
      const config = applicationConfig(root);
      expect(config.root).toBe(root);
      expect(config.cacheDir).toBe(path.join(workspace, 'node_modules/.vite', application));
      expect(config.cacheDir?.startsWith(path.join(root, 'node_modules'))).toBe(false);
    }
  });
});
