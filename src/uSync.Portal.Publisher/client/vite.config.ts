import { fileURLToPath } from 'node:url';
import { defineConfig } from 'vite';

// Builds the Publisher view into the component's wwwroot, as one ES module. '@usync/portal' (Lit and
// the portal's helpers) isn't bundled: it's rewritten to the URL the portal serves it at, so the
// view shares the portal's copy. Run from the repo root (the csproj does).
const here = (path: string) => fileURLToPath(new URL(path, import.meta.url));

export default defineConfig({
  build: {
    lib: { entry: here('./publisher-panel.ts'), formats: ['es'], fileName: () => 'publisher-panel.js' },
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
