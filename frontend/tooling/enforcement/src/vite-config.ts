import { writeFile } from 'node:fs/promises';
import path from 'node:path';
import { defineConfig } from 'vite';
import type { Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { vanillaExtractPlugin } from '@vanilla-extract/vite-plugin';
import { applications, artifactHashes, manifestName } from './build-artifacts.ts';

function provenance(): Plugin {
  let output = '';
  let application = '';
  let sharedEntry = '';
  return {
    name: 'denice-build-provenance',
    configResolved(config) {
      application = path.basename(config.root);
      if (!applications.some(name => name === application)) throw new Error('Unknown application build');
      output = path.resolve(config.root, config.build.outDir);
      sharedEntry = path.resolve(config.root, '../../packages/ui/src/index.ts');
    },
    async writeBundle() {
      if (![...this.getModuleIds()].some(id => id === sharedEntry)) throw new Error('Application did not import the shared public UI entry');
      await writeFile(path.join(output, manifestName), JSON.stringify({ application, sharedEntry: 'packages/ui/src/index.ts', files: await artifactHashes(output) }, null, 2) + '\n');
    },
  };
}
export function applicationConfig(applicationRoot: string) {
  return defineConfig({
    root: applicationRoot,
    base: './',
    cacheDir: path.resolve(applicationRoot, '../../node_modules/.vite', path.basename(applicationRoot)),
    plugins: [react(), vanillaExtractPlugin(), provenance()],
    server: { host: '127.0.0.1', strictPort: true },
    build: { sourcemap: false },
  });
}
