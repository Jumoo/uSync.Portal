import { defineConfig, type Plugin } from 'vite';

// The ASP.NET app (server/) serves the API and the login endpoints on 5080.
// In dev, Vite serves the front end on 5173 and proxies the rest to it, keeping the
// Host header so login callbacks come back to 5173. `npm run build` writes the
// front end into src/uSync.Portal.Client/wwwroot, which ships as static web assets served at the
// site root (see that csproj).
const backend = 'http://localhost:5080';
// _content: component packages' client files (Razor class library static web assets).
// /signin-: every provider's login callback (/signin-{key}).
const proxied = ['/api', '/auth', '/signin-', '/_content'];

/** The SDK components import, at a fixed URL (see app/src/sdk.ts). */
const sdkUrl = '/sdk/portal.js';

/** In dev there's no built sdk/portal.js: serve the source in its place. */
const devSdk = (): Plugin => ({
  name: 'usync-portal-dev-sdk',
  apply: 'serve',
  configureServer(server) {
    server.middlewares.use((req, _res, next) => {
      if (req.url === sdkUrl) req.url = '/src/sdk.ts';
      next();
    });
  },
});

export default defineConfig({
  root: 'app',
  plugins: [devSdk()],
  build: {
    outDir: '../src/uSync.Portal.Client/wwwroot',
    emptyOutDir: true,
    target: 'es2022',
    rollupOptions: {
      input: { main: 'app/index.html', sdk: 'app/src/sdk.ts' },
      // keep the sdk's exports, so components can import them.
      preserveEntrySignatures: 'exports-only',
      output: {
        entryFileNames: (chunk) => (chunk.name === 'sdk' ? sdkUrl.slice(1) : 'assets/[name]-[hash].js'),
      },
    },
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: Object.fromEntries(proxied.map((path) => [path, { target: backend, changeOrigin: false }])),
  },
});
