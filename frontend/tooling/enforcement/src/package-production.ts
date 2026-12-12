import { cp, mkdir, rm } from 'node:fs/promises';
import { validateProductionBundle } from './build-artifacts';

const source = 'apps/production/dist';
const destination = 'dist/production';
await validateProductionBundle(source);
await mkdir('dist', { recursive: true });
await rm(destination, { recursive: true, force: true });
await cp(source, destination, { recursive: true });
await validateProductionBundle(destination);
console.log('Production-only frontend assets staged at dist/production. Native placement/loading awaits its design decision.');
