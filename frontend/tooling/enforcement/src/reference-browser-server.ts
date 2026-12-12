import { createServer } from 'vite';
import react from '@vitejs/plugin-react';
import { vanillaExtractPlugin } from '@vanilla-extract/vite-plugin';

// Dedicated test server. Neither application imports or builds this entry.
const server = await createServer({
  configFile: false,
  plugins: [react(), vanillaExtractPlugin(), {
    name: 'reference-browser-fixtures',
    configureServer(vite) {
      vite.middlewares.use('/__reference-fixtures', (_request, response, next) => {
        void vite.transformIndexHtml('/__reference-fixtures', '<!doctype html><html lang="en"><head><meta charset="UTF-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Reference test fixtures</title></head><body><div id="root"></div><script type="module" src="/packages/ui/tests/reference-browser-entry.tsx"></script></body></html>').then(html => {
          response.setHeader('Content-Type', 'text/html');
          response.end(html);
        }).catch(next);
      });
    },
  }],
  server: { host: '127.0.0.1', port: 4182, strictPort: true },
});
await server.listen();
server.printUrls();
// Browser investigation has a finite lifetime even if its caller disconnects.
setTimeout(() => { void server.close(); }, 900_000);
