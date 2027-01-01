import { createServer } from 'vite';
import { gatewayProxy } from '../vite.config.js';

// Run just Vite's proxy on a free loopback port, with no frontend build or HMR.
export async function startProxy(target) {
  const vite = await createServer({
    configFile: false,
    appType: 'custom',
    optimizeDeps: { noDiscovery: true },
    server: { host: '127.0.0.1', port: 0, hmr: false, watch: null, proxy: gatewayProxy(target) },
  });
  await vite.listen();
  return { url: vite.resolvedUrls.local[0], close: () => vite.close() };
}
