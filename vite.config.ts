import { defineConfig } from 'vite';

// The ASP.NET app (server/) serves the API and the login endpoints on 5080.
// In dev, Vite serves the front end on 5173 and proxies the rest to it, keeping the
// Host header so login callbacks come back to 5173. `npm run build` writes the
// front end into server/wwwroot, where the app serves it itself.
const backend = 'http://localhost:5080';
const proxied = ['/api', '/auth', '/signin-github', '/signin-oidc'];

export default defineConfig({
  root: 'app',
  build: {
    outDir: '../server/wwwroot',
    emptyOutDir: true,
    target: 'es2022',
  },
  server: {
    port: 5173,
    strictPort: true,
    proxy: Object.fromEntries(proxied.map((path) => [path, { target: backend, changeOrigin: false }])),
  },
});
