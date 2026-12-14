import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';

// Builds the Umbraco views into the component's wwwroot, one ES module each. '@usync/portal' (Lit
// and the portal's helpers) isn't bundled: it's rewritten to the URL the portal serves it at, so
// the views share the portal's copy. Run from the repo root (the csproj does).
const here = (path: string) => fileURLToPath(new URL(path, import.meta.url));

const views = ['umbraco-info', 'umbraco-overview', 'logs-panel', 'health-panel', 'index-panel', 'cache-panel'];

export default defineConfig({
  build: {
    lib: {
      entry: Object.fromEntries(views.map((v) => [v, here(`./${v}.ts`)])),
      formats: ['es'],
      fileName: (_format, name) => `${name}.js`,
    },
    outDir: here('../wwwroot'),
    // wwwroot also holds the hand-written manifest.
    emptyOutDir: false,
    target: 'es2022',
    rollupOptions: {
      external: ['@usync/portal'],
      output: { paths: { '@usync/portal': '/sdk/portal.js' } },
    },
  },
});
